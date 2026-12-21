using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Api;
using Panoramix.Engine.Infrastructure;
using Panoramix.Engine.Security;
using Panoramix.Engine.Services;

var builder = WebApplication.CreateBuilder(args);

// ---------------------------------------------------------------------------------------
// Configuracion: appsettings.json + appsettings.{Ambiente}.json + variables de entorno (Panoramix__...).
// Las contrasenas van en variables de entorno (/etc/panoramix.env), nunca en el codigo.
// ---------------------------------------------------------------------------------------
var options = builder.Configuration.GetSection("Panoramix").Get<PanoramixOptions>() ?? new PanoramixOptions();
var dataDir = builder.Configuration["Panoramix:DataDirectory"] ?? Path.Combine(builder.Environment.ContentRootPath, "data");
Directory.CreateDirectory(dataDir);

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<CampaignRegistry>();
builder.Services.AddSingleton<CampaignHistory>();
builder.Services.AddSingleton(new UserStore(Path.Combine(dataDir, "users.json")));
builder.Services.AddSingleton(new AuditLog(Path.Combine(dataDir, "audit.jsonl")));
builder.Services.AddSingleton(new CampaignStore(Path.Combine(dataDir, "campaigns.json")));
builder.Services.AddSingleton<CampaignManager>();
builder.Services.AddHttpClient<IPredictivoClient, PredictivoHttpClient>(http => http.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<EngineHost>();
builder.Services.AddHostedService<LiveBroadcaster>();

var json = (JsonSerializerOptionsSetter)(o => o.Converters.Add(new JsonStringEnumConverter()));
builder.Services.ConfigureHttpJsonOptions(o => json(o.SerializerOptions));
builder.Services.AddSignalR().AddJsonProtocol(o => json(o.PayloadSerializerOptions));

// ---------------------------------------------------------------------------------------
// Seguridad: sesion con cookie, roles y limite de intentos de login.
// ---------------------------------------------------------------------------------------
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")))
    .SetApplicationName("panoramix");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "panoramix";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(10); // un turno
    o.SlidingExpiration = true;
    // Es una API: responde 401/403 en lugar de redirigir.
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.CanControl, p => p.RequireRole(Roles.Admin, Roles.Supervisor))
    .AddPolicy(Policies.CanAdmin, p => p.RequireRole(Roles.Admin));
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    o.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(5) }));
});

var app = builder.Build();

// Primer arranque: si no hay usuarios, crea "admin" con la contrasena de Panoramix__BootstrapAdminPassword.
var users = app.Services.GetRequiredService<UserStore>();
if (users.IsEmpty)
{
    var pw = app.Configuration["Panoramix:BootstrapAdminPassword"];
    if (string.IsNullOrEmpty(pw))
        app.Logger.LogWarning("No hay usuarios. Define Panoramix__BootstrapAdminPassword y reinicia para crear 'admin'.");
    else if (users.Create("admin", "Administrador", Roles.Admin, pw) is { } error)
        app.Logger.LogError("No se pudo crear el administrador inicial: {Error}", error);
    else
        app.Logger.LogInformation("Usuario 'admin' creado. Cambia la contrasena al entrar y quita la variable.");
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// Proteccion CSRF: toda peticion que cambia algo debe traer este encabezado. Un sitio ajeno no puede
// agregarlo sin permiso CORS (que no se da), y la cookie es SameSite=Strict.
app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method)
        && ctx.Request.Headers["X-Panoramix"] != "1")
    {
        ctx.Response.StatusCode = 400;
        await ctx.Response.WriteAsJsonAsync(new { title = "Falta el encabezado X-Panoramix." });
        return;
    }
    await next();
});

app.MapGet("/health", (CampaignRegistry r) => Results.Ok(new { status = "ok", campaigns = r.All.Count }));
app.MapPanoramixApi();
app.MapConfigApi();
app.MapHub<CampaignHub>("/hubs/campaigns");
app.MapFallbackToFile("index.html"); // rutas de la aplicacion Vue

app.Run();

delegate void JsonSerializerOptionsSetter(System.Text.Json.JsonSerializerOptions o);

public partial class Program;
