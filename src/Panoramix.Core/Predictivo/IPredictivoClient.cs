using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;

namespace Panoramix.Core.Predictivo;

/// <summary>Agente firmado segun getswarnagents.php: id|nodo|meetme|nombre</summary>
public sealed record SignedAgent(string EmployeeId, string AsteriskNodeId, string Meetme, string Name);

/// <summary>
/// Contrato con Predictivo. Cada metodo es un endpoint PHP que ya usaba Panoramix.
/// La implementacion HTTP esta en Panoramix.Engine; las pruebas usan una falsa.
/// </summary>
public interface IPredictivoClient
{
    /// <summary>allocate_911/{campania}/allocatecall.php (o allocatecall2.php con remarcado).</summary>
    Task<Lead?> AllocateLeadAsync(CampaignOptions c, CancellationToken ct);

    /// <summary>allocate_911/{campania}/allocateupdate.php: remarcado por causa 17/19.</summary>
    Task AllocateUpdateAsync(CampaignOptions c, string uTel, int cause, CancellationToken ct);

    /// <summary>click2dial/{campania}/requestcallid.php. Devuelve el id de callregister.</summary>
    Task<string> RequestCallIdAsync(CampaignOptions c, Lead lead, PhoneNumber phone, CancellationToken ct);

    /// <summary>click2dial/{campania}/setcallvariables.php</summary>
    Task SetCallVariablesAsync(CampaignOptions c, IReadOnlyDictionary<string, string> values, CancellationToken ct);

    /// <summary>click2dial/{campania}/getswarnagents.php</summary>
    Task<IReadOnlyList<SignedAgent>> GetSignedAgentsAsync(CampaignOptions c, CancellationToken ct);

    /// <summary>click2dial/{campania}/getpre_avail.php (o Tomcat). Devuelve employeeids en Avail.</summary>
    Task<IReadOnlyList<string>> GetPreAvailAsync(CampaignOptions c, CancellationToken ct);

    /// <summary>click2dial/{campania}/setagentstatus.php. Status: S (Swarn a Avail), A (Avail a Join), J (Join a Swarn).</summary>
    Task SetAgentStatusAsync(CampaignOptions c, string employeeId, char status, double seconds, CancellationToken ct);

    /// <summary>dialer_link/{campania}/pre_avail.php: asigna el registro al agente en Sicall.</summary>
    Task PreAvailAsync(CampaignOptions c, Call call, CancellationToken ct);

    /// <summary>dialer_link/{campania}/failresponse.php: califica en Sicall una llamada fallida.</summary>
    Task FailResponseAsync(CampaignOptions c, Call call, int status, int? asteriskCause, string reason, CancellationToken ct);

    /// <summary>allocate_911/{campania}/update_precarga.php (solo con RateRecords).</summary>
    Task UpdatePrecargaAsync(CampaignOptions c, Call call, CancellationToken ct);
}

/// <summary>Interpreta las respuestas de texto plano de Predictivo.</summary>
public static class PredictivoParsers
{
    /// <summary>"id|nodo|meetme|nombre;id|nodo|meetme|nombre;"</summary>
    public static IReadOnlyList<SignedAgent> ParseSignedAgents(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains("Warning", StringComparison.Ordinal)) return [];
        var list = new List<SignedAgent>();
        foreach (var item in text.Split(';'))
        {
            var f = item.Split('|');
            if (f.Length < 4 || f[0].Trim().Length == 0) continue;
            list.Add(new SignedAgent(f[0].Trim(), f[1].Trim(), f[2].Trim(), f[3].Trim()));
        }
        return list;
    }

    /// <summary>"id;id;id;" (cada elemento puede traer "|..." despues del id)</summary>
    public static IReadOnlyList<string> ParsePreAvail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains("Warning", StringComparison.Ordinal)) return [];
        return text.Split(';')
            .Select(s => s.Trim().Split('|')[0].Trim())
            .Where(s => s.Length > 0)
            .ToList();
    }
}
