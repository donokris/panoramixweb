using Panoramix.Core.Ami;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;

namespace Panoramix.Core.Calls;

/// <summary>Codigos de calificacion que se mandan a Sicall por failresponse.php.</summary>
public static class HangupCodes
{
    public const int BeforeRingback = 52;   // Colgo antes de ringback
    public const int RingbackUnder25 = 53;  // Colgo en ringback < 25 s
    public const int Ringback25Plus = 54;   // Colgo en ringback >= 25 s
    public const int Rejected = 55;         // Causa 21 "Call Rejected" (buzon)
    public const int AnsweringMachine = 56; // Contesto en menos de 2 s (grabadora)
    public const int NoAgent = 60;          // Contestada sin agente
    public const int OriginateFailed = 70;  // Intento de marcar sin canal disponible
}

/// <summary>Acciones que pide la logica de llamada. El motor las ejecuta (HTTP, AMI, contadores).</summary>
public abstract record CallAction
{
    public sealed record SendAmi(string Command) : CallAction;
    public sealed record ReportFailure(int Status, int? AsteriskCause, string Reason = "F") : CallAction;
    public sealed record SetCallVariables(IReadOnlyDictionary<string, string> Values) : CallAction;
    public sealed record SetAgentStatus(Agent Agent, char Status, double Seconds) : CallAction;
    public sealed record AllocateUpdate(string UTel, int Cause) : CallAction;
    public sealed record Count(string Counter) : CallAction;
    /// <summary>Quitar la llamada de la lista activa despues del retardo indicado.</summary>
    public sealed record Remove(int AfterMs = 0) : CallAction;
}

public static class CallLogic
{
    /// <summary>Contestada y sin agente por mas de este tiempo: se cuelga (3 dic 14).</summary>
    public const double MaxUpWithoutAgentSeconds = 8;

    /// <summary>Contestada en menos de este tiempo: se asume grabadora.</summary>
    public const double AnsweringMachineSeconds = 2;

    /// <summary>
    /// Arma el Originate. Port de ProcOriginateCall.
    /// <paramref name="sequence"/> es el numero de registro pedido; con balanceo 2C los pares van por C1 y los nones por C2.
    /// </summary>
    public static string BuildOriginate(Call call, CampaignOptions o, CarrierBalance balance, int maxRingingSeconds, int sequence)
    {
        var lead = call.Lead ?? throw new InvalidOperationException("La llamada no tiene registro.");
        var phone = call.Phone ?? throw new InvalidOperationException("La llamada no tiene telefono.");

        TrunkOptions trunk;
        if (o.PredictiveOnPbx)
        {
            trunk = balance switch
            {
                CarrierBalance.C1 => o.Carrier1,
                CarrierBalance.C2 => o.Carrier2,
                _ => sequence % 2 == 0 ? o.Carrier1 : o.Carrier2,
            };
        }
        else
        {
            // Sin PBX: fijos por C1, celulares por C2 (1 jun 15).
            trunk = phone.DialType == "01" ? o.Carrier1 : o.Carrier2;
        }

        var channel = trunk.Prefix + phone.DialType + phone.Number + trunk.Suffix;
        var callerIdNumber = o.TelefonicaMode
            ? lead.OutboundTrunk
            : string.Join('x', o.CostCenter, lead.Solicitud, lead.UTel, lead.Zona, lead.NumCliente, lead.NumProducto);

        return AmiCommands.Action("Originate",
            ("Channel", channel),
            ("Timeout", (maxRingingSeconds * 1000).ToString()),
            ("Exten", "0"),
            ("Async", "true"),
            ("CallerID", $"{call.CallerIdName} <{callerIdNumber}>"),
            ("Context", "donothing"),
            ("Variable", $"reCallerID={call.CallerIdName}x{lead.Solicitud} <{o.CostCenter}>"),
            ("Variable", $"SIPADDHEADER=Call-Info:{lead.NumCliente}x{lead.NumProducto}"),
            ("Priority", "1"));
    }

    /// <summary>
    /// Procesa un evento AMI para una llamada. Port de HandleAsteriskEvent con correcciones.
    /// Devuelve las acciones a ejecutar; no hace I/O.
    /// </summary>
    public static IReadOnlyList<CallAction> HandleEvent(Call call, AmiMessage ev, CampaignOptions o, DateTime now)
    {
        var actions = new List<CallAction>();
        var name = ev.Event;

        // Asterisk asigna canal: la llamada ya existe en el conmutador.
        if (name == "NewCallerid" && ev["CallerIDName"].Trim() == call.CallerIdName && call.UniqueId.Length == 0)
        {
            call.UniqueId = ev["Uniqueid"];
            call.Channel = ev["Channel"];
            call.Status = CallStatus.CallAck; // el original no reinicia el reloj aqui
            actions.Add(new CallAction.SetCallVariables(new Dictionary<string, string>
            {
                ["asterisknodeid"] = o.AsteriskNodeId,
                ["callid"] = call.CallRegisterId,
                ["uniqueid"] = call.UniqueId,
                ["channel"] = call.Channel,
                ["rt1"] = call.StatusText,
            }));
            if (o.TelefonicaMode || o.SipCarrierRinging)
                call.SetStatus(CallStatus.Ringing, now);
            return actions;
        }

        var sameCall = call.UniqueId.Length > 0 && ev["Uniqueid"] == call.UniqueId;

        if (name == "Newstate" && sameCall && ev["ChannelStateDesc"] == "Ringing")
        {
            call.SetStatus(CallStatus.Ringing, now);
            return actions;
        }

        if (name == "Newstate" && sameCall && ev["ChannelStateDesc"] == "Up"
            && call.Status is CallStatus.CallAck or CallStatus.Ringing)
        {
            if (call.SecondsInStatus(now) < AnsweringMachineSeconds)
            {
                // Contesto demasiado rapido: grabadora.
                call.SetStatus(CallStatus.Grabad, now);
                actions.Add(new CallAction.Count(nameof(CampaignCounters.AnsweringMachine)));
                actions.Add(new CallAction.SendAmi(AmiCommands.Hangup(call.Channel)));
                actions.Add(new CallAction.ReportFailure(HangupCodes.AnsweringMachine, null));
            }
            else
            {
                call.SetStatus(CallStatus.Up, now);
            }
            actions.Add(new CallAction.SetCallVariables(new Dictionary<string, string>
            {
                ["unixup"] = "now",
                ["callid"] = call.CallRegisterId,
            }));
            return actions;
        }

        if (name == "MeetmeJoin" && sameCall && call.Status != CallStatus.SecJoin)
        {
            call.SetStatus(CallStatus.Joined, now);
            if (call.Agent is not null)
            {
                call.Agent.Status = AgentStatus.JoinAck;
                call.Agent.Since = now;
            }
            return actions;
        }

        if (name == "OriginateResponse" && ev["CallerIDName"] == call.CallerIdName && ev["Response"] == "Failure")
        {
            call.SetStatus(CallStatus.Failed, now);
            actions.Add(new CallAction.ReportFailure(HangupCodes.OriginateFailed, ev.CauseCode,
                "Intento de marcar sin canal disponible"));
            actions.Add(new CallAction.Remove());
            return actions;
        }

        if (name == "Hangup" && call.Channel.Length > 0 && ev["Channel"] == call.Channel)
            return HandleHangup(call, ev, o, now);

        return actions;
    }

    private static IReadOnlyList<CallAction> HandleHangup(Call call, AmiMessage ev, CampaignOptions o, DateTime now)
    {
        var actions = new List<CallAction>();
        var cause = ev.CauseCode;
        var seconds = call.SecondsInStatus(now);

        // CORRECCION: el original mandaba setagentstatus aunque la llamada nunca tuvo agente (employeeid vacio).
        if (call.Agent is not null)
        {
            actions.Add(new CallAction.SetAgentStatus(call.Agent, 'J', call.Agent.SecondsInStatus(now)));
            call.Agent.Status = AgentStatus.Swarn;
            call.Agent.Since = now;
        }

        call.StatusText = $"{ev["Cause"]}|{ev["Cause-txt"]}";

        int? code = null;
        switch (call.Status)
        {
            // CORRECCION: el original contaba CallAck largo dos veces (error y no contestada) y
            // sumaba >= 25 s al contador de < 25 s.
            case CallStatus.CallAck when seconds <= 9:
                code = HangupCodes.BeforeRingback;
                actions.Add(new CallAction.Count(nameof(CampaignCounters.Errors)));
                break;
            case CallStatus.CallAck or CallStatus.Ringing when seconds < 25:
                code = HangupCodes.RingbackUnder25;
                actions.Add(new CallAction.Count(nameof(CampaignCounters.NoAnswer)));
                break;
            case CallStatus.CallAck or CallStatus.Ringing:
                code = HangupCodes.Ringback25Plus;
                actions.Add(new CallAction.Count(nameof(CampaignCounters.NoAnswerPlus25)));
                break;
        }

        if (cause >= 31) actions.Add(new CallAction.Count(nameof(CampaignCounters.Cause31Plus)));

        if (cause is 17 or 19)
        {
            actions.Add(new CallAction.Count(nameof(CampaignCounters.Retry)));
            if (o.CallAgain && call.Lead is not null)
                actions.Add(new CallAction.AllocateUpdate(call.Lead.UTel, cause.Value));
        }

        if (cause == 21 && ev["Cause-txt"] == "Call Rejected")
        {
            code = HangupCodes.Rejected;
            actions.Add(new CallAction.Count(nameof(CampaignCounters.Rejected)));
        }

        if (call.Status == CallStatus.Up)
        {
            actions.Add(new CallAction.Count(nameof(CampaignCounters.Dropped)));
            // CORRECCION: si ya se califico 60 al vencer los 8 s, no se vuelve a mandar.
            code = call.NoAgentReported ? null : HangupCodes.NoAgent;
        }

        if (code is int status)
            actions.Add(new CallAction.ReportFailure(status, cause));

        actions.Add(new CallAction.SetCallVariables(new Dictionary<string, string>
        {
            ["unixdown"] = "now",
            ["callid"] = call.CallRegisterId,
        }));

        if (call.Status == CallStatus.Joined && call.Agent is not null)
            actions.Add(new CallAction.SendAmi(AmiCommands.PlayClose(call.Agent.Meetme)));

        call.SetStatus(CallStatus.Down, now);
        actions.Add(new CallAction.Remove(AfterMs: 1000)); // se deja 1 s visible en pantalla
        return actions;
    }

    /// <summary>
    /// Revision periodica (cada ciclo). CORRECCION: el original solo revisaba los 8 s cuando llegaba
    /// algun evento de Asterisk; si no llegaba ninguno la llamada contestada podia quedarse colgada.
    /// </summary>
    public static IReadOnlyList<CallAction> Tick(Call call, DateTime now)
    {
        if (call.Status == CallStatus.Up && !call.NoAgentReported
            && call.SecondsInStatus(now) > MaxUpWithoutAgentSeconds)
        {
            call.NoAgentReported = true;
            return
            [
                new CallAction.SendAmi(AmiCommands.Hangup(call.Channel)),
                new CallAction.ReportFailure(HangupCodes.NoAgent, null),
            ];
        }
        return [];
    }

    /// <summary>Agente Avail con mas tiempo esperando (regla del Joiner).</summary>
    public static Agent? PickAgent(IEnumerable<Agent> agents, DateTime now) =>
        agents.Where(a => a.Status == AgentStatus.Avail)
              .OrderByDescending(a => a.SecondsInStatus(now))
              .FirstOrDefault();
}
