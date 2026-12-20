using System.Text.Json.Serialization;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;
using Panoramix.Engine.Services;

var builder = WebApplication.CreateBuilder(args);

// Configuracion: appsettings.json + appsettings.{Ambiente}.json + variables de entorno (Panoramix__...).
// Las contrasenas van en variables de entorno o en un archivo fuera del repo, nunca en el codigo.
var options = builder.Configuration.GetSection("Panoramix").Get<PanoramixOptions>() ?? new PanoramixOptions();
builder.Services.AddSingleton(options);
builder.Services.AddSingleton<CampaignRegistry>();
builder.Services.AddHttpClient<IPredictivoClient, PredictivoHttpClient>(http => http.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHostedService<EngineHost>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// Fase 1: solo lectura y solo desde la misma maquina (ver appsettings: Urls = http://127.0.0.1:5080).
// En la Fase 2 se agregan login, roles y los endpoints de control.
app.MapGet("/health", (CampaignRegistry r) => Results.Ok(new
{
    status = "ok",
    campaigns = r.All.Select(e => new { e.Id, e.Controls.Enabled }),
}));

app.MapGet("/api/campaigns", (CampaignRegistry r) => r.All.Select(e => e.Snapshot()));

app.MapGet("/api/campaigns/{id}", (string id, CampaignRegistry r) =>
    r.Get(id) is { } e ? Results.Ok(e.Snapshot()) : Results.NotFound());

app.Run();

public partial class Program;
