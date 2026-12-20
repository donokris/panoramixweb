using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Panoramix.Core.Ami;
using Panoramix.Core.Configuration;

namespace Panoramix.Engine.Infrastructure;

/// <summary>Lo que el motor necesita de Asterisk: recibir eventos y mandar comandos. Las pruebas usan uno falso.</summary>
public interface IAmiGateway
{
    event Action<AmiMessage>? EventReceived;
    ValueTask SendAsync(string command, CancellationToken ct = default);
    bool IsConnected { get; }
}

/// <summary>
/// Conexion AMI con dos sockets, como el original: uno de eventos (5038) y otro de comandos (proxy 5039).
/// CORRECCIONES respecto a AsteriskEventListener / AsteriskCommandSender:
/// - Reconexion con espera creciente (2 s a 30 s). El original reintentaba con GoTo sin esperar (CPU al 100 %).
/// - La cola de comandos es segura entre hilos (el original leia AsteriskCommands.Count fuera del semaforo).
/// - Se cierra limpio con CancellationToken (el original usaba Thread.Abort, que ya no existe en .NET moderno).
/// </summary>
public sealed class AmiConnection : IAmiGateway
{
    /// <summary>Eventos que le interesan al marcador (igual que el filtro original).</summary>
    private static readonly HashSet<string> RelevantEvents =
        ["OriginateResponse", "Newstate", "NewCallerid", "MeetmeJoin", "Hangup"];

    private readonly string _name;
    private readonly AsteriskServerOptions _options;
    private readonly ILogger _logger;
    private readonly Channel<string> _commands = Channel.CreateUnbounded<string>(new() { SingleReader = true });
    private volatile bool _eventsUp, _commandsUp;

    public AmiConnection(string name, AsteriskServerOptions options, ILogger logger)
    {
        _name = name;
        _options = options;
        _logger = logger;
    }

    public event Action<AmiMessage>? EventReceived;

    public bool IsConnected => _eventsUp && _commandsUp;

    public ValueTask SendAsync(string command, CancellationToken ct = default) => _commands.Writer.WriteAsync(command, ct);

    public Task RunAsync(CancellationToken ct) => Task.WhenAll(EventsLoopAsync(ct), CommandsLoopAsync(ct));

    private async Task EventsLoopAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(_options.Host, _options.EventsPort, ct);
                await using var stream = tcp.GetStream();
                using var reader = new StreamReader(stream, Encoding.Latin1);
                await WriteAsync(stream, AmiCommands.Login(_options.Username, _options.Secret, events: true), ct);
                _eventsUp = true;
                backoff = TimeSpan.FromSeconds(2);
                _logger.LogInformation("AMI {Name}: eventos conectados a {Host}:{Port}", _name, _options.Host, _options.EventsPort);

                var msg = new AmiMessage();
                while (!ct.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(ct);
                    if (line is null) break; // Asterisk cerro la conexion
                    if (msg.AddLine(line)) continue;

                    if (msg.Has("Response") && msg["Response"] == "Error" && msg["Message"].Contains("Authentication", StringComparison.OrdinalIgnoreCase))
                        _logger.LogError("AMI {Name}: usuario o contrasena incorrectos", _name);
                    else if (RelevantEvents.Contains(msg.Event))
                        Dispatch(msg);
                    msg = new AmiMessage();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AMI {Name}: conexion de eventos perdida", _name);
            }
            _eventsUp = false;
            await DelayQuiet(backoff, ct);
            backoff = Next(backoff);
        }
    }

    private async Task CommandsLoopAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        string? pending = null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(_options.Host, _options.CommandsPort, ct);
                await using var stream = tcp.GetStream();
                _ = DrainAsync(stream, ct); // se leen y descartan respuestas para no llenar el buffer
                await WriteAsync(stream, AmiCommands.Login(_options.Username, _options.Secret, events: false), ct);
                _commandsUp = true;
                backoff = TimeSpan.FromSeconds(2);
                _logger.LogInformation("AMI {Name}: comandos conectados a {Host}:{Port}", _name, _options.Host, _options.CommandsPort);

                while (!ct.IsCancellationRequested)
                {
                    pending ??= await _commands.Reader.ReadAsync(ct);
                    await WriteAsync(stream, pending, ct);
                    pending = null;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AMI {Name}: conexion de comandos perdida", _name);
            }
            _commandsUp = false;
            await DelayQuiet(backoff, ct);
            backoff = Next(backoff);
        }
    }

    private void Dispatch(AmiMessage msg)
    {
        try { EventReceived?.Invoke(msg); }
        catch (Exception ex) { _logger.LogError(ex, "AMI {Name}: error procesando evento {Event}", _name, msg.Event); }
    }

    private static async Task DrainAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[4096];
        try { while (await stream.ReadAsync(buffer, ct) > 0) { } }
        catch { /* la conexion se cerro; el ciclo principal reconecta */ }
    }

    private static async Task WriteAsync(Stream stream, string text, CancellationToken ct)
    {
        var bytes = Encoding.Latin1.GetBytes(text);
        await stream.WriteAsync(bytes, ct);
        await stream.FlushAsync(ct);
    }

    private static TimeSpan Next(TimeSpan t) => TimeSpan.FromSeconds(Math.Min(30, t.TotalSeconds * 2));

    private static async Task DelayQuiet(TimeSpan t, CancellationToken ct)
    {
        try { await Task.Delay(t, ct); } catch (OperationCanceledException) { }
    }
}
