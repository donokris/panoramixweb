using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Panoramix.Core.Ami;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;
using Panoramix.Engine.Services;

namespace Panoramix.Tests;

/// <summary>Predictivo falso: entrega registros, agentes y anota cada llamada que recibe.</summary>
public sealed class FakePredictivo(int agents) : IPredictivoClient
{
    private int _lead, _callId;
    public ConcurrentBag<(string Agent, char Status)> AgentStatuses { get; } = [];
    public ConcurrentBag<int> Failures { get; } = [];
    public ConcurrentBag<string> PreAvails { get; } = [];
    public volatile bool AvailAll = true;

    public Task<Lead?> AllocateLeadAsync(CampaignOptions c, CancellationToken ct)
    {
        var n = Interlocked.Increment(ref _lead);
        return Task.FromResult(LeadParser.TryParse($"{n}|01442{n:0000000}|SOL{n}#442{n:0000000}#Z#0#2026-01-01#C{n}#P{n}#0.01|F"));
    }

    public Task AllocateUpdateAsync(CampaignOptions c, string uTel, int cause, CancellationToken ct) => Task.CompletedTask;
    public Task<string> RequestCallIdAsync(CampaignOptions c, Lead lead, PhoneNumber phone, CancellationToken ct) =>
        Task.FromResult(Interlocked.Increment(ref _callId).ToString());
    public Task SetCallVariablesAsync(CampaignOptions c, IReadOnlyDictionary<string, string> values, CancellationToken ct) => Task.CompletedTask;

    public Task<IReadOnlyList<SignedAgent>> GetSignedAgentsAsync(CampaignOptions c, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SignedAgent>>(Enumerable.Range(1, agents)
            .Select(i => new SignedAgent(i.ToString(), "1030", (8000 + i).ToString(), $"Agente {i}")).ToList());

    public Task<IReadOnlyList<string>> GetPreAvailAsync(CampaignOptions c, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>(AvailAll ? Enumerable.Range(1, agents).Select(i => i.ToString()).ToList() : []);

    public Task SetAgentStatusAsync(CampaignOptions c, string employeeId, char status, double seconds, CancellationToken ct)
    {
        AgentStatuses.Add((employeeId, status));
        return Task.CompletedTask;
    }

    public Task PreAvailAsync(CampaignOptions c, Call call, CancellationToken ct)
    {
        PreAvails.Add(call.Agent!.EmployeeId);
        return Task.CompletedTask;
    }

    public Task FailResponseAsync(CampaignOptions c, Call call, int status, int? cause, string reason, CancellationToken ct)
    {
        Failures.Add(status);
        return Task.CompletedTask;
    }

    public Task UpdatePrecargaAsync(CampaignOptions c, Call call, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Asterisk falso. Por cada Originate: NewCallerid, Ringing, y a los 2.2 s la mitad contesta y la otra mitad
/// no (colgado a 1 s de timbrar). Al recibir Redirect manda MeetmeJoin y cuelga 1.5 s despues.
/// </summary>
public sealed class FakeAsterisk : IAmiGateway
{
    private int _n;
    private readonly ConcurrentDictionary<string, string> _channelUnique = new();
    public ConcurrentBag<string> Sent { get; } = [];
    public event Action<AmiMessage>? EventReceived;
    public bool IsConnected => true;

    public ValueTask SendAsync(string command, CancellationToken ct = default)
    {
        Sent.Add(command);
        var m = AmiMessage.Parse(command);
        var action = m["Action"];
        if (action == "Originate" && m["Context"] == "donothing") _ = SimulateCall(m);
        if (action == "Redirect") _ = SimulateJoin(m["Channel"]);
        if (action == "Hangup") _ = Emit($"Event: Hangup\nChannel: {m["Channel"]}\nUniqueid: {_channelUnique.GetValueOrDefault(m["Channel"])}\nCause: 16\nCause-txt: Normal Clearing", 50);
        return ValueTask.CompletedTask;
    }

    private async Task SimulateCall(AmiMessage originate)
    {
        var n = Interlocked.Increment(ref _n);
        var callerName = originate["CallerID"].Split(' ')[0];
        var channel = $"SIP/c1-{n:0000}";
        var unique = $"1700000000.{n}";
        _channelUnique[channel] = unique;
        await Emit($"Event: NewCallerid\nChannel: {channel}\nCallerIDName: {callerName}\nUniqueid: {unique}", 100);
        await Emit($"Event: Newstate\nChannel: {channel}\nUniqueid: {unique}\nChannelStateDesc: Ringing", 100);
        if (n % 2 == 0)
            await Emit($"Event: Newstate\nChannel: {channel}\nUniqueid: {unique}\nChannelStateDesc: Up", 2200);
        else
            await Emit($"Event: Hangup\nChannel: {channel}\nUniqueid: {unique}\nCause: 19\nCause-txt: No Answer", 1000);
    }

    private async Task SimulateJoin(string channel)
    {
        var unique = _channelUnique.GetValueOrDefault(channel, "");
        await Emit($"Event: MeetmeJoin\nChannel: {channel}\nUniqueid: {unique}", 100);
        await Emit($"Event: Hangup\nChannel: {channel}\nUniqueid: {unique}\nCause: 16\nCause-txt: Normal Clearing", 1500);
    }

    private async Task Emit(string text, int afterMs)
    {
        await Task.Delay(afterMs);
        EventReceived?.Invoke(AmiMessage.Parse(text));
    }
}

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
        var predictivo = new FakePredictivo(agents: 8);
        var asterisk = new FakeAsterisk();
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
        var predictivo = new FakePredictivo(agents: 4) { AvailAll = false };
        var asterisk = new FakeAsterisk();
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
        var engine = new CampaignEngine(Options(), new FakePredictivo(1), new FakeAsterisk(), NullLogger.Instance, Fast());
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
