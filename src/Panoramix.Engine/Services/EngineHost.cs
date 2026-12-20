using Panoramix.Core.Configuration;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;

namespace Panoramix.Engine.Services;

/// <summary>Configuracion raiz (appsettings.json).</summary>
public sealed class PanoramixOptions
{
    /// <summary>Conexiones AMI por nombre. Varias campanias pueden compartir la misma.</summary>
    public Dictionary<string, AsteriskServerOptions> AsteriskServers { get; set; } = new();
    public List<CampaignOptions> Campaigns { get; set; } = new();
}

/// <summary>Registro de campanias en ejecucion. La API web lo usa para leer estado y mandar controles.</summary>
public sealed class CampaignRegistry
{
    private readonly Dictionary<string, CampaignEngine> _engines = new(StringComparer.OrdinalIgnoreCase);

    public void Add(CampaignEngine engine) => _engines.Add(engine.Id, engine);
    public CampaignEngine? Get(string id) => _engines.GetValueOrDefault(id);
    public IReadOnlyCollection<CampaignEngine> All => _engines.Values;
}

/// <summary>
/// Servicio que corre siempre (systemd en Debian 13). Abre las conexiones AMI y arranca un motor por campania.
/// Las campanias arrancan DETENIDAS: alguien con permiso las inicia desde la web.
/// </summary>
public sealed class EngineHost(
    PanoramixOptions options,
    CampaignRegistry registry,
    IPredictivoClient predictivo,
    ILoggerFactory loggers) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken ct)
    {
        var log = loggers.CreateLogger<EngineHost>();
        var errors = options.Campaigns.SelectMany(c => c.Validate()).ToList();
        foreach (var c in options.Campaigns.Where(c => !options.AsteriskServers.ContainsKey(c.AsteriskServer)))
            errors.Add($"{c.Id}: no existe el servidor AMI '{c.AsteriskServer}'.");
        var dup = options.Campaigns.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1);
        errors.AddRange(dup.Select(g => $"Campania repetida: {g.Key}"));
        if (errors.Count > 0)
        {
            foreach (var e in errors) log.LogCritical("Configuracion invalida: {Error}", e);
            throw new InvalidOperationException("Configuracion invalida; revisa el log.");
        }

        var tasks = new List<Task>();
        var connections = new Dictionary<string, AmiConnection>();
        foreach (var (name, server) in options.AsteriskServers)
        {
            if (string.IsNullOrEmpty(server.Username) || string.IsNullOrEmpty(server.Secret))
                log.LogWarning("AMI {Name}: falta usuario o contrasena (Panoramix__AsteriskServers__{Name}__Secret)", name, name);
            var conn = new AmiConnection(name, server, loggers.CreateLogger($"Ami.{name}"));
            connections[name] = conn;
            tasks.Add(conn.RunAsync(ct));
        }

        foreach (var c in options.Campaigns)
        {
            var engine = new CampaignEngine(c, predictivo, connections[c.AsteriskServer], loggers.CreateLogger($"Campaign.{c.Id}"));
            registry.Add(engine);
            tasks.Add(engine.RunAsync(ct));
            log.LogInformation("Campania {Id} cargada (nodo {Node}, {Lines} lineas)", c.Id, c.AsteriskNodeId, c.MaxLines);
        }

        return Task.WhenAll(tasks);
    }
}
