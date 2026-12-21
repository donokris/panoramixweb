using Microsoft.Extensions.Logging.Abstractions;
using Panoramix.Core.Configuration;
using Panoramix.Engine.Api;
using Panoramix.Engine.Services;
using Panoramix.Engine.Simulation;

namespace Panoramix.Tests;

public static class ConfigTests
{
    private static CampaignOptions Valid() => new()
    {
        Id = "citisofom", DisplayName = "CITI", PredictivoCampaign = "citisofom", CampaignNumber = "1",
        DialerLinkBaseUrl = "http://172.43.62.113/dialer_link/", Click2DialBaseUrl = "http://172.43.62.102/click2dial/",
        AllocateBaseUrl = "http://172.43.62.113/allocate_911/", AsteriskNodeId = "1030", AsteriskHost = "172.43.62.140",
        Carrier1 = new TrunkOptions { Prefix = "SIP/", Suffix = "@prdctvsfm140to130" },
        Carrier2 = new TrunkOptions { Prefix = "SIP/", Suffix = "@prdctvsjr2140to135" },
    };

    [Test]
    public static void Parametros_validos_pasan()
    {
        Assert.Equal(0, Valid().Validate().Count, string.Join(" | ", Valid().Validate()));
    }

    [Test]
    public static void Validacion_detecta_errores_comunes()
    {
        var c = Valid();
        c.DialerLinkBaseUrl = "172.43.62.113/dialer_link";   // falta http://
        c.AsteriskHost = "172.43.62.140 ";                   // con espacio sigue siendo valido (se recorta)
        c.AsteriskNodeId = "nodo";
        c.Carrier1.Suffix = "@prd ctvs";
        c.MaxLines = 0;
        var errors = c.Validate();
        Assert.True(errors.Any(e => e.Contains("dialerprefix")), "dialerprefix sin http");
        Assert.True(errors.Any(e => e.Contains("asterisknodeid")), "nodo no numerico");
        Assert.True(errors.Any(e => e.Contains("troncales")), "troncal con espacio");
        Assert.True(errors.Any(e => e.Contains("lineas")), "maximo de lineas");
        Assert.True(!errors.Any(e => e.Contains("asteriskNodeIP")), "IP valida");
        c.AsteriskHost = "no es ip!";
        Assert.True(c.Validate().Any(e => e.Contains("asteriskNodeIP")), "IP invalida");
    }

    [Test]
    public static void Simulacion_no_exige_Asterisk()
    {
        var c = Valid();
        c.AsteriskHost = "";
        Assert.True(c.Validate(requireAsterisk: true).Count > 0, "real exige IP");
        Assert.Equal(0, c.Validate(requireAsterisk: false).Count, "simulacion no");
    }

    [Test]
    public static void Carpeta_campaign_arma_las_URLs()
    {
        var c = Valid();
        c.PredictivoCampaign = "citibanco";
        Assert.Equal("http://172.43.62.113/dialer_link/citibanco/", c.DialerLinkUrl);
        Assert.Equal("http://172.43.62.102/click2dial/citibanco/", c.Click2DialUrl);
        Assert.Equal("http://172.43.62.113/allocate_911/citibanco/", c.AllocateUrl);
        c.PredictivoCampaign = "";
        Assert.Equal("http://172.43.62.113/dialer_link/citisofom/", c.DialerLinkUrl, "vacio usa el Id");
    }

    [Test]
    public static void Bitacora_usa_nombres_de_panoramix_y_oculta_contrasena()
    {
        var a = Valid();
        a.AsteriskSecret = "vieja";
        var b = a.Clone();
        b.AsteriskHost = "172.43.62.141";
        b.Center = "SJR3";
        b.Carrier2.Suffix = "@nueva";
        b.AsteriskSecret = "nueva";
        var diff = ConfigEndpoints.Diff(a, b);
        Assert.True(diff.Contains("asteriskNodeIP (AsteriskHost): 172.43.62.140 -> 172.43.62.141"), string.Join(" | ", diff));
        Assert.True(diff.Any(d => d.StartsWith("centroPrecarga")), "centroPrecarga");
        Assert.True(diff.Any(d => d.Contains("cadenaMarcadoTrk2") && d.Contains("@nueva")), "troncal 2");
        Assert.True(diff.Contains("passwdPredictivo (AsteriskSecret): cambiada"), "contrasena enmascarada");
        Assert.True(!diff.Any(d => d.Contains("vieja") || d.Contains("nueva -")), "nunca el valor de la contrasena");
        Assert.Equal(0, ConfigEndpoints.Diff(a, a.Clone()).Count, "sin cambios");
    }

    [Test]
    public static void Clone_no_comparte_troncales()
    {
        var a = Valid();
        var b = a.Clone();
        b.Carrier1.Suffix = "@otra";
        Assert.Equal("@prdctvsfm140to130", a.Carrier1.Suffix);
    }

    [Test]
    public static void Primer_arranque_copia_Asterisk_de_appsettings()
    {
        var c = Valid();
        c.AsteriskHost = "";
        c.AsteriskServer = "nodo1030";
        var o = new PanoramixOptions
        {
            Campaigns = [c],
            AsteriskServers = new() { ["nodo1030"] = new AsteriskServerOptions { Host = "10.0.0.9", Username = "u", Secret = "s", CommandsPort = 5039 } },
        };
        var seeded = CampaignStore.FromAppSettings(o).Single();
        Assert.Equal("10.0.0.9", seeded.AsteriskHost);
        Assert.Equal("u", seeded.AsteriskUser);
        Assert.Equal("s", seeded.AsteriskSecret);
    }

    [Test]
    public static async Task No_se_reconfigura_una_campania_marcando()
    {
        var dir = Path.Combine(Path.GetTempPath(), "pnx-" + Guid.NewGuid().ToString("N"));
        var store = new CampaignStore(Path.Combine(dir, "campaigns.json"));
        var registry = new CampaignRegistry();
        var options = new PanoramixOptions { Simulation = true, Campaigns = [Valid()] };
        var manager = new CampaignManager(options, registry, store, new SimulatedPredictivo(1), NullLoggerFactory.Instance);
        using var cts = new CancellationTokenSource();
        await manager.StartAsync(cts.Token);
        Assert.True(store.Exists, "se crea campaigns.json en el primer arranque");

        registry.Get("citisofom")!.Start();
        var changed = Valid();
        changed.Center = "SJR3";
        var refused = await manager.UpdateAsync(changed);
        Assert.True(!refused.Ok && refused.Errors[0].Contains("Deten"), "marcando no se cambia");

        registry.Get("citisofom")!.Stop();
        await Task.Delay(1500); // terminan las llamadas simuladas que hubiera
        for (var i = 0; i < 20 && !registry.Get("citisofom")!.IsIdle; i++) await Task.Delay(500);
        var ok = await manager.UpdateAsync(changed);
        Assert.True(ok.Ok, string.Join(" | ", ok.Errors));
        Assert.Equal("SJR3", registry.Get("citisofom")!.Options.Center, "se aplico");
        Assert.Equal("SJR3", store.Load().Single().Center, "se guardo en el archivo");

        var dup = await manager.CreateAsync(Valid());
        Assert.True(!dup.Ok, "no se repite el Id");
        var second = Valid(); second.Id = "demo2";
        Assert.True((await manager.CreateAsync(second)).Ok, "crear otra");
        Assert.True((await manager.DeleteAsync("demo2")).Ok, "borrar");
        Assert.True(registry.Get("demo2") is null, "ya no esta");
        Assert.Equal(1, store.Load().Count, "archivo con una campania");

        cts.Cancel();
        Directory.Delete(dir, true);
    }
}
