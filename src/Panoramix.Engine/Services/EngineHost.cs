using System.Text.Json;
using Panoramix.Core.Configuration;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;
using Panoramix.Engine.Simulation;

namespace Panoramix.Engine.Services;

/// <summary>Configuracion raiz (appsettings.json).</summary>
public sealed class PanoramixOptions
{
    /// <summary>(Compatibilidad) Conexiones AMI por nombre para la carga inicial de campanias.</summary>
    public Dictionary<string, AsteriskServerOptions> AsteriskServers { get; set; } = new();

    /// <summary>Campanias iniciales. Despues del primer arranque se administran desde la web (campaigns.json).</summary>
    public List<CampaignOptions> Campaigns { get; set; } = new();

    /// <summary>
    /// Modo simulacion: no conecta a Asterisk ni a Predictivo. Agentes y llamadas son simulados.
    /// Sirve para capacitar y para probar la web sin marcar a nadie.
    /// </summary>
    public bool Simulation { get; set; }
    public int SimulationAgents { get; set; } = 12;
}

/// <summary>Registro de campanias en ejecucion. La API web lo usa para leer estado y mandar controles.</summary>
public sealed class CampaignRegistry
{
    private readonly Dictionary<string, CampaignEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public void Set(CampaignEngine engine) { lock (_gate) _engines[engine.Id] = engine; }
    public void Remove(string id) { lock (_gate) _engines.Remove(id); }
    public CampaignEngine? Get(string id) { lock (_gate) return _engines.GetValueOrDefault(id); }
    public IReadOnlyCollection<CampaignEngine> All { get { lock (_gate) return _engines.Values.OrderBy(e => e.Id).ToList(); } }
}

/// <summary>
/// Parametros de las campanias guardados en campaigns.json (en Panoramix:DataDirectory).
/// Reemplaza a las constantes de panoramix.vb: se editan desde la web sin recompilar.
/// </summary>
public sealed class CampaignStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();

    public CampaignStore(string path) => _path = path;

    public bool Exists => File.Exists(_path);

    public List<CampaignOptions> Load()
    {
        lock (_gate)
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<List<CampaignOptions>>(File.ReadAllText(_path)) ?? []
                : [];
    }

    public void Save(IEnumerable<CampaignOptions> campaigns)
    {
        lock (_gate)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(campaigns.OrderBy(c => c.Id).ToList(), Json));
            File.Move(tmp, _path, overwrite: true);
            TryRestrict(_path);
        }
    }

    /// <summary>El archivo trae contrasenas AMI: solo el usuario del servicio lo puede leer (Linux).</summary>
    private static void TryRestrict(string path)
    {
        if (!OperatingSystem.IsWindows())
            try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); } catch { }
    }

    /// <summary>Primer arranque: toma las campanias de appsettings y les copia el Asterisk de "AsteriskServers".</summary>
    public static List<CampaignOptions> FromAppSettings(PanoramixOptions o)
    {
        var list = new List<CampaignOptions>();
        foreach (var c in o.Campaigns)
        {
            var copy = c.Clone();
            if (!string.IsNullOrEmpty(c.AsteriskServer) && o.AsteriskServers.TryGetValue(c.AsteriskServer, out var srv))
            {
                if (string.IsNullOrEmpty(copy.AsteriskHost)) copy.AsteriskHost = srv.Host;
                copy.AsteriskEventsPort = srv.EventsPort;
                copy.AsteriskCommandsPort = srv.CommandsPort;
                if (string.IsNullOrEmpty(copy.AsteriskUser)) copy.AsteriskUser = srv.Username;
                if (string.IsNullOrEmpty(copy.AsteriskSecret)) copy.AsteriskSecret = srv.Secret;
            }
            list.Add(copy);
        }
        return list;
    }
}

/// <summary>Resultado de un cambio de configuracion.</summary>
public sealed record ConfigResult(bool Ok, IReadOnlyList<string> Errors)
{
    public static ConfigResult Success() => new(true, []);
    public static ConfigResult Fail(params string[] errors) => new(false, errors);
}

/// <summary>
/// Arranca, reemplaza y quita campanias mientras el servicio sigue corriendo.
/// Una campania solo se reconfigura detenida y sin llamadas, para no cortar a nadie.
/// Las conexiones AMI se comparten entre campanias del mismo Asterisk y se cierran cuando nadie las usa.
/// </summary>
public sealed class CampaignManager(
    PanoramixOptions options,
    CampaignRegistry registry,
    CampaignStore store,
    IPredictivoClient predictivo,
    ILoggerFactory loggers)
{
    private sealed class Running(CampaignEngine engine, CancellationTokenSource cts, Task task, string amiKey)
    {
        public CampaignEngine Engine { get; } = engine;
        public CancellationTokenSource Cts { get; } = cts;
        public Task Task { get; } = task;
        public string AmiKey { get; } = amiKey;
    }

    private sealed class AmiEntry(IAmiGateway gateway, CancellationTokenSource cts)
    {
        public IAmiGateway Gateway { get; } = gateway;
        public CancellationTokenSource Cts { get; } = cts;
        public int Users { get; set; }
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Running> _running = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AmiEntry> _ami = new();
    private readonly ILogger _log = loggers.CreateLogger<CampaignManager>();
    private CancellationToken _stopping;

    public bool Simulation => options.Simulation;

    /// <summary>Copia de la configuracion actual de todas las campanias.</summary>
    public IReadOnlyList<CampaignOptions> Configs()
    {
        lock (_running) return _running.Values.Select(r => r.Engine.Options.Clone()).OrderBy(c => c.Id).ToList();
    }

    public CampaignOptions? Config(string id)
    {
        lock (_running) return _running.TryGetValue(id, out var r) ? r.Engine.Options.Clone() : null;
    }

    public async Task StartAsync(CancellationToken stopping)
    {
        _stopping = stopping;
        var campaigns = store.Exists ? store.Load() : CampaignStore.FromAppSettings(options);
        if (!store.Exists)
        {
            store.Save(campaigns);
            _log.LogInformation("Parametros iniciales copiados de appsettings a campaigns.json ({Count} campanias)", campaigns.Count);
        }
        if (options.Simulation)
            _log.LogWarning("MODO SIMULACION: no se conecta a Asterisk ni a Predictivo; ninguna llamada es real.");

        foreach (var c in campaigns)
        {
            var errors = c.Validate(requireAsterisk: !options.Simulation);
            if (errors.Count > 0)
            {
                foreach (var e in errors) _log.LogError("Campania {Id} no se cargo: {Error}", c.Id, e);
                continue;
            }
            await _gate.WaitAsync(stopping);
            try { Launch(c); } finally { _gate.Release(); }
        }
    }

    public async Task<ConfigResult> CreateAsync(CampaignOptions c)
    {
        var errors = c.Validate(requireAsterisk: !options.Simulation);
        if (errors.Count > 0) return new ConfigResult(false, errors);
        await _gate.WaitAsync();
        try
        {
            if (registry.Get(c.Id) is not null) return ConfigResult.Fail($"Ya existe una campania con Id {c.Id}.");
            Launch(c.Clone());
            SaveAll();
            return ConfigResult.Success();
        }
        finally { _gate.Release(); }
    }

    public async Task<ConfigResult> UpdateAsync(CampaignOptions c)
    {
        var errors = c.Validate(requireAsterisk: !options.Simulation);
        if (errors.Count > 0) return new ConfigResult(false, errors);
        await _gate.WaitAsync();
        try
        {
            if (!_running.TryGetValue(c.Id, out var current)) return ConfigResult.Fail("La campania no existe.");
            if (!current.Engine.IsIdle)
                return ConfigResult.Fail(current.Engine.Controls.Enabled
                    ? "Deten la campania antes de cambiar parametros."
                    : $"Espera a que terminen las {current.Engine.ActiveCallCount} llamadas en curso.");
            await StopAsync(current);
            Launch(c.Clone());
            SaveAll();
            return ConfigResult.Success();
        }
        finally { _gate.Release(); }
    }

    public async Task<ConfigResult> DeleteAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_running.TryGetValue(id, out var current)) return ConfigResult.Fail("La campania no existe.");
            if (!current.Engine.IsIdle) return ConfigResult.Fail("Deten la campania y espera a que no tenga llamadas antes de borrarla.");
            await StopAsync(current);
            SaveAll();
            return ConfigResult.Success();
        }
        finally { _gate.Release(); }
    }

    private void Launch(CampaignOptions c)
    {
        IAmiGateway ami;
        IPredictivoClient client = predictivo;
        string key;
        if (options.Simulation)
        {
            key = "sim:" + c.Id;
            ami = new SimulatedAsterisk();
            client = new SimulatedPredictivo(options.SimulationAgents) { AvailProbability = 0.35 };
        }
        else
        {
            key = c.AmiKey;
            ami = AcquireAmi(c);
        }

        var engine = new CampaignEngine(c, client, ami, loggers.CreateLogger($"Campaign.{c.Id}"));
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
        var task = engine.RunAsync(cts.Token);
        lock (_running) _running[c.Id] = new Running(engine, cts, task, key);
        registry.Set(engine);
        _log.LogInformation("Campania {Id} cargada (nodo {Node}, Asterisk {Host}, {Lines} lineas)", c.Id, c.AsteriskNodeId,
            options.Simulation ? "simulado" : c.AsteriskHost, c.MaxLines);
    }

    private async Task StopAsync(Running r)
    {
        registry.Remove(r.Engine.Id);
        lock (_running) _running.Remove(r.Engine.Id);
        r.Engine.Detach();
        r.Cts.Cancel();
        try { await r.Task.WaitAsync(TimeSpan.FromSeconds(10)); } catch { }
        r.Cts.Dispose();
        if (!options.Simulation) ReleaseAmi(r.AmiKey);
    }

    private IAmiGateway AcquireAmi(CampaignOptions c)
    {
        if (!_ami.TryGetValue(c.AmiKey, out var entry))
        {
            if (string.IsNullOrEmpty(c.AsteriskUser) || string.IsNullOrEmpty(c.AsteriskSecret))
                _log.LogWarning("Campania {Id}: falta usuario o contrasena AMI", c.Id);
            var server = new AsteriskServerOptions
            {
                Host = c.AsteriskHost.Trim(), EventsPort = c.AsteriskEventsPort, CommandsPort = c.AsteriskCommandsPort,
                Username = c.AsteriskUser, Secret = c.AsteriskSecret,
            };
            var conn = new AmiConnection(c.AsteriskHost, server, loggers.CreateLogger($"Ami.{c.AsteriskHost}"));
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_stopping);
            _ = conn.RunAsync(cts.Token);
            _ami[c.AmiKey] = entry = new AmiEntry(conn, cts);
        }
        entry.Users++;
        return entry.Gateway;
    }

    private void ReleaseAmi(string key)
    {
        if (!_ami.TryGetValue(key, out var entry)) return;
        if (--entry.Users > 0) return;
        entry.Cts.Cancel();
        _ami.Remove(key);
    }

    private void SaveAll()
    {
        List<CampaignOptions> all;
        lock (_running) all = _running.Values.Select(r => r.Engine.Options).ToList();
        store.Save(all);
    }
}

/// <summary>Servicio que corre siempre (systemd en Debian 13). Arranca las campanias guardadas.</summary>
public sealed class EngineHost(CampaignManager manager) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await manager.StartAsync(ct);
        try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
    }
}
