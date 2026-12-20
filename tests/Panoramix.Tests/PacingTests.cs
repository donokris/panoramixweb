using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Pacing;

namespace Panoramix.Tests;

public static class PacingTests
{
    private static CampaignOptions Options(DialMode mode = DialMode.Normal, int maxLines = 240) =>
        new() { Id = "t", DialMode = mode, MaxLines = maxLines, InterDialingDelayMs = 300 };

    private static PacingInput Input(int avail, int signed, int joined = 0, int dropped = 0, int requested = 0,
        bool cruise = false, double maxWait = 0, params CallStatus[] calls) => new()
    {
        AvailCount = avail,
        SignedAgents = signed,
        Joined = joined,
        Dropped = dropped,
        Requested = requested,
        CruiseControl = cruise,
        MaxAvailWaitSeconds = maxWait,
        Calls = calls.Select(s => new CallSnapshot(s, 1)).ToList(),
    };

    [Test]
    public static void Redondeo_es_como_VB()
    {
        Assert.Equal(2, PacingMath.VbRound(2.5));
        Assert.Equal(4, PacingMath.VbRound(3.5));
        Assert.Equal(-2, PacingMath.VbRound(-2.5));
        Assert.Equal(0, PacingMath.VbRound(double.NaN));
    }

    [Test]
    public static void Contestacion_igual_que_la_GUI()
    {
        Assert.Equal(25.0, PacingMath.AnswerRate(100, 2, 400));
        Assert.Equal(0.0, PacingMath.AnswerRate(0, 0, 0));
    }

    [Test]
    public static void Correccion_perdidas_sin_unidas_no_truena()
    {
        // En el original: dropcount 3 / joinedcount 0 = Infinito y CInt lanzaba OverflowException.
        Assert.Equal(1.0, PacingMath.DropRatio(3, 0));
        var r = PacingCalculator.Step(Input(avail: 5, signed: 10, joined: 0, dropped: 3, requested: 10), new PacingState(), Options());
        Assert.True(r.StartCalls <= 0, "con 100 % de perdida debe frenar por completo");
        Assert.Equal(0, r.Decision.CallsToDial, "llamadas");
    }

    [Test]
    public static void Arranque_marca_una_por_avail()
    {
        var r = PacingCalculator.Step(Input(avail: 3, signed: 10), new PacingState(), Options());
        Assert.Equal(3, r.StartCalls, "startcalls");
        Assert.Equal(3, r.Decision.CallsToDial, "llamadas");
        Assert.Equal(300, r.Decision.DelayBetweenMs, "retardo entre llamadas");
    }

    [Test]
    public static void Arranque_resta_llamadas_en_proceso()
    {
        var r = PacingCalculator.Step(Input(3, 10, 0, 0, 0, false, 0, CallStatus.Ringing, CallStatus.CallAck), new PacingState(), Options());
        Assert.Equal(2, r.CallsInProcess, "en proceso");
        Assert.Equal(1, r.StartCalls, "startcalls");
    }

    [Test]
    public static void Modo_normal_maximo_cinco_por_ciclo()
    {
        var r = PacingCalculator.Step(Input(avail: 20, signed: 30), new PacingState(), Options());
        Assert.Equal(20, r.StartCalls, "startcalls");
        Assert.Equal(5, r.Decision.CallsToDial, "llamadas");
    }

    [Test]
    public static void Freno_de_canales_respeta_MaxLines()
    {
        var calls = Enumerable.Repeat(CallStatus.Joined, 8).ToArray();
        var r = PacingCalculator.Step(Input(5, 10, 0, 0, 0, false, 0, calls), new PacingState(), Options(maxLines: 10));
        Assert.Equal(2, r.StartCalls, "solo quedan 2 canales");
    }

    [Test]
    public static void Excluye_preparacion_con_baja_contestacion_y_muchos_agentes()
    {
        // c = 25 (< 35), avail 10 > availCountMin 1, 30 firmados (> 25): CallAck no cuenta.
        var r = PacingCalculator.Step(
            Input(10, 30, 100, 2, 400, false, 0, CallStatus.CallAck, CallStatus.CallReq, CallStatus.Ringing),
            new PacingState(), Options());
        Assert.Equal(1, r.CallsInProcess, "solo cuenta Ringing");
        Assert.Equal(1, r.CallsInCallAck, "CallAck informativo");
    }

    [Test]
    public static void Crucero_primer_ciclo()
    {
        // c = 25, 10 avail, 20 firmados, perdida 2 %. Calculado a mano siguiendo panoramix.vb.
        var state = new PacingState();
        var r = PacingCalculator.Step(Input(10, 20, 100, 2, 400, cruise: true), state, Options());
        Assert.Equal(7, state.AvailCountMin, "availCountMin");
        Assert.Equal(2, state.ValveTop, "tope de valvula");
        Assert.Equal(1, state.Valve, "valvula");
        Assert.Near(0.2, state.OverdialFactor, "overdial");
        Assert.Equal(22, r.StartCalls, "startcalls = 10*1.8 + 20*0.2");
        Assert.Equal(5, r.Decision.CallsToDial, "llamadas");
    }

    [Test]
    public static void Crucero_segundo_ciclo_activa_turbo_y_reinicia_valvula()
    {
        var state = new PacingState();
        var input = Input(10, 20, 100, 2, 400, cruise: true);
        PacingCalculator.Step(input, state, Options());
        var r = PacingCalculator.Step(input, state, Options());
        Assert.Near(0.32, state.OverdialFactor, "overdial = 0.2 + turbo 0.12");
        Assert.Equal(0, state.Valve, "la valvula se reinicia al llegar al tope");
        Assert.Equal(24, r.StartCalls, "startcalls = 18 + 6.4");
    }

    [Test]
    public static void Crucero_no_actua_antes_de_cinco_unidas()
    {
        var state = new PacingState { OverdialFactor = 0.5 };
        PacingCalculator.Step(Input(10, 20, joined: 4, requested: 10, cruise: true), state, Options());
        Assert.Equal(0, state.Valve, "valvula");
        Assert.Near(0.5, state.OverdialFactor, "overdial sin cambio");
    }

    [Test]
    public static void Crucero_freno_con_pocos_avail()
    {
        // avail 2 <= availCountMin; c = 25 (contestacion conocida) y 8 llamadas en proceso:
        // 2 < Round(0.25 * 8) + 3 = 5 -> overdial casi cero.
        var calls = Enumerable.Repeat(CallStatus.Ringing, 8).ToArray();
        var state = new PacingState();
        PacingCalculator.Step(Input(2, 20, 100, 2, 400, true, 0, calls), state, Options());
        Assert.Near(0.00001, state.OverdialFactor, "overdial");
    }

    [Test]
    public static void Modo_desfasado_espera_al_ring_reciente()
    {
        var d = PacingCalculator.Decide(startCalls: 2, avail: 1, swarn: 3, c: 30, inProcess: 1, oldestRingSeconds: 3, Options());
        Assert.Equal(0, d.CallsToDial, "no marca");
        Assert.Equal(4500, d.DelayBeforeMs, "espera 4.5 s");
        var d2 = PacingCalculator.Decide(2, 1, 3, 50, 1, 3, Options());
        Assert.Equal(8500, d2.DelayBeforeMs, "con contestacion > 48 espera 4 s mas");
    }

    [Test]
    public static void Correccion_amex_sin_contestacion_no_divide_entre_cero()
    {
        var o = Options(DialMode.Amex);
        Assert.Equal(1, PacingCalculator.Decide(1, avail: 3, swarn: 10, c: 0, inProcess: 0, 0, o).CallsToDial, "marca");
        Assert.Equal(0, PacingCalculator.Decide(1, avail: 3, swarn: 10, c: 0, inProcess: 3, 0, o).CallsToDial, "ya hay una por agente");
    }

    [Test]
    public static void Amex_con_contestacion_25()
    {
        // avail 3 > 2: marca mientras en proceso <= floor(1/0.25) + (3-1) = 6
        var o = Options(DialMode.Amex);
        Assert.Equal(1, PacingCalculator.Decide(1, 3, 10, 25, 6, 0, o).CallsToDial, "6 en proceso");
        Assert.Equal(0, PacingCalculator.Decide(1, 3, 10, 25, 7, 0, o).CallsToDial, "7 en proceso");
    }
}
