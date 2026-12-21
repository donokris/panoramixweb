using System.Collections.Concurrent;
using Panoramix.Core.Ami;
using Panoramix.Core.Calls;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Pacing;
using Panoramix.Core.Predictivo;
using Panoramix.Engine.Infrastructure;

namespace Panoramix.Engine.Services;

/// <summary>Intervalos de los ciclos. Los valores por defecto son los del original.</summary>
public sealed class EngineTimings
{
    public TimeSpan DialerCycle { get; init; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan JoinerCycle { get; init; } = TimeSpan.FromMilliseconds(50);
    public TimeSpan PreAvailPoll { get; init; } = TimeSpan.FromMilliseconds(1500);
    public TimeSpan SignedAgentsPoll { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan WatchdogCycle { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan JoinReqTimeout { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan NoLeadsRetry { get; init; } = TimeSpan.FromSeconds(3);
    public TimeSpan ErrorRetry { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Una llamada sin respuesta de Asterisk por este tiempo se da por perdida y se limpia.</summary>
    public TimeSpan StaleCallTimeout { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>Pausas dentro de la secuencia de union (kick, redirect, unmute).</summary>
    public double JoinPauseScale { get; init; } = 1.0;
}

/// <summary>Controles que hoy estan en la ventana de Panoramix. La API web (Fase 2) los cambia.</summary>
public sealed class CampaignControls
{
    public bool Enabled { get; set; }
    public bool CruiseControl { get; set; }
    public bool Recording { get; set; }
    public CarrierBalance CarrierBalance { get; set; } = CarrierBalance.Both;
    public int MaxRingingSeconds { get; set; } = 22;
}

/// <summary>Foto de la campania para la web y el log.</summary>
public sealed record CampaignSnapshot(
    string Id, string Name, bool Enabled, bool CruiseControl, bool Recording, CarrierBalance CarrierBalance,
    int MaxRingingSeconds, double OverdialFactor, double AnswerRate, int CallsInProcess, int CallsInCallAck,
    int AvailCountMin, int LastStartCalls, int Valve, bool AsteriskConnected,
    CountersView Counters, IReadOnlyList<AgentView> Agents, IReadOnlyList<CallView> Calls);

public sealed record CountersView(int Requested, int Joined, int Errors, int Dropped, int NoAnswer, int NoAnswerPlus25,
    int AnsweringMachine, int Cause31Plus, int Retry, int Rejected);

public sealed record AgentView(string EmployeeId, string Name, string Meetme, AgentStatus Status, double Seconds);

public sealed record CallView(Guid Id, CallStatus Status, double Seconds, string Channel, string Phone, string LeadId,
    string CallRegisterId, string Agent, string Text);

/// <summary>
/// Motor de UNA campania. Reemplaza los 7 hilos de DialerEngine y el hilo por llamada de AsteriskCall.
/// Todo el estado (agentes, llamadas, contadores) se protege con un solo candado (_gate);
/// las llamadas HTTP y AMI se hacen fuera del candado.
/// </summary>
public sealed class CampaignEngine
{
    private readonly CampaignOptions _o;
    private readonly IPredictivoClient _predictivo;
    private readonly IAmiGateway _ami;
    private readonly ILogger _log;
    private readonly EngineTimings _t;
    private readonly TimeProvider _clock;

    private readonly object _gate = new();
    private readonly Dictionary<string, Agent> _agents = new();
    private readonly List<Call> _calls = new();
    private readonly PacingState _pacing = new();
    private PacingResult? _lastPacing;

    // Indices para encontrar la llamada de un evento sin recorrer todas (el original copiaba cada evento a cada llamada).
    private readonly ConcurrentDictionary<string, Call> _byCallerId = new();
    private readonly ConcurrentDictionary<string, Call> _byUniqueId = new();
    private readonly ConcurrentDictionary<string, Call> _byChannel = new();

    public CampaignEngine(CampaignOptions options, IPredictivoClient predictivo, IAmiGateway ami,
        ILogger logger, EngineTimings? timings = null, TimeProvider? clock = null)
    {
        _o = options;
        _predictivo = predictivo;
        _ami = ami;
        _log = logger;
        _t = timings ?? new EngineTimings();
        _clock = clock ?? TimeProvider.System;
        _pacing.OverdialFactor = options.InitialOverdialFactor;
        Controls = new CampaignControls { MaxRingingSeconds = options.MaxRingingSeconds };
        _ami.EventReceived += OnAmiEvent;
    }

    public string Id => _o.Id;

    /// <summary>Detenida y sin llamadas en curso: se puede reconfigurar o borrar sin afectar a nadie.</summary>
    public bool IsIdle { get { lock (_gate) return !Controls.Enabled && _calls.Count == 0; } }

    public int ActiveCallCount { get { lock (_gate) return _calls.Count; } }

    /// <summary>Deja de escuchar los eventos de Asterisk (al reemplazar o borrar la campania).</summary>
    public void Detach() => _ami.EventReceived -= OnAmiEvent;
    public CampaignOptions Options => _o;
    public CampaignControls Controls { get; }
    public CampaignCounters Counters { get; } = new();

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ======================================================================
    // Controles (lo que hacian los botones de gui.vb)
    // ======================================================================

    public void Start() { lock (_gate) Controls.Enabled = true; _log.LogInformation("{Id}: iniciada", Id); }

    /// <summary>Detener: igual que el original, apaga crucero y regresa overdial a 0.001.</summary>
    public void Stop()
    {
        lock (_gate)
        {
            Controls.Enabled = false;
            Controls.CruiseControl = false;
            _pacing.OverdialFactor = 0.001;
        }
        _log.LogInformation("{Id}: detenida", Id);
    }

    public void SetCruiseControl(bool on)
    {
        lock (_gate)
        {
            Controls.CruiseControl = on;
            if (!on) _pacing.OverdialFactor = 0.001;
        }
    }

    /// <summary>Factor de overdial manual. Solo aplica con el crucero apagado (en la GUI el link se deshabilitaba).</summary>
    public bool SetOverdial(double factor)
    {
        if (!double.IsFinite(factor) || factor < 0 || factor > 50) return false;
        lock (_gate)
        {
            if (Controls.CruiseControl) return false;
            _pacing.OverdialFactor = factor;
        }
        return true;
    }

    /// <summary>CORRECCION: en la GUI la opcion "20" ponia 22 s. Aqui el valor es el que se elige.</summary>
    public bool SetMaxRinging(int seconds)
    {
        if (seconds is < 19 or > 32) return false;
        lock (_gate) Controls.MaxRingingSeconds = seconds;
        return true;
    }

    public void SetRecording(bool on) { lock (_gate) Controls.Recording = on; }
    public void SetCarrierBalance(CarrierBalance b) { lock (_gate) Controls.CarrierBalance = b; }
    public void ResetAnswerRate() => Counters.ResetAnswerRate();

    // ======================================================================
    // Ciclos
    // ======================================================================

    public Task RunAsync(CancellationToken ct) => Task.WhenAll(
        Loop("marcador", _t.DialerCycle, DialerCycleAsync, ct),
        Loop("union", _t.JoinerCycle, JoinerCycleAsync, ct),
        Loop("avail", _t.PreAvailPoll, PreAvailCycleAsync, ct),
        Loop("agentes", _t.SignedAgentsPoll, SignedAgentsCycleAsync, ct),
        Loop("vigilante", _t.WatchdogCycle, WatchdogCycleAsync, ct));

    private async Task Loop(string name, TimeSpan every, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await body(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // CORRECCION: en el original una excepcion en un hilo lo mataba sin aviso y el predictivo
                // seguia "encendido" sin marcar. Aqui se registra y el ciclo continua.
                _log.LogError(ex, "{Id}: error en ciclo {Loop}", Id, name);
                if (!await Wait(_t.ErrorRetry, ct)) break;
                continue;
            }
            if (!await Wait(every, ct)) break;
        }
    }

    /// <summary>Espera; devuelve false si se esta apagando el servicio (salida limpia, sin excepcion).</summary>
    private async Task<bool> Wait(TimeSpan t, CancellationToken ct)
    {
        try { await Delay(t, ct); return true; }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>Port de Dialer(): calcula y lanza llamadas.</summary>
    private async Task DialerCycleAsync(CancellationToken ct)
    {
        PacingResult result;
        var now = Now;
        List<(Call Call, CallAction Action)> tickActions = [];
        lock (_gate)
        {
            foreach (var call in _calls.ToList())
            {
                foreach (var a in CallLogic.Tick(call, now)) tickActions.Add((call, a));

                // CORRECCION: si Asterisk nunca respondia, la llamada se quedaba en la lista para siempre
                // y seguia contando como "en proceso", frenando la marcacion.
                if (call.Status is CallStatus.Allocate or CallStatus.CallReq or CallStatus.CallAck
                    && call.CallRegisterId.Length > 0
                    && call.SecondsInStatus(now) > _t.StaleCallTimeout.TotalSeconds)
                {
                    _log.LogWarning("{Id}: llamada {Reg} sin respuesta de Asterisk, se limpia", Id, call.CallRegisterId);
                    _calls.Remove(call);
                    Unindex(call);
                }
            }
        }
        foreach (var (call, a) in tickActions) await Execute(call, a, ct);

        if (!Controls.Enabled) return;

        lock (_gate)
        {
            var avail = _agents.Values.Where(a => a.Status == AgentStatus.Avail).ToList();
            var input = new PacingInput
            {
                AvailCount = avail.Count,
                SignedAgents = _agents.Count,
                LazyCount = _agents.Values.Count(a => a.Status == AgentStatus.Swarn),
                MaxAvailWaitSeconds = avail.Count == 0 ? 0 : avail.Max(a => a.SecondsInStatus(now)),
                Joined = Counters.Joined,
                Dropped = Counters.Dropped,
                Requested = Counters.Requested,
                Calls = _calls.Select(c => new CallSnapshot(c.Status, c.SecondsInStatus(now))).ToList(),
                CruiseControl = Controls.CruiseControl,
            };
            result = PacingCalculator.Step(input, _pacing, _o);
            _lastPacing = result;
        }

        var d = result.Decision;
        if (d.DelayBeforeMs > 0) await Delay(TimeSpan.FromMilliseconds(d.DelayBeforeMs), ct);
        for (var i = 0; i < d.CallsToDial; i++)
        {
            if (!Controls.Enabled) break;
            var call = new Call { Id = Guid.NewGuid(), CampaignId = Id };
            lock (_gate) _calls.Add(call);
            _ = Task.Run(() => OriginateFlowAsync(call, ct), ct);
            if (i < d.CallsToDial - 1 && d.DelayBetweenMs > 0)
                await Delay(TimeSpan.FromMilliseconds(d.DelayBetweenMs), ct);
        }
    }

    /// <summary>Port de ProcOriginateCall(): pide registro, pide callid y manda el Originate.</summary>
    private async Task OriginateFlowAsync(Call call, CancellationToken ct)
    {
        try
        {
            Lead? lead = null;
            while (lead is null)
            {
                if (ct.IsCancellationRequested || !Controls.Enabled) { Drop(call); return; }
                lock (_gate) call.SetStatus(CallStatus.Allocate, Now);
                try { lead = await _predictivo.AllocateLeadAsync(_o, ct); }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // CORRECCION: el original reintentaba al instante (GoTo) y saturaba el servidor.
                    await Delay(_t.ErrorRetry, ct);
                    continue;
                }
                if (lead is null)
                {
                    lock (_gate) call.StatusText = "REGISTROS NO DISPONIBLES";
                    await Delay(_t.NoLeadsRetry, ct);
                }
            }

            Counters.AddRequested();
            var sequence = Counters.Requested;
            var phone = LeadParser.ParsePhone(lead.RawPhone);
            lock (_gate)
            {
                call.Lead = lead;
                call.Phone = phone;
                call.StatusText = lead.Data;
                call.SetStatus(CallStatus.CallReq, Now);
            }

            // CORRECCION: si requestcallid fallaba el hilo moria y la llamada quedaba "en proceso" para siempre.
            var registerId = await _predictivo.RequestCallIdAsync(_o, lead, phone, ct);

            string originate;
            lock (_gate)
            {
                call.CallRegisterId = registerId;
                call.Since = Now;
                _byCallerId[call.CallerIdName] = call;
                originate = CallLogic.BuildOriginate(call, _o, Controls.CarrierBalance, Controls.MaxRingingSeconds, sequence);
            }
            await _ami.SendAsync(originate, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.LogWarning("{Id}: no se pudo originar la llamada ({Error})", Id, ex.Message);
            Drop(call);
        }
    }

    /// <summary>Port de Joiner(): une llamadas contestadas con el agente que mas lleva esperando.</summary>
    private Task JoinerCycleAsync(CancellationToken ct)
    {
        var now = Now;
        List<(Call Call, Agent Agent, double Waited)> joins = [];
        lock (_gate)
        {
            foreach (var call in _calls)
            {
                if (call.Status != CallStatus.Up || call.SecondsInStatus(now) < _o.AmdDelayDeliverySeconds) continue;
                var agent = CallLogic.PickAgent(_agents.Values, now);
                if (agent is null) break;

                // CORRECCION: el original cambiaba a Joining dentro del hilo nuevo; en esos milisegundos el
                // Joiner podia volver a tomar la misma llamada y mandarla a dos agentes.
                var waited = agent.SecondsInStatus(now);
                call.Agent = agent;
                call.Status = CallStatus.Joining;
                agent.Status = AgentStatus.JoinReq;
                agent.Since = now; // CORRECCION: sin esto el vigilante lo regresaba a Swarn casi de inmediato.
                Counters.AddJoined();
                joins.Add((call, agent, waited));
            }
        }
        foreach (var j in joins) _ = Task.Run(() => JoinFlowAsync(j.Call, j.Agent, j.Waited, ct), ct);
        return Task.CompletedTask;
    }

    /// <summary>Port de joinCallProc(): manda la llamada al meetme del agente.</summary>
    private async Task JoinFlowAsync(Call call, Agent agent, double waited, CancellationToken ct)
    {
        try
        {
            await Safe(() => _predictivo.SetAgentStatusAsync(_o, agent.EmployeeId, 'A', waited, ct));
            await Safe(() => _predictivo.SetCallVariablesAsync(_o, new Dictionary<string, string>
            {
                ["callid"] = call.CallRegisterId,
                ["employeeid"] = agent.EmployeeId,
            }, ct));

            // Saca a cualquiera que siga en el meetme del agente (usuarios 2 a 8).
            for (var user = 2; user <= 8; user++)
            {
                await _ami.SendAsync(AmiCommands.MeetmeKick(agent.Meetme, user), ct);
                await Pause(50, ct);
            }

            if (_o.RateRecords) await Safe(() => _predictivo.UpdatePrecargaAsync(_o, call, ct));

            var context = Controls.Recording ? $"meetme-rec-{_o.Id}" : "meetme";
            await _ami.SendAsync(AmiCommands.Redirect(call.Channel, agent.Meetme, context, call.CallerIdName), ct);

            call.RecordingId = "AV_Req";
            await Safe(() => _predictivo.PreAvailAsync(_o, call, ct));
            call.RecordingId = "AV_Ack";

            await Pause(250, ct);
            if (!_o.PredictiveOnPbx)
            {
                await _ami.SendAsync(AmiCommands.MeetmeMuteAll(agent.Meetme), ct);
                await Pause(500, ct);
                await _ami.SendAsync(AmiCommands.MeetmeUnmute(agent.Meetme, 1), ct);
                await _ami.SendAsync(AmiCommands.MeetmeUnmute(agent.Meetme, 2), ct);
            }
            await Pause(400, ct);
            await _ami.SendAsync(AmiCommands.MeetmeUnmute(agent.Meetme, 1), ct);
            await _ami.SendAsync(AmiCommands.MeetmeUnmute(agent.Meetme, 2), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _log.LogError(ex, "{Id}: error uniendo llamada {Reg} con {Agent}", Id, call.CallRegisterId, agent.EmployeeId);
        }
    }

    /// <summary>Port de AvailSeeker(): agentes que pasan de Swarn a Avail.</summary>
    private async Task PreAvailCycleAsync(CancellationToken ct)
    {
        IReadOnlyList<string> ids;
        try { ids = await _predictivo.GetPreAvailAsync(_o, ct); }
        catch (Exception) when (!ct.IsCancellationRequested) { return; }

        var now = Now;
        List<(Agent Agent, double Seconds)> changed = [];
        lock (_gate)
        {
            foreach (var id in ids)
            {
                if (_agents.TryGetValue(id, out var agent) && agent.Status == AgentStatus.Swarn)
                {
                    changed.Add((agent, agent.SecondsInStatus(now)));
                    agent.Status = AgentStatus.Avail;
                    agent.Since = now;
                }
            }
        }
        foreach (var (agent, seconds) in changed)
            await Safe(() => _predictivo.SetAgentStatusAsync(_o, agent.EmployeeId, 'S', seconds, ct));
    }

    /// <summary>Port de SwarnSeeker(): altas y bajas de agentes firmados en el nodo.</summary>
    private async Task SignedAgentsCycleAsync(CancellationToken ct)
    {
        IReadOnlyList<SignedAgent> list;
        try { list = await _predictivo.GetSignedAgentsAsync(_o, ct); }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // CORRECCION: el original hacia "Continue Do" sin esperar y golpeaba el servidor sin pausa.
            return;
        }

        lock (_gate)
        {
            var seen = new HashSet<string>();
            foreach (var s in list)
            {
                seen.Add(s.EmployeeId);
                if (_agents.TryGetValue(s.EmployeeId, out var existing))
                {
                    existing.Meetme = s.Meetme;
                    existing.Name = s.Name;
                }
                else
                {
                    _agents[s.EmployeeId] = new Agent { EmployeeId = s.EmployeeId, Meetme = s.Meetme, Name = s.Name, Since = Now };
                }
            }
            foreach (var gone in _agents.Keys.Where(k => !seen.Contains(k)).ToList())
                _agents.Remove(gone);
        }
    }

    /// <summary>Port de StatusWatchdog(): libera agentes atorados en JoinReq.</summary>
    private async Task WatchdogCycleAsync(CancellationToken ct)
    {
        var now = Now;
        List<(Agent Agent, double Seconds)> stuck = [];
        // CORRECCION: el original protegia esta lista con otro semaforo (sem_avail) distinto al de los demas hilos.
        lock (_gate)
        {
            foreach (var a in _agents.Values)
            {
                if (a.Status == AgentStatus.JoinReq && a.SecondsInStatus(now) > _t.JoinReqTimeout.TotalSeconds)
                {
                    stuck.Add((a, a.SecondsInStatus(now)));
                    a.Status = AgentStatus.Swarn;
                    a.Since = now;
                }
            }
        }
        foreach (var (agent, seconds) in stuck)
        {
            _log.LogWarning("{Id}: agente {Agent} atorado en JoinReq, regresa a Swarn", Id, agent.EmployeeId);
            await Safe(() => _predictivo.SetAgentStatusAsync(_o, agent.EmployeeId, 'J', seconds, ct));
        }
    }

    // ======================================================================
    // Eventos de Asterisk
    // ======================================================================

    private void OnAmiEvent(AmiMessage ev)
    {
        var call = ev.Event switch
        {
            "NewCallerid" or "OriginateResponse" => Lookup(_byCallerId, ev["CallerIDName"].Trim()),
            "Newstate" or "MeetmeJoin" => Lookup(_byUniqueId, ev["Uniqueid"]),
            "Hangup" => Lookup(_byChannel, ev["Channel"]),
            _ => null,
        };
        if (call is null) return;

        IReadOnlyList<CallAction> actions;
        lock (_gate)
        {
            actions = CallLogic.HandleEvent(call, ev, _o, Now);
            if (call.UniqueId.Length > 0) _byUniqueId[call.UniqueId] = call;
            if (call.Channel.Length > 0) _byChannel[call.Channel] = call;
        }
        if (actions.Count == 0) return;
        _ = Task.Run(async () =>
        {
            foreach (var a in actions) await Execute(call, a, CancellationToken.None);
        });
    }

    private static Call? Lookup(ConcurrentDictionary<string, Call> index, string key) =>
        key.Length > 0 && index.TryGetValue(key, out var c) ? c : null;

    private async Task Execute(Call? call, CallAction action, CancellationToken ct)
    {
        switch (action)
        {
            case CallAction.SendAmi a:
                await _ami.SendAsync(a.Command, ct);
                break;
            case CallAction.ReportFailure a when call is not null:
                await Safe(() => _predictivo.FailResponseAsync(_o, call, a.Status, a.AsteriskCause, a.Reason, ct));
                break;
            case CallAction.SetCallVariables a:
                await Safe(() => _predictivo.SetCallVariablesAsync(_o, a.Values, ct));
                break;
            case CallAction.SetAgentStatus a:
                await Safe(() => _predictivo.SetAgentStatusAsync(_o, a.Agent.EmployeeId, a.Status, a.Seconds, ct));
                break;
            case CallAction.AllocateUpdate a:
                await Safe(() => _predictivo.AllocateUpdateAsync(_o, a.UTel, a.Cause, ct));
                break;
            case CallAction.Count a:
                Increment(a.Counter);
                break;
            case CallAction.Remove a when call is not null:
                if (a.AfterMs > 0) await Delay(TimeSpan.FromMilliseconds(a.AfterMs), ct);
                lock (_gate) { _calls.Remove(call); Unindex(call); }
                break;
        }
    }

    private void Increment(string counter)
    {
        switch (counter)
        {
            case nameof(CampaignCounters.Errors): Counters.AddError(); break;
            case nameof(CampaignCounters.Dropped): Counters.AddDropped(); break;
            case nameof(CampaignCounters.NoAnswer): Counters.AddNoAnswer(); break;
            case nameof(CampaignCounters.NoAnswerPlus25): Counters.AddNoAnswerPlus25(); break;
            case nameof(CampaignCounters.AnsweringMachine): Counters.AddAnsweringMachine(); break;
            case nameof(CampaignCounters.Cause31Plus): Counters.AddCause31Plus(); break;
            case nameof(CampaignCounters.Retry): Counters.AddRetry(); break;
            case nameof(CampaignCounters.Rejected): Counters.AddRejected(); break;
        }
    }

    private void Drop(Call call)
    {
        lock (_gate) { _calls.Remove(call); Unindex(call); }
    }

    private void Unindex(Call call)
    {
        if (call.CallRegisterId.Length > 0) _byCallerId.TryRemove(call.CallerIdName, out _);
        if (call.UniqueId.Length > 0) _byUniqueId.TryRemove(call.UniqueId, out _);
        if (call.Channel.Length > 0) _byChannel.TryRemove(call.Channel, out _);
    }

    // ======================================================================
    // Foto para la web
    // ======================================================================

    public CampaignSnapshot Snapshot()
    {
        var now = Now;
        lock (_gate)
        {
            var c = Counters;
            return new CampaignSnapshot(
                Id, string.IsNullOrEmpty(_o.DisplayName) ? _o.Id : _o.DisplayName,
                Controls.Enabled, Controls.CruiseControl, Controls.Recording, Controls.CarrierBalance, Controls.MaxRingingSeconds,
                _pacing.OverdialFactor, c.AnswerRate, _pacing.CallsInProcess, _lastPacing?.CallsInCallAck ?? 0,
                _pacing.AvailCountMin, _lastPacing?.StartCalls ?? 0, _pacing.Valve, _ami.IsConnected,
                new CountersView(c.Requested, c.Joined, c.Errors, c.Dropped, c.NoAnswer, c.NoAnswerPlus25,
                    c.AnsweringMachine, c.Cause31Plus, c.Retry, c.Rejected),
                _agents.Values.Select(a => new AgentView(a.EmployeeId, a.Name, a.Meetme, a.Status, a.SecondsInStatus(now))).ToList(),
                _calls.AsEnumerable().Reverse().Select(x => new CallView(x.Id, x.Status, x.SecondsInStatus(now), x.Channel,
                    x.Phone?.Number ?? "", x.Lead?.LeadId ?? "", x.CallRegisterId, x.Agent?.Name ?? "", x.StatusText)).ToList());
        }
    }

    // ======================================================================
    // Utilidades
    // ======================================================================

    private async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (ex is not OperationCanceledException) { /* ya quedo en log */ }
    }

    private Task Pause(int ms, CancellationToken ct) =>
        Delay(TimeSpan.FromMilliseconds(ms * _t.JoinPauseScale), ct);

    private Task Delay(TimeSpan t, CancellationToken ct) =>
        t <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(t, _clock, ct);
}
