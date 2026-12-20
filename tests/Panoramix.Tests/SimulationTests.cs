using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Panoramix.Core.Ami;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;
using Panoramix.Engine.Services;
using Panoramix.Engine.Simulation;

namespace Panoramix.Tests;

public static class SimulationTests
{
    private static CampaignOptions Options() => new()
    {
        Id = "sim", AsteriskNodeId = "1030", CostCenter = "CC", MaxLines = 30, InterDialingDelayMs = 50,
        DialerLinkBaseUrl = "http://x/", Click2DialBaseUrl = "http://x/", AllocateBaseUrl = "http://x/",
        Carrier1 = new TrunkOptions { Suffix = "@c1" }, Carrier2 = new TrunkOptions { Suffix = "@c2" },
    };

    private static EngineTimings Fast() => new()
    {
        PreAvailPoll = TimeSpan.FromMilliseconds(200),
        SignedAgentsPoll = TimeSpan.FromMilliseconds(200),
        JoinPauseScale = 0.1,
    };

    [Test]
    public static async Task Simulacion_marca_une_y_califica()
    {
        var predictivo = new SimulatedPredictivo(agents: 8);
        var asterisk = new SimulatedAsterisk();
        var engine = new CampaignEngine(Options(), predictivo, asterisk, NullLogger.Instance, Fast());
        using var cts = new CancellationTokenSource();
        var run = engine.RunAsync(cts.Token);

        await Task.Delay(600); // carga agentes
        Assert.Equal(8, engine.Snapshot().Agents.Count, "agentes firmados");
        engine.Start();
        await Task.Delay(12_000);
        engine.Stop();
        await Task.Delay(3_000); // deja terminar las llamadas en curso
        var snap = engine.Snapshot();
        cts.Cancel();
        await run;

        Console.WriteLine($"        pedidos={snap.Counters.Requested} unidas={snap.Counters.Joined} sin agente={snap.Counters.Dropped} " +
                          $"reintento={snap.Counters.Retry} fallas={string.Join(',', predictivo.Failures.OrderBy(x => x))}");

        Assert.True(snap.Counters.Requested >= 8, "debe haber pedido registros");
        Assert.True(snap.Counters.Joined >= 3, "debe haber unido llamadas con agentes");
        Assert.True(predictivo.PreAvails.Count == snap.Counters.Joined, "pre_avail por cada union");
        Assert.True(predictivo.Failures.All(f => f is 53 or 60), "solo no-contestadas (53) o sin agente (60)");
        Assert.True(snap.Counters.Retry > 0, "causa 19 cuenta como reintento");
        Assert.True(asterisk.Sent.Any(c => c.Contains("meetme kick")), "limpia el meetme antes de unir");
        Assert.Equal(0, snap.Calls.Count(c => c.Status is CallStatus.Allocate or CallStatus.CallReq), "no quedan llamadas colgadas");
        Assert.Equal(snap.Counters.Joined, predictivo.AgentStatuses.Count(s => s.Status == 'A'), "estatus A por union");
    }

    [Test]
    public static async Task Simulacion_sin_agentes_disponibles_no_marca()
    {
        var predictivo = new SimulatedPredictivo(agents: 4) { AvailAll = false };
        var asterisk = new SimulatedAsterisk();
        var engine = new CampaignEngine(Options(), predictivo, asterisk, NullLogger.Instance, Fast());
        using var cts = new CancellationTokenSource();
        var run = engine.RunAsync(cts.Token);
        engine.Start();
        await Task.Delay(2_000);
        var snap = engine.Snapshot();
        cts.Cancel();
        await run;
        Assert.Equal(0, snap.Counters.Requested, "sin avail no se piden registros");
    }

    [Test]
    public static async Task Detener_apaga_crucero_y_regresa_overdial()
    {
        var engine = new CampaignEngine(Options(), new SimulatedPredictivo(1), new SimulatedAsterisk(), NullLogger.Instance, Fast());
        engine.SetOverdial(0.7);
        engine.SetCruiseControl(true);
        Assert.True(!engine.SetOverdial(0.9), "con crucero no se permite overdial manual");
        engine.Stop();
        var s = engine.Snapshot();
        Assert.True(!s.CruiseControl, "crucero apagado");
        Assert.Near(0.001, s.OverdialFactor, "overdial");
        Assert.True(engine.SetMaxRinging(20) && engine.Snapshot().MaxRingingSeconds == 20, "timbrado 20 s");
        Assert.True(!engine.SetMaxRinging(40), "fuera de rango");
        await Task.CompletedTask;
    }
}
