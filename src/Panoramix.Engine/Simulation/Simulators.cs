using System.Collections.Concurrent;
using Panoramix.Core.Ami;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;

namespace Panoramix.Engine.Simulation;

/// <summary>Predictivo simulado (modo simulacion y pruebas): entrega registros, agentes y anota cada llamada que recibe.</summary>
public sealed class SimulatedPredictivo(int agents) : IPredictivoClient
{
    private int _lead, _callId;
    public ConcurrentBag<(string Agent, char Status)> AgentStatuses { get; } = [];
    public ConcurrentBag<int> Failures { get; } = [];
    public ConcurrentBag<string> PreAvails { get; } = [];
    public volatile bool AvailAll = true;
    /// <summary>Probabilidad de que un agente firmado aparezca disponible en cada consulta (1 = siempre).</summary>
    public double AvailProbability { get; set; } = 1.0;
    private readonly Random _random = new(7);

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
        Task.FromResult<IReadOnlyList<string>>(AvailAll
            ? Enumerable.Range(1, agents).Where(_ => AvailProbability >= 1 || _random.NextDouble() < AvailProbability).Select(i => i.ToString()).ToList()
            : []);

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
/// Asterisk simulado (modo simulacion y pruebas). Por cada Originate: NewCallerid, Ringing, y a los 2.2 s la mitad contesta y la otra mitad
/// no (colgado a 1 s de timbrar). Al recibir Redirect manda MeetmeJoin y cuelga 1.5 s despues.
/// </summary>
public sealed class SimulatedAsterisk : IAmiGateway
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

