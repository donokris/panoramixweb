using System.Globalization;
using System.Text;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Predictivo;

namespace Panoramix.Engine.Infrastructure;

/// <summary>
/// Llama a los PHP de Predictivo con los mismos parametros que el Panoramix original.
/// CORRECCIONES: todos los valores van codificados para URL (el original usaba HtmlEncode o nada),
/// hay tiempo limite por llamada y los errores se registran en log (el original abria MsgBox desde un hilo).
/// </summary>
public sealed class PredictivoHttpClient(HttpClient http, ILogger<PredictivoHttpClient> logger) : IPredictivoClient
{
    public async Task<Lead?> AllocateLeadAsync(CampaignOptions c, CancellationToken ct)
    {
        var script = c.CallAgain ? "allocatecall2.php" : "allocatecall.php";
        var text = await GetAsync(Url(c.AllocateUrl, script, ("r2", c.CampaignNumber), ("centro", c.Center)), ct);
        return LeadParser.TryParse(text);
    }

    public Task AllocateUpdateAsync(CampaignOptions c, string uTel, int cause, CancellationToken ct) =>
        GetAsync(Url(c.AllocateUrl, "allocateupdate.php", ("u_tel", uTel), ("causa", cause.ToString(CultureInfo.InvariantCulture))), ct);

    public async Task<string> RequestCallIdAsync(CampaignOptions c, Lead lead, PhoneNumber phone, CancellationToken ct)
    {
        // "01" fijo delante del numero para cumplir con Sicall (17 nov 14).
        var text = await GetAsync(Url(c.Click2DialUrl, "requestcallid.php",
            ("exten", "01" + phone.Number), ("r1", "1"), ("r2", lead.LeadId), ("rt1", "REQ"),
            ("marcacion", phone.SicallLetter.ToString())), ct);
        var id = text.Trim();
        if (id.Length == 0 || id == "0" || !id.All(char.IsDigit))
            throw new InvalidOperationException($"requestcallid.php respondio '{id}'");
        return id;
    }

    public Task SetCallVariablesAsync(CampaignOptions c, IReadOnlyDictionary<string, string> values, CancellationToken ct) =>
        GetAsync(Url(c.Click2DialUrl, "setcallvariables.php", values.Select(kv => (kv.Key, kv.Value)).ToArray()), ct);

    public async Task<IReadOnlyList<SignedAgent>> GetSignedAgentsAsync(CampaignOptions c, CancellationToken ct) =>
        PredictivoParsers.ParseSignedAgents(await GetAsync(Url(c.Click2DialUrl, "getswarnagents.php", ("asterisknodeid", c.AsteriskNodeId)), ct));

    public async Task<IReadOnlyList<string>> GetPreAvailAsync(CampaignOptions c, CancellationToken ct)
    {
        var url = c.UseTomcatPreAvail
            ? $"{c.TomcatBaseUrl.TrimEnd('/')}/{Uri.EscapeDataString(c.Id)}/getpre_avail.jsp"
            : Url(c.Click2DialUrl, "getpre_avail.php", ("r2", c.CampaignNumber));
        return PredictivoParsers.ParsePreAvail(await GetAsync(url, ct));
    }

    public Task SetAgentStatusAsync(CampaignOptions c, string employeeId, char status, double seconds, CancellationToken ct) =>
        GetAsync(Url(c.Click2DialUrl, "setagentstatus.php",
            ("employeeid", employeeId), ("status", status.ToString()),
            ("seconds", Math.Round(seconds, 2).ToString(CultureInfo.InvariantCulture))), ct);

    public Task PreAvailAsync(CampaignOptions c, Call call, CancellationToken ct) =>
        GetAsync(Url(c.DialerLinkUrl, "pre_avail.php",
            ("r2", c.CampaignNumber), ("employeeid", call.Agent?.EmployeeId ?? ""), ("leadid", call.Lead?.LeadId ?? ""),
            ("exten", "01" + call.Phone?.Number), ("grabacion", "r" + call.CallRegisterId), ("centro", c.Center)), ct);

    public Task FailResponseAsync(CampaignOptions c, Call call, int status, int? asteriskCause, string reason, CancellationToken ct)
    {
        var p = new List<(string, string)>
        {
            ("r2", c.CampaignNumber), ("leadid", call.Lead?.LeadId ?? ""), ("status", status.ToString(CultureInfo.InvariantCulture)),
            ("reason", reason), ("exten", "01" + call.Phone?.Number), ("centro", c.Center),
        };
        if (asteriskCause is int cause) p.Add(("astrskcause", cause.ToString(CultureInfo.InvariantCulture)));
        return GetAsync(Url(c.DialerLinkUrl, "failresponse.php", p.ToArray()), ct);
    }

    public Task UpdatePrecargaAsync(CampaignOptions c, Call call, CancellationToken ct) =>
        GetAsync(Url(c.AllocateUrl, "update_precarga.php",
            ("solicitud", call.Lead?.LeadId ?? ""), ("centro", c.Center),
            ("telefono", (call.Phone?.DialType ?? "") + call.Phone?.Number)), ct);

    private async Task<string> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return Encoding.Latin1.GetString(bytes); // Predictivo responde en latin1
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Predictivo fallo: {Url} ({Error})", Redact(url), ex.Message);
            throw;
        }
    }

    private static string Url(string baseUrl, string script, params (string Key, string Value)[] query)
    {
        var sb = new StringBuilder(baseUrl).Append(script);
        for (var i = 0; i < query.Length; i++)
        {
            sb.Append(i == 0 ? '?' : '&')
              .Append(Uri.EscapeDataString(query[i].Key)).Append('=')
              .Append(Uri.EscapeDataString(query[i].Value ?? ""));
        }
        return sb.ToString();
    }

    private static string Redact(string url) => url.Length > 300 ? url[..300] + "..." : url;
}
