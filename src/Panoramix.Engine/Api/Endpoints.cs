using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Panoramix.Core.Configuration;
using Panoramix.Engine.Security;
using Panoramix.Engine.Services;

namespace Panoramix.Engine.Api;

public sealed record LoginRequest(string UserName, string Password);
public sealed record ChangePasswordRequest(string Current, string New);
public sealed record ToggleRequest(bool On);
public sealed record NumberRequest(double Value);
public sealed record BalanceRequest(CarrierBalance Value);
public sealed record CreateUserRequest(string UserName, string? DisplayName, string Role, string Password, List<string>? Campaigns);
public sealed record UpdateUserRequest(string? DisplayName, string? Role, bool? Active, List<string>? Campaigns, string? Password);
public sealed record MeResponse(string UserName, string DisplayName, string Role, bool CanControl, bool CanAdmin);

public static class Endpoints
{
    public static void MapPanoramixApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ------------------------------ Sesion ------------------------------
        var auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (LoginRequest req, UserStore users, AuditLog audit, HttpContext http) =>
        {
            var user = users.Authenticate(req.UserName ?? "", req.Password ?? "");
            if (user is null)
            {
                audit.Write(req.UserName ?? "?", "login-fallido", "sesion", http.Connection.RemoteIpAddress?.ToString() ?? "");
                return Results.Problem("Usuario o contrasena incorrectos.", statusCode: 401);
            }
            var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.Name, user.UserName),
                new Claim(ClaimTypes.Role, user.Role),
            ], CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            audit.Write(user.UserName, "login", "sesion", http.Connection.RemoteIpAddress?.ToString() ?? "");
            return Results.Ok(Me(user));
        }).RequireRateLimiting("login").AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();

        auth.MapGet("/me", (ClaimsPrincipal p, UserStore users) =>
            CurrentUser(p, users) is { } u ? Results.Ok(Me(u)) : Results.Unauthorized()).RequireAuthorization();

        auth.MapPost("/password", (ChangePasswordRequest req, ClaimsPrincipal p, UserStore users, AuditLog audit) =>
        {
            var u = CurrentUser(p, users);
            if (u is null || users.Authenticate(u.UserName, req.Current ?? "") is null)
                return Results.Problem("La contrasena actual no es correcta.", statusCode: 400);
            if (PasswordHasher.Weakness(req.New ?? "") is { } weak) return Results.Problem(weak, statusCode: 400);
            users.Update(u.UserName, x => x.PasswordHash = PasswordHasher.Hash(req.New!));
            audit.Write(u.UserName, "cambio-contrasena", "sesion");
            return Results.NoContent();
        }).RequireAuthorization();

        // ------------------------------ Campanias ------------------------------
        var campaigns = api.MapGroup("/campaigns").RequireAuthorization();

        campaigns.MapGet("/", (ClaimsPrincipal p, UserStore users, CampaignRegistry registry) =>
        {
            var u = CurrentUser(p, users);
            return registry.All.Where(e => u?.CanSee(e.Id) == true)
                .Select(e => new { e.Id, Name = string.IsNullOrEmpty(e.Options.DisplayName) ? e.Id : e.Options.DisplayName });
        });

        campaigns.MapGet("/{id}", (string id, ClaimsPrincipal p, UserStore users, CampaignRegistry registry) =>
            Visible(id, p, users, registry) is { } e ? Results.Ok(e.Snapshot()) : Results.NotFound());

        campaigns.MapGet("/{id}/history", (string id, ClaimsPrincipal p, UserStore users, CampaignRegistry registry, CampaignHistory history) =>
            Visible(id, p, users, registry) is { } e ? Results.Ok(history.Get(e.Id)) : Results.NotFound());

        campaigns.MapGet("/{id}/info", (string id, ClaimsPrincipal p, UserStore users, CampaignRegistry registry) =>
        {
            if (Visible(id, p, users, registry) is not { } e) return Results.NotFound();
            var o = e.Options;
            // El boton "Help" de la GUI: datos de conexion, sin contrasenas.
            return Results.Ok(new
            {
                o.Id, o.DisplayName, o.CampaignNumber, o.Center, o.CostCenter, o.AsteriskNodeId, o.AsteriskHost,
                Predictivo = o.PredictivoFolder, Gateways = o.GatewayInfo,
                Carrier1 = o.Carrier1.Suffix, Carrier2 = o.Carrier2.Suffix, o.MaxLines, o.MaxValidation,
                DialMode = o.DialMode.ToString(), o.InterDialingDelayMs, o.PredictiveOnPbx,
            });
        });

        var control = campaigns.MapGroup("/{id}").RequireAuthorization(Policies.CanControl);

        control.MapPost("/start", (string id, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "iniciar", "", e => { e.Start(); return true; }));

        control.MapPost("/stop", (string id, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "detener", "", e => { e.Stop(); return true; }));

        control.MapPut("/cruise", (string id, ToggleRequest req, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "control-crucero", OnOff(req.On), e => { e.SetCruiseControl(req.On); return true; }));

        control.MapPut("/overdial", (string id, NumberRequest req, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "overdial", req.Value.ToString(CultureInfo.InvariantCulture), e => e.SetOverdial(req.Value),
                "No se puede: el control de crucero esta encendido o el valor esta fuera de 0 a 50."));

        control.MapPut("/max-ringing", (string id, NumberRequest req, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "timbrado", $"{req.Value} s", e => e.SetMaxRinging((int)req.Value),
                "El timbrado debe estar entre 19 y 32 segundos."));

        control.MapPut("/carrier-balance", (string id, BalanceRequest req, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "balanceo", req.Value.ToString(), e => { e.SetCarrierBalance(req.Value); return true; }));

        control.MapPut("/recording", (string id, ToggleRequest req, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "grabadora", OnOff(req.On), e => { e.SetRecording(req.On); return true; }));

        control.MapPost("/counters/reset", (string id, HttpContext h, UserStore u, CampaignRegistry r, AuditLog a) =>
            Act(id, h, u, r, a, "reset-contestacion", "", e => { e.ResetAnswerRate(); return true; }));

        // ------------------------------ Bitacora ------------------------------
        api.MapGet("/audit", (string? campaign, int? take, ClaimsPrincipal p, UserStore users, AuditLog audit) =>
        {
            var u = CurrentUser(p, users)!;
            var rows = audit.Recent(Math.Clamp(take ?? 200, 1, 500), campaign);
            return u.Role == Roles.Admin ? rows : rows.Where(x => x.Target == "sesion" ? x.User == u.UserName : u.CanSee(x.Target)).ToList();
        }).RequireAuthorization(Policies.CanControl);

        // ------------------------------ Usuarios ------------------------------
        var admin = api.MapGroup("/users").RequireAuthorization(Policies.CanAdmin);

        admin.MapGet("/", (UserStore users) => users.All().Select(UserView.From));

        admin.MapPost("/", (CreateUserRequest req, ClaimsPrincipal p, UserStore users, CampaignRegistry registry, AuditLog audit) =>
        {
            if (UnknownCampaign(req.Campaigns, registry) is { } bad) return Results.Problem($"No existe la campania {bad}.", statusCode: 400);
            var error = users.Create(req.UserName ?? "", req.DisplayName ?? "", req.Role ?? "", req.Password ?? "", req.Campaigns);
            if (error is not null) return Results.Problem(error, statusCode: 400);
            audit.Write(p.UserName(), "crear-usuario", "usuarios", $"{req.UserName} ({req.Role})");
            return Results.Ok(UserView.From(users.Find(req.UserName!)!));
        });

        admin.MapPut("/{name}", (string name, UpdateUserRequest req, ClaimsPrincipal p, UserStore users, CampaignRegistry registry, AuditLog audit) =>
        {
            var target = users.Find(name);
            if (target is null) return Results.NotFound();
            if (req.Role is { } role && !Roles.IsValid(role)) return Results.Problem("Rol invalido.", statusCode: 400);
            if (req.Password is { Length: > 0 } pw && PasswordHasher.Weakness(pw) is { } weak) return Results.Problem(weak, statusCode: 400);
            if (UnknownCampaign(req.Campaigns, registry) is { } bad) return Results.Problem($"No existe la campania {bad}.", statusCode: 400);
            var losesAdmin = target.Role == Roles.Admin && target.Active &&
                ((req.Role is not null && req.Role != Roles.Admin) || req.Active == false);
            if (losesAdmin && users.ActiveAdmins() <= 1) return Results.Problem("Debe quedar al menos un administrador activo.", statusCode: 400);

            users.Update(name, u =>
            {
                if (req.DisplayName is { } d) u.DisplayName = d.Trim();
                if (req.Role is { } r) u.Role = r;
                if (req.Active is { } a) u.Active = a;
                if (req.Campaigns is { } c) u.Campaigns = c;
                if (req.Password is { Length: > 0 } pw2) u.PasswordHash = PasswordHasher.Hash(pw2);
            });
            var changes = string.Join(", ", new[]
            {
                req.Role is null ? null : $"rol {req.Role}", req.Active is null ? null : (req.Active.Value ? "activo" : "inactivo"),
                req.Campaigns is null ? null : $"campanias [{string.Join(' ', req.Campaigns)}]",
                string.IsNullOrEmpty(req.Password) ? null : "contrasena",
            }.Where(x => x is not null));
            audit.Write(p.UserName(), "editar-usuario", "usuarios", $"{name}: {changes}");
            return Results.Ok(UserView.From(users.Find(name)!));
        });

        admin.MapDelete("/{name}", (string name, ClaimsPrincipal p, UserStore users, AuditLog audit) =>
        {
            var target = users.Find(name);
            if (target is null) return Results.NotFound();
            if (target.UserName.Equals(p.UserName(), StringComparison.OrdinalIgnoreCase))
                return Results.Problem("No puedes borrar tu propio usuario.", statusCode: 400);
            if (target.Role == Roles.Admin && target.Active && users.ActiveAdmins() <= 1)
                return Results.Problem("Debe quedar al menos un administrador activo.", statusCode: 400);
            users.Delete(name);
            audit.Write(p.UserName(), "borrar-usuario", "usuarios", name);
            return Results.NoContent();
        });
    }

    private static string OnOff(bool on) => on ? "encendido" : "apagado";

    private static MeResponse Me(UserRecord u) =>
        new(u.UserName, u.DisplayName, u.Role, u.Role is Roles.Admin or Roles.Supervisor, u.Role == Roles.Admin);

    /// <summary>Se relee del archivo en cada peticion: si un admin desactiva o cambia de rol a alguien, aplica de inmediato.</summary>
    private static UserRecord? CurrentUser(ClaimsPrincipal p, UserStore users) =>
        users.Find(p.UserName()) is { Active: true } u ? u : null;

    private static CampaignEngine? Visible(string id, ClaimsPrincipal p, UserStore users, CampaignRegistry registry) =>
        registry.Get(id) is { } e && CurrentUser(p, users)?.CanSee(e.Id) == true ? e : null;

    private static string? UnknownCampaign(IEnumerable<string>? ids, CampaignRegistry registry) =>
        ids?.FirstOrDefault(id => registry.Get(id) is null);

    private static IResult Act(string id, HttpContext http, UserStore users, CampaignRegistry registry, AuditLog audit,
        string action, string detail, Func<CampaignEngine, bool> apply, string? failMessage = null)
    {
        var user = CurrentUser(http.User, users);
        if (user is null || user.Role == Roles.Monitor) return Results.Forbid();
        if (Visible(id, http.User, users, registry) is not { } engine) return Results.NotFound();
        if (!apply(engine)) return Results.Problem(failMessage ?? "No se pudo aplicar.", statusCode: 400);
        audit.Write(user.UserName, action, engine.Id, detail);
        return Results.Ok(engine.Snapshot());
    }
}
