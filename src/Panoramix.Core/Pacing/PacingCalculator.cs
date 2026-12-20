using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;

namespace Panoramix.Core.Pacing;

/// <summary>Funciones numericas compartidas con la GUI y las pruebas.</summary>
public static class PacingMath
{
    /// <summary>% de contestacion del original: Round(((unidas + sin agente) / (pedidos + 0.01)) * 100).</summary>
    public static double AnswerRate(int joined, int dropped, int requested) =>
        Math.Round((joined + dropped) / (requested + 0.01) * 100);

    /// <summary>
    /// Conversion Double -> Integer como la hace VB.NET (CInt / asignacion implicita):
    /// redondeo al par mas cercano (2.5 -> 2, 3.5 -> 4). Se conserva para no cambiar el ritmo.
    /// </summary>
    public static int VbRound(double value)
    {
        if (double.IsNaN(value)) return 0;
        if (value >= int.MaxValue) return int.MaxValue;
        if (value <= int.MinValue) return int.MinValue;
        return (int)Math.Round(value, MidpointRounding.ToEven);
    }

    /// <summary>
    /// Proporcion sin agente / unidas.
    /// CORRECCION: en el original, con unidas = 0 y sin agente > 0 daba Infinito y CInt lanzaba
    /// OverflowException, matando el hilo del marcador. Aqui: sin unidas pero con perdidas = 100 %.
    /// </summary>
    public static double DropRatio(int dropped, int joined) =>
        joined > 0 ? (double)dropped / joined : (dropped > 0 ? 1.0 : 0.0);
}

/// <summary>Una llamada vista por el calculo de ritmo: su estado y cuantos segundos lleva en el.</summary>
public readonly record struct CallSnapshot(CallStatus Status, double SecondsInStatus);

/// <summary>Una foto del momento que recibe el calculador en cada ciclo (cada 500 ms).</summary>
public sealed record PacingInput
{
    /// <summary>Agentes en Avail.</summary>
    public int AvailCount { get; init; }
    /// <summary>Total de agentes firmados (SwarnAgents.Count, en cualquier estado).</summary>
    public int SignedAgents { get; init; }
    /// <summary>Agentes en estado Swarn (lazyCount).</summary>
    public int LazyCount { get; init; }
    /// <summary>Segundos del agente Avail que mas lleva esperando (mayorTiempoEnEspera).</summary>
    public double MaxAvailWaitSeconds { get; init; }

    public int Joined { get; init; }
    public int Dropped { get; init; }
    public int Requested { get; init; }

    /// <summary>Todas las llamadas activas, en cualquier estado.</summary>
    public IReadOnlyList<CallSnapshot> Calls { get; init; } = [];

    public bool CruiseControl { get; init; }
}

/// <summary>
/// Estado que el original guardaba en variables del hilo Dialer y en el DialerEngine.
/// Se conserva entre ciclos. Una instancia por campania.
/// </summary>
public sealed class PacingState
{
    public double OverdialFactor { get; set; } = 0.001;
    public int AvailCountMin { get; set; } = 1;
    public int Valve { get; set; }
    public int ValveTop { get; set; } = 8;
    public int CallsInProcess { get; set; }
}

/// <summary>Como lanzar las llamadas calculadas en este ciclo.</summary>
public sealed record DialDecision
{
    public int CallsToDial { get; init; }
    /// <summary>Espera antes de lanzar (o espera sin lanzar si CallsToDial = 0).</summary>
    public int DelayBeforeMs { get; init; }
    /// <summary>Espera entre llamadas consecutivas.</summary>
    public int DelayBetweenMs { get; init; }
    /// <summary>Letra de depuracion del original (&gt;, o, -, +, A).</summary>
    public string Trace { get; init; } = "";

    public static DialDecision None(int waitMs = 0) => new() { DelayBeforeMs = waitMs };
}

public sealed record PacingResult
{
    public required double AnswerRate { get; init; }
    public required int CallsInProcess { get; init; }
    public required int CallsInCallAck { get; init; }
    public required int StartCalls { get; init; }
    public required DialDecision Decision { get; init; }
    public required double OverdialFactor { get; init; }
    public required int AvailCountMin { get; init; }
    public required int Valve { get; init; }
}

/// <summary>
/// Port del hilo <c>Dialer()</c> de panoramix.vb (version 1 del control de crucero).
/// Es una funcion pura: recibe la foto del momento y el estado, devuelve cuantas llamadas lanzar.
/// No duerme ni llama a nadie; el motor ejecuta la decision.
/// Los valores magicos se conservan tal cual: fueron afinados en produccion entre 2010 y 2017.
/// </summary>
public static class PacingCalculator
{
    /// <summary>Llamadas contestadas necesarias para activar el control de crucero (joincountArranque).</summary>
    public const int WarmUpJoined = 5;

    public static PacingResult Step(PacingInput input, PacingState state, CampaignOptions options)
    {
        var avail = input.AvailCount;
        var swarn = input.SignedAgents;
        var c = PacingMath.AnswerRate(input.Joined, input.Dropped, input.Requested);
        var maxWait = PacingMath.VbRound(input.MaxAvailWaitSeconds);

        // ---- Llamadas en proceso (gcalls) ----
        // Con baja contestacion y muchos agentes no se cuentan Allocate/CallReq/CallAck,
        // porque tardan en convertirse en llamada real (18 abr 15, 31 jul 15).
        var excludePreDial = c < 35 && avail > state.AvailCountMin && swarn > 25;
        int inProcess = 0, inCallAck = 0;
        double oldestRing = 0;
        foreach (var call in input.Calls)
        {
            var counts = excludePreDial
                ? call.Status is CallStatus.Started or CallStatus.Up or CallStatus.Ringing
                : call.Status is CallStatus.Started or CallStatus.Allocate or CallStatus.CallReq
                    or CallStatus.CallAck or CallStatus.Up or CallStatus.Ringing;
            if (counts) inProcess++;
            if (call.Status == CallStatus.CallAck) inCallAck++;
            if (call.Status == CallStatus.Ringing && call.SecondsInStatus > oldestRing) oldestRing = call.SecondsInStatus;
        }
        var oldestRingSeconds = PacingMath.VbRound(oldestRing);
        var previousInProcess = state.CallsInProcess;
        state.CallsInProcess = inProcess;

        // ---- Control de crucero ----
        if (input.CruiseControl && input.Joined >= WarmUpJoined)
            ApplyCruiseControl(state, avail, swarn, c, maxWait, inProcess, previousInProcess, input);

        // ---- Llamadas a generar ----
        var startCalls = PacingMath.VbRound(avail * 1.8 + swarn * state.OverdialFactor - inProcess);

        // Arranque: hasta 5 unidas marca casi una llamada por avail (12 may 11).
        if (input.Joined <= WarmUpJoined)
        {
            if (input.Joined <= WarmUpJoined * 0.5) startCalls = avail - inProcess;
            else if (input.Joined > WarmUpJoined * 0.75) startCalls = PacingMath.VbRound(avail * 1.5 - inProcess);
            else startCalls = PacingMath.VbRound(avail * 1.25 - inProcess);
        }

        // Ring "viejo" de 16 s: una llamada extra.
        if (oldestRingSeconds == 16 && avail > 2 && avail <= state.AvailCountMin && input.CruiseControl)
            startCalls += 1;

        // Freno de canales: no pasar de MaxLines - MaxValidation.
        var activeCalls = input.Calls.Count;
        if (startCalls + activeCalls >= options.MaxLines - options.MaxValidation)
            startCalls = options.MaxLines - activeCalls - options.MaxValidation;

        // Freno por perdida mayor a 5 % (3 sep, 24 nov).
        var dropRatio = PacingMath.DropRatio(input.Dropped, input.Joined);
        if (dropRatio > 0.05 && swarn >= 8)
            startCalls = PacingMath.VbRound(startCalls * (1 - dropRatio) - 1);

        var decision = Decide(startCalls, avail, swarn, c, inProcess, oldestRingSeconds, options);

        return new PacingResult
        {
            AnswerRate = c,
            CallsInProcess = inProcess,
            CallsInCallAck = inCallAck,
            StartCalls = startCalls,
            Decision = decision,
            OverdialFactor = state.OverdialFactor,
            AvailCountMin = state.AvailCountMin,
            Valve = state.Valve,
        };
    }

    private static void ApplyCruiseControl(PacingState s, int avail, int swarn, double c, int w,
        int inProcess, int previousInProcess, PacingInput input)
    {
        s.Valve += 1;
        var valve = s.Valve;

        // Tope de la valvula segun contestacion y numero de agentes.
        if (c >= 40)
        {
            s.ValveTop = swarn < 30 ? 2 : 3;
        }
        else if (swarn <= 37)
        {
            s.ValveTop = c is >= 20 and <= 33 ? 4 : 2;
        }
        else if (swarn > 45)
        {
            s.ValveTop = 2;
            s.AvailCountMin = 4;
        }
        else if (avail >= 15)
        {
            s.ValveTop = 2;
            s.AvailCountMin = 7;
        }
        else
        {
            s.ValveTop = 5;
        }

        // Minimo de avails segun contestacion y perdida.
        if (c >= 50)
        {
            s.AvailCountMin = c >= 60 ? 10 : 7;
        }
        else if (c <= 12)
        {
            s.AvailCountMin = 3;
        }
        else if (PacingMath.DropRatio(input.Dropped, input.Joined) > 0.03)
        {
            if (swarn < 25)
            {
                s.AvailCountMin = 9;
            }
            else
            {
                s.AvailCountMin = 11;
                s.ValveTop = 2;
            }
        }
        else if (swarn <= 45)
        {
            if (c <= 21)
            {
                s.AvailCountMin = 6;
            }
            else
            {
                s.ValveTop = 2;
                s.AvailCountMin = 7;
            }
        }
        else
        {
            s.AvailCountMin = 2;
        }

        var acm = s.AvailCountMin;
        var top = s.ValveTop;
        double od = s.OverdialFactor;

        if (avail > acm)
        {
            if (avail <= 4 && avail + 1 < Math.Round(c / 100 * inProcess))
            {
                // Freno de desaceleracion.
                if (valve == top) od = 0.0001;
            }
            else
            {
                if (avail <= 6) od = c >= 45 && swarn < 30 ? 0.05 : 0.5;
                else if (avail <= 8) od = c >= 45 ? 0.08 : 0.12;
                else if (avail <= 12) od = 0.2;
                else if (avail <= 15) od = 0.24;
                else if (avail <= 30) od = 0.27;
                else od = 0.4;

                if (swarn >= 35) od += 0.45;
                if (swarn >= 50) od += 0.45;

                // "Nitros" por tiempo de espera del agente con baja contestacion.
                var nitro = valve != 0 && avail >= acm && c > 0;
                if (nitro && w is >= 5 and <= 14 && c <= 31) od += avail > 45 ? 3.8 : 1.8;
                if (nitro && w >= 20 && c <= 33) od += 2.2;
                if (nitro && w >= 40 && c < 11) od += 3.1;
                if (nitro && w >= 50) od += 2;
                if (nitro && w >= 70) od += 7;

                // Turbo.
                if (valve >= top && swarn >= 12)
                {
                    if (c <= 45) od += c <= 32 ? 0.12 : 0.1;
                    else if (c > 51) od -= 0.1;

                    if (avail >= acm)
                    {
                        if (w is >= 5 and < 8) od += 0.02;
                        if (w is >= 8 and < 10) od += 0.06;
                        if (w is >= 10 and < 20) od += 0.08;
                        if (w is >= 20 and < 30)
                            od += c <= 35 ? (c < 9 ? 8 : 2) : 0.19;
                        if (w is >= 30 and < 40)
                            od += avail >= 5 && c <= 35 && swarn >= 24 ? (avail >= 12 && c <= 19 ? 4 : 1.85) : 0.25;
                        if (w is >= 40 and <= 60)
                        {
                            od += avail >= 12 && c <= 35 && swarn > 15 ? (c <= 25 ? (c <= 13 ? 10 : 5) : 1) : 0.37;
                            if (avail >= 7 && c <= 19 && swarn >= 12) od += 10;
                            else if (avail >= 7 && c < 12 && swarn > 9) od += 3;
                        }
                        if (w > 60 && avail >= 5) od += 5;
                    }
                }
                // CORRECCION: el original calculaba "lazyfactor" (joined / lazyCount, division entre cero
                // con lazyCount = 0) pero nunca lo aplicaba. Se elimina el calculo muerto.
            }
        }
        else if (valve == top)
        {
            od = 0.001;
        }
        else if (c != 0)
        {
            if (avail < Math.Round(c / 100 * inProcess) + 3)
            {
                od = 0.00001;
            }
            else if (swarn > 0)
            {
                // Formula despejada de startcalls para marcar segun contestacion (factor 1.8).
                od = (avail / (c / 100) - avail * 1.8) / swarn;
                if (avail >= 2 && c < 45 && swarn > 10) od *= 1.29;
                if (w > 11 && inProcess >= previousInProcess && avail > 2 && c < 35)
                    od *= avail == 4 ? 1.35 : 1.2;
            }
        }
        else
        {
            od = c <= 20 ? 0.25 : 0.05; // c == 0 aqui
        }

        if (valve >= top) s.Valve = 0;
        s.OverdialFactor = double.IsFinite(od) ? od : 0.001;
    }

    /// <summary>
    /// Traduce las llamadas calculadas a una accion, segun el modo de marcacion y el numero de agentes.
    /// Port del bloque final de Dialer() (modos normal, desfasado y amex).
    /// </summary>
    public static DialDecision Decide(int startCalls, int avail, int swarn, double c, int inProcess,
        int oldestRingSeconds, CampaignOptions options)
    {
        var delay = options.InterDialingDelayMs;
        var mode = options.DialMode;

        if (swarn > 6 && mode == DialMode.Normal && avail > 1)
        {
            // Maximo 5 por ciclo para no quedarse atorado con baja contestacion (21 abr 15).
            var n = Math.Clamp(startCalls, 0, 5);
            return new DialDecision { CallsToDial = n, DelayBetweenMs = delay, Trace = new string('>', n) };
        }

        if (startCalls <= 0) return DialDecision.None();

        if (mode != DialMode.Amex)
        {
            if (avail == 1 || mode == DialMode.Desfasado)
            {
                if (inProcess == 0)
                    return new DialDecision { CallsToDial = 1, Trace = "-" };

                // Espera a que la llamada en curso tenga oportunidad de contestarse (~7 s promedio).
                var waitForRing =
                    (oldestRingSeconds < 8 && inProcess == 1 && mode != DialMode.Desfasado) ||
                    (oldestRingSeconds < 8 && mode == DialMode.Desfasado && avail == inProcess);
                if (waitForRing)
                    return DialDecision.None(c > 48 ? 4500 + 4000 : 4500);

                return new DialDecision { CallsToDial = 1, DelayBeforeMs = delay, Trace = "o" };
            }

            if (inProcess > avail) return DialDecision.None(delay);
            return new DialDecision { CallsToDial = 1, DelayBeforeMs = 50, Trace = "+" };
        }

        // Modo amex (semi-predictivo, 5 mar 12).
        // CORRECCION: con contestacion 0 el original dividia entre cero (1 / 0 = Infinito) y marcaba
        // sin limite hasta 90 llamadas. Sin datos de contestacion se marca una llamada por agente.
        bool shouldDial;
        if (c <= 0)
        {
            shouldDial = avail >= 1 && inProcess < avail;
        }
        else
        {
            var perAnswer = 1 / (c / 100);
            shouldDial =
                (avail is >= 1 and <= 2 && inProcess < avail && swarn <= 5) ||
                (avail is >= 1 and <= 2 && inProcess < perAnswer - 1 && swarn > 5) ||
                (avail > 2 && inProcess <= Math.Floor(perAnswer) + (avail - 1));
        }

        if (!shouldDial) return DialDecision.None();
        if (inProcess > 90) return DialDecision.None(delay);
        return new DialDecision { CallsToDial = 1, Trace = "A" };
    }
}
