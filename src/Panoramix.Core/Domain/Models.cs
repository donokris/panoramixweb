namespace Panoramix.Core.Domain;

/// <summary>Estados del agente dentro del predictivo (igual que el original).</summary>
public enum AgentStatus
{
    /// <summary>Firmado en el nodo pero no disponible (Swarn).</summary>
    Swarn,
    /// <summary>Disponible para recibir llamada.</summary>
    Avail,
    /// <summary>Se le asigno una llamada y se esta uniendo.</summary>
    JoinReq,
    /// <summary>Asterisk confirmo que la llamada entro a su meetme.</summary>
    JoinAck,
}

/// <summary>Estados de la llamada (igual que el original).</summary>
public enum CallStatus
{
    Started,
    Allocate,
    CallReq,
    CallAck,
    SesProgress,
    Ringing,
    Up,
    Joining,
    Joined,
    SecJoin,
    Down,
    Failed,
    Grabad,
}

public sealed class Agent
{
    public required string EmployeeId { get; init; }
    public string Meetme { get; set; } = "";
    public string Name { get; set; } = "";
    public AgentStatus Status { get; set; } = AgentStatus.Swarn;

    /// <summary>Desde cuando esta en el estado actual (span en el original).</summary>
    public DateTime Since { get; set; } = DateTime.UtcNow;

    public double SecondsInStatus(DateTime now) => (now - Since).TotalSeconds;
}

/// <summary>Registro entregado por allocatecall.php.</summary>
public sealed record Lead(
    string LeadId,
    string RawPhone,
    string Solicitud,
    string UTel,
    string Zona,
    string NumCliente,
    string NumProducto,
    string Data,
    string Marcacion,
    string OutboundTrunk);

/// <summary>Telefono normalizado: ultimos 10 digitos + tipo de marcacion ("01" fijo, "044"/"045" celular).</summary>
public sealed record PhoneNumber(string Number, string DialType, char SicallLetter);

public sealed class Call
{
    public required Guid Id { get; init; }
    public required string CampaignId { get; init; }
    public CallStatus Status { get; set; } = CallStatus.Started;

    public Lead? Lead { get; set; }
    public PhoneNumber? Phone { get; set; }

    public string CallRegisterId { get; set; } = "";
    public string CallerIdName => "r" + CallRegisterId;
    public string UniqueId { get; set; } = "";
    public string Channel { get; set; } = "";
    public string RecordingId { get; set; } = "";
    public string StatusText { get; set; } = "";

    public Agent? Agent { get; set; }

    /// <summary>Ya se califico 60 (sin agente) al vencer los 8 s; evita mandarlo dos veces.</summary>
    public bool NoAgentReported { get; set; }

    /// <summary>Momento del ultimo cambio de estado relevante (span en el original).</summary>
    public DateTime Since { get; set; } = DateTime.UtcNow;

    public double SecondsInStatus(DateTime now) => (now - Since).TotalSeconds;

    public void SetStatus(CallStatus status, DateTime now)
    {
        Status = status;
        Since = now;
    }

    /// <summary>Estados que cuentan como "llamada viva" para el calculo de ritmo.</summary>
    public bool IsInDialingPhase =>
        Status is CallStatus.Started or CallStatus.Allocate or CallStatus.CallReq
            or CallStatus.CallAck or CallStatus.Up or CallStatus.Ringing;
}

/// <summary>
/// Contadores de la campania. Son los labels de la GUI original.
/// Se manejan con Interlocked para que varios hilos puedan sumar sin perder cuentas.
/// </summary>
public sealed class CampaignCounters
{
    private int _requested, _joined, _errors, _dropped, _noAnswer, _noAnswerPlus25, _answeringMachine, _cause31Plus, _retry, _rejected;

    /// <summary>Registros utilizados (requestcount).</summary>
    public int Requested => Volatile.Read(ref _requested);
    /// <summary>Llamadas completadas con agente (joinedcount).</summary>
    public int Joined => Volatile.Read(ref _joined);
    /// <summary>Colgado antes de ringback (errorcount).</summary>
    public int Errors => Volatile.Read(ref _errors);
    /// <summary>Llamadas sin agente (dropcount).</summary>
    public int Dropped => Volatile.Read(ref _dropped);
    /// <summary>Colgado en ringback menos de 25 s (noansweredcount).</summary>
    public int NoAnswer => Volatile.Read(ref _noAnswer);
    /// <summary>Colgado en ringback 25 s o mas (noansweredcountplus25s).</summary>
    public int NoAnswerPlus25 => Volatile.Read(ref _noAnswerPlus25);
    /// <summary>Contestadas en menos de 2 s, grabadoras (answermachinecount).</summary>
    public int AnsweringMachine => Volatile.Read(ref _answeringMachine);
    /// <summary>Causa de colgado 31 o mayor (llamadasErrror34).</summary>
    public int Cause31Plus => Volatile.Read(ref _cause31Plus);
    /// <summary>Causas 17 y 19 (RetryCall).</summary>
    public int Retry => Volatile.Read(ref _retry);
    /// <summary>Causa 21 Call Rejected, buzon (grabCall).</summary>
    public int Rejected => Volatile.Read(ref _rejected);

    public void AddRequested() => Interlocked.Increment(ref _requested);
    public void AddJoined() => Interlocked.Increment(ref _joined);
    public void AddError() => Interlocked.Increment(ref _errors);
    public void AddDropped() => Interlocked.Increment(ref _dropped);
    public void AddNoAnswer() => Interlocked.Increment(ref _noAnswer);
    public void AddNoAnswerPlus25() => Interlocked.Increment(ref _noAnswerPlus25);
    public void AddAnsweringMachine() => Interlocked.Increment(ref _answeringMachine);
    public void AddCause31Plus() => Interlocked.Increment(ref _cause31Plus);
    public void AddRetry() => Interlocked.Increment(ref _retry);
    public void AddRejected() => Interlocked.Increment(ref _rejected);

    /// <summary>Boton "Reset" de la GUI: solo reinicia lo que alimenta el % de contestacion.</summary>
    public void ResetAnswerRate()
    {
        Interlocked.Exchange(ref _requested, 0);
        Interlocked.Exchange(ref _dropped, 0);
        Interlocked.Exchange(ref _joined, 0);
    }

    /// <summary>Porcentaje de contestacion: (unidas + sin agente) / (pedidos + 0.01) * 100, redondeado.</summary>
    public double AnswerRate => Pacing.PacingMath.AnswerRate(Joined, Dropped, Requested);
}
