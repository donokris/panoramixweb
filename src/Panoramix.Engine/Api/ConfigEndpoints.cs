using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using Panoramix.Core.Configuration;
using Panoramix.Engine.Security;
using Panoramix.Engine.Services;

namespace Panoramix.Engine.Api;

/// <summary>Configuracion como la ve la web: sin la contrasena AMI y con las URLs finales calculadas.</summary>
public sealed record CampaignConfigView(CampaignOptions Config, bool HasAsteriskSecret, bool Running, bool Idle, int ActiveCalls,
    ConfigUrls Urls);

public sealed record ConfigUrls(string DialerLink, string Click2Dial, string Allocate, string AsteriskEvents, string AsteriskCommands);

/// <summary>
/// Modulo de parametros: lo que antes eran constantes en panoramix.vb (campaign, dialerprefix, click2dialprefix,
/// asterisknodeid, asteriskNodeIP, precarga_server, centroPrecarga, gwSIP, cadenaMarcadoTrk, cadenaMarcadoTrk2,
/// campaniaCtroCosto, ...). Ver: Admin y Supervisor. Cambiar: solo Admin.
/// </summary>
public static class ConfigEndpoints
{
    /// <summary>Nombre que tenia cada parametro en panoramix.vb, para la bitacora.</summary>
    private static readonly Dictionary<string, string> Legacy = new()
    {
        [nameof(CampaignOptions.PredictivoCampaign)] = "campaign",
        [nameof(CampaignOptions.DialerLinkBaseUrl)] = "dialerprefix",
        [nameof(CampaignOptions.Click2DialBaseUrl)] = "click2dialprefix",
        [nameof(CampaignOptions.AllocateBaseUrl)] = "precarga_server",
        [nameof(CampaignOptions.AsteriskNodeId)] = "asterisknodeid",
        [nameof(CampaignOptions.AsteriskHost)] = "asteriskNodeIP",
        [nameof(CampaignOptions.AsteriskCommandsPort)] = "puertoProxy",
        [nameof(CampaignOptions.AsteriskUser)] = "usrPredictivo",
        [nameof(CampaignOptions.AsteriskSecret)] = "passwdPredictivo",
        [nameof(CampaignOptions.Center)] = "centroPrecarga",
        [nameof(CampaignOptions.GatewayInfo)] = "gwSIP",
        [nameof(CampaignOptions.CostCenter)] = "campaniaCtroCosto",
        [nameof(CampaignOptions.CampaignNumber)] = "campaignNumber",
        [nameof(CampaignOptions.MaxLines)] = "maxLineas",
        [nameof(CampaignOptions.MaxValidation)] = "maxValidacion",
        [nameof(CampaignOptions.DialMode)] = "modoMarcacion",
        [nameof(CampaignOptions.InterDialingDelayMs)] = "interDailingDelay",
        [nameof(CampaignOptions.AmdDelayDeliverySeconds)] = "amdDelayDelivery",
        [nameof(CampaignOptions.PredictiveOnPbx)] = "predictivoEnPBX",
        [nameof(CampaignOptions.SipCarrierRinging)] = "CarrierSIP",
        [nameof(CampaignOptions.CallAgain)] = "callagain",
        [nameof(CampaignOptions.RateRecords)] = "RaiteRecords",
        [nameof(CampaignOptions.UseTomcatPreAvail)] = "getpre_avail_java",
        [nameof(CampaignOptions.TomcatBaseUrl)] = "tomcat_server",
    };

    public static void MapConfigApi(this WebApplication app)
    {
        var cfg = app.MapGroup("/api/config/campaigns").RequireAuthorization(Policies.CanControl);

        cfg.MapGet("/", (CampaignManager m, CampaignRegistry r) => m.Configs().Select(c => View(c, r)));

        cfg.MapGet("/{id}", (string id, CampaignManager m, CampaignRegistry r) =>
            m.Config(id) is { } c ? Results.Ok(View(c, r)) : Results.NotFound());

        var admin = cfg.MapGroup("/").RequireAuthorization(Policies.CanAdmin);

        admin.MapPost("/", async (CampaignOptions input, ClaimsPrincipal p, CampaignManager m, CampaignRegistry r, AuditLog audit) =>
        {
            Normalize(input);
            var result = await m.CreateAsync(input);
            if (!result.Ok) return Problem(result);
            audit.Write(p.UserName(), "crear-campania", input.Id, $"{input.DisplayName} (Asterisk {input.AsteriskHost}, nodo {input.AsteriskNodeId})");
            return Results.Ok(View(m.Config(input.Id)!, r));
        });

        admin.MapPut("/{id}", async (string id, CampaignOptions input, ClaimsPrincipal p, CampaignManager m, CampaignRegistry r, AuditLog audit) =>
        {
            if (m.Config(id) is not { } before) return Results.NotFound();
            input.Id = before.Id; // el Id no cambia; para Predictivo se usa "campaign" (PredictivoCampaign)
            if (string.IsNullOrEmpty(input.AsteriskSecret)) input.AsteriskSecret = before.AsteriskSecret; // vacio = no cambia
            Normalize(input);
            var changes = Diff(before, input);
            if (changes.Count == 0) return Results.Ok(View(before, r));
            var result = await m.UpdateAsync(input);
            if (!result.Ok) return Problem(result);
            foreach (var change in changes) audit.Write(p.UserName(), "parametro", id, change);
            return Results.Ok(View(m.Config(id)!, r));
        });

        admin.MapDelete("/{id}", async (string id, ClaimsPrincipal p, CampaignManager m, UserStore users, AuditLog audit) =>
        {
            var result = await m.DeleteAsync(id);
            if (!result.Ok) return Problem(result);
            // Quita la campania de los usuarios que la tenian asignada.
            foreach (var u in users.All().Where(u => u.Campaigns.Contains(id, StringComparer.OrdinalIgnoreCase)))
                users.Update(u.UserName, x => x.Campaigns.RemoveAll(c => c.Equals(id, StringComparison.OrdinalIgnoreCase)));
            audit.Write(p.UserName(), "borrar-campania", id);
            return Results.NoContent();
        });
    }

    private static IResult Problem(ConfigResult r) =>
        Results.Problem(string.Join("\n", r.Errors), statusCode: 400, title: "Revisa los parametros");

    private static CampaignConfigView View(CampaignOptions c, CampaignRegistry r)
    {
        var engine = r.Get(c.Id);
        var safe = c.Clone();
        var hasSecret = !string.IsNullOrEmpty(safe.AsteriskSecret);
        safe.AsteriskSecret = "";
        return new CampaignConfigView(safe, hasSecret, engine?.Controls.Enabled == true, engine?.IsIdle ?? true,
            engine?.ActiveCallCount ?? 0,
            new ConfigUrls(c.DialerLinkUrl, c.Click2DialUrl, c.AllocateUrl,
                $"{c.AsteriskHost}:{c.AsteriskEventsPort}", $"{c.AsteriskHost}:{c.AsteriskCommandsPort}"));
    }

    /// <summary>Quita espacios sobrantes y asegura la diagonal final de las URLs.</summary>
    private static void Normalize(CampaignOptions c)
    {
        c.Id = c.Id.Trim().ToLowerInvariant();
        foreach (var prop in typeof(CampaignOptions).GetProperties().Where(p => p.PropertyType == typeof(string) && p.CanWrite))
            if (prop.GetValue(c) is string s && prop.Name != nameof(CampaignOptions.AsteriskSecret)) prop.SetValue(c, s.Trim());
        c.DialerLinkBaseUrl = Slash(c.DialerLinkBaseUrl);
        c.Click2DialBaseUrl = Slash(c.Click2DialBaseUrl);
        c.AllocateBaseUrl = Slash(c.AllocateBaseUrl);
        c.Carrier1.Prefix = c.Carrier1.Prefix.Trim(); c.Carrier1.Suffix = c.Carrier1.Suffix.Trim();
        c.Carrier2.Prefix = c.Carrier2.Prefix.Trim(); c.Carrier2.Suffix = c.Carrier2.Suffix.Trim();
        if (string.IsNullOrEmpty(c.DisplayName)) c.DisplayName = c.Id;
    }

    private static string Slash(string url) => url.Length == 0 || url.EndsWith('/') ? url : url + "/";

    /// <summary>Lista de cambios "nombre: antes -> despues" para la bitacora. La contrasena nunca se escribe.</summary>
    public static List<string> Diff(CampaignOptions before, CampaignOptions after)
    {
        var changes = new List<string>();
        foreach (var prop in typeof(CampaignOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanWrite) continue;
            var label = Legacy.TryGetValue(prop.Name, out var l) ? $"{l} ({prop.Name})" : prop.Name;
            if (prop.PropertyType == typeof(TrunkOptions))
            {
                var a = (TrunkOptions)prop.GetValue(before)!;
                var b = (TrunkOptions)prop.GetValue(after)!;
                var trunk = prop.Name == nameof(CampaignOptions.Carrier1) ? "cadenaMarcado/cadenaMarcadoTrk" : "cadenaMarcado2/cadenaMarcadoTrk2";
                if (a.Prefix != b.Prefix || a.Suffix != b.Suffix)
                    changes.Add($"{trunk} ({prop.Name}): {a.Prefix}...{a.Suffix} -> {b.Prefix}...{b.Suffix}");
                continue;
            }
            var va = Format(prop.GetValue(before));
            var vb = Format(prop.GetValue(after));
            if (va == vb) continue;
            changes.Add(prop.Name == nameof(CampaignOptions.AsteriskSecret) ? $"{label}: cambiada" : $"{label}: {va} -> {vb}");
        }
        return changes;
    }

    private static string Format(object? v) => v switch
    {
        null => "",
        double d => d.ToString(CultureInfo.InvariantCulture),
        bool b => b ? "si" : "no",
        _ => v.ToString() ?? "",
    };
}
