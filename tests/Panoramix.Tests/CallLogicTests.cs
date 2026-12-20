using Panoramix.Core.Ami;
using Panoramix.Core.Calls;
using Panoramix.Core.Configuration;
using Panoramix.Core.Domain;
using Panoramix.Core.Predictivo;

namespace Panoramix.Tests;

public static class CallLogicTests
{
    private static readonly DateTime T0 = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    private static CampaignOptions Options() => new()
    {
        Id = "citisofom", AsteriskNodeId = "1030", CostCenter = "ITS_O_CITI_TDC",
        Carrier1 = new TrunkOptions { Prefix = "SIP/", Suffix = "@c1" },
        Carrier2 = new TrunkOptions { Prefix = "SIP/", Suffix = "@c2" },
    };

    private static Call NewCall(CallStatus status, double secondsAgo, Agent? agent = null)
    {
        var lead = LeadParser.TryParse("123|0444421234567|SOL1#4421234567#Z1#2#2026-01-01#CLI9#PROD7#0.01|M")!;
        var call = new Call
        {
            Id = Guid.NewGuid(), CampaignId = "citisofom", Lead = lead, Phone = LeadParser.ParsePhone(lead.RawPhone),
            CallRegisterId = "555", UniqueId = "1700000000.1", Channel = "SIP/c1-0001", Agent = agent,
        };
        call.SetStatus(status, T0.AddSeconds(-secondsAgo));
        return call;
    }

    private static AmiMessage Hangup(string cause, string text = "") =>
        AmiMessage.Parse($"Event: Hangup\nChannel: SIP/c1-0001\nUniqueid: 1700000000.1\nCause: {cause}\nCause-txt: {text}\n");

    private static T Single<T>(IEnumerable<CallAction> actions) where T : CallAction =>
        actions.OfType<T>().SingleOrDefault() ?? throw new AssertFailed($"se esperaba una accion {typeof(T).Name}");

    [Test]
    public static void Registro_se_interpreta_completo()
    {
        var lead = Assert.NotNull(LeadParser.TryParse("123|0444421234567|SOL1#4421234567#Z1#2#2026-01-01#CLI9#PROD7#0.01|M"), "lead");
        Assert.Equal("123", lead.LeadId);
        Assert.Equal("SOL1", lead.Solicitud);
        Assert.Equal("4421234567", lead.UTel);
        Assert.Equal("Z1", lead.Zona);
        Assert.Equal("CLI9", lead.NumCliente);
        Assert.Equal("PROD7", lead.NumProducto);
        Assert.Equal("M", lead.Marcacion);
    }

    [Test]
    public static void Registro_vacio_o_incompleto_es_null()
    {
        Assert.True(LeadParser.TryParse("NA") is null, "NA");
        Assert.True(LeadParser.TryParse("") is null, "vacio");
        Assert.True(LeadParser.TryParse("123|tel") is null, "faltan campos");
        // CORRECCION: el original truena con IndexOutOfRange; aqui los campos faltantes quedan vacios.
        var partial = Assert.NotNull(LeadParser.TryParse("123|0144212345678|SOL1"), "parcial");
        Assert.Equal("", partial.NumProducto);
    }

    [Test]
    public static void Telefono_fijo_y_celular()
    {
        var fijo = LeadParser.ParsePhone("01 442 123 4567");
        Assert.Equal("01", fijo.DialType);
        Assert.Equal("4421234567", fijo.Number);
        Assert.Equal('F', fijo.SicallLetter);
        var cel = LeadParser.ParsePhone("0444421234567");
        Assert.Equal("044", cel.DialType);
        Assert.Equal("4421234567", cel.Number);
        Assert.Equal('M', cel.SicallLetter);
    }

    [Test]
    public static void Agentes_firmados_y_preavail()
    {
        var agents = PredictivoParsers.ParseSignedAgents("10|1030|8010|101 jlopez Juan Lopez;11|1030|8011|102 x Ana;");
        Assert.Equal(2, agents.Count);
        Assert.Equal("8011", agents[1].Meetme);
        Assert.Equal(0, PredictivoParsers.ParseSignedAgents("<b>Warning</b>: mysqli").Count, "Warning se ignora");
        var ids = PredictivoParsers.ParsePreAvail(" 10; 11|x;");
        Assert.Equal("10,11", string.Join(',', ids));
    }

    [Test]
    public static void Correccion_AMI_respeta_dos_puntos_en_el_valor()
    {
        var m = AmiMessage.Parse("Event: Newstate\r\nChannel: SIP/10.0.0.1:5060-0001\r\nState: Up\r\n");
        Assert.Equal("SIP/10.0.0.1:5060-0001", m["Channel"]);
        Assert.Equal("Up", m["ChannelStateDesc"], "State se renombra como en el original");
    }

    [Test]
    public static void Correccion_causa_se_compara_como_numero()
    {
        // En el original "4" >= "31" era verdadero por comparar texto.
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.Ringing, 5), Hangup("4"), Options(), T0);
        Assert.True(!actions.OfType<CallAction.Count>().Any(c => c.Counter == nameof(CampaignCounters.Cause31Plus)), "causa 4 no es >= 31");
        var a2 = CallLogic.HandleEvent(NewCall(CallStatus.Ringing, 5), Hangup("34"), Options(), T0);
        Assert.True(a2.OfType<CallAction.Count>().Any(c => c.Counter == nameof(CampaignCounters.Cause31Plus)), "causa 34 si");
    }

    [Test]
    public static void Colgado_en_ringback_mayor_a_25s_es_54()
    {
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.Ringing, 30), Hangup("16"), Options(), T0);
        Assert.Equal(HangupCodes.Ringback25Plus, Single<CallAction.ReportFailure>(actions).Status);
        Assert.Equal(nameof(CampaignCounters.NoAnswerPlus25), Single<CallAction.Count>(actions).Counter);
    }

    [Test]
    public static void Correccion_CallAck_largo_se_cuenta_una_vez()
    {
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.CallAck, 30), Hangup("16"), Options(), T0);
        Assert.Equal(HangupCodes.Ringback25Plus, Single<CallAction.ReportFailure>(actions).Status);
        Assert.Equal(nameof(CampaignCounters.NoAnswerPlus25), Single<CallAction.Count>(actions).Counter,
            "el original sumaba error y no-contestada < 25 s");
    }

    [Test]
    public static void Colgado_antes_de_ringback_es_52()
    {
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.CallAck, 3), Hangup("16"), Options(), T0);
        Assert.Equal(HangupCodes.BeforeRingback, Single<CallAction.ReportFailure>(actions).Status);
        Assert.Equal(nameof(CampaignCounters.Errors), Single<CallAction.Count>(actions).Counter);
    }

    [Test]
    public static void Buzon_causa_21_es_55()
    {
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.Ringing, 5), Hangup("21", "Call Rejected"), Options(), T0);
        Assert.Equal(HangupCodes.Rejected, Single<CallAction.ReportFailure>(actions).Status);
    }

    [Test]
    public static void Correccion_sin_agente_no_manda_setagentstatus()
    {
        var actions = CallLogic.HandleEvent(NewCall(CallStatus.Ringing, 5), Hangup("16"), Options(), T0);
        Assert.True(!actions.OfType<CallAction.SetAgentStatus>().Any(), "no hay agente");
    }

    [Test]
    public static void Llamada_unida_regresa_agente_y_manda_sonido()
    {
        var agent = new Agent { EmployeeId = "10", Meetme = "8010", Status = AgentStatus.JoinAck, Since = T0.AddSeconds(-40) };
        var call = NewCall(CallStatus.Joined, 40, agent);
        var actions = CallLogic.HandleEvent(call, Hangup("16"), Options(), T0);
        Assert.Equal('J', Single<CallAction.SetAgentStatus>(actions).Status);
        Assert.Equal(AgentStatus.Swarn, agent.Status);
        Assert.True(Single<CallAction.SendAmi>(actions).Command.Contains("playclose"), "sonido de colgado");
        Assert.True(!actions.OfType<CallAction.ReportFailure>().Any(), "una llamada atendida no es falla");
    }

    [Test]
    public static void Correccion_sin_agente_8s_califica_60_una_sola_vez()
    {
        var call = NewCall(CallStatus.Up, 9);
        var tick = CallLogic.Tick(call, T0);
        Assert.Equal(HangupCodes.NoAgent, Single<CallAction.ReportFailure>(tick).Status);
        Assert.Equal(0, CallLogic.Tick(call, T0).Count, "el segundo tick no repite");
        var hang = CallLogic.HandleEvent(call, Hangup("16"), Options(), T0);
        Assert.True(!hang.OfType<CallAction.ReportFailure>().Any(), "el colgado no vuelve a calificar 60");
        Assert.Equal(nameof(CampaignCounters.Dropped), Single<CallAction.Count>(hang).Counter);
    }

    [Test]
    public static void Contesta_en_menos_de_2s_es_grabadora()
    {
        var call = NewCall(CallStatus.Ringing, 1);
        var ev = AmiMessage.Parse("Event: Newstate\nUniqueid: 1700000000.1\nChannelStateDesc: Up\n");
        var actions = CallLogic.HandleEvent(call, ev, Options(), T0);
        Assert.Equal(CallStatus.Grabad, call.Status);
        Assert.Equal(HangupCodes.AnsweringMachine, Single<CallAction.ReportFailure>(actions).Status);
    }

    [Test]
    public static void Originate_balancea_carriers_y_usa_timbrado_elegido()
    {
        var call = NewCall(CallStatus.CallReq, 0);
        var par = CallLogic.BuildOriginate(call, Options(), CarrierBalance.Both, maxRingingSeconds: 20, sequence: 2);
        Assert.True(par.Contains("Channel: SIP/0444421234567@c1"), "par por C1: " + par);
        Assert.True(par.Contains("Timeout: 20000"), "CORRECCION: 20 s son 20000 ms (antes 22000)");
        Assert.True(par.Contains("CallerID: r555 <ITS_O_CITI_TDCxSOL1x4421234567xZ1xCLI9xPROD7>"), "callerid");
        var non = CallLogic.BuildOriginate(call, Options(), CarrierBalance.Both, 22, 3);
        Assert.True(non.Contains("@c2"), "non por C2");
        var c1 = CallLogic.BuildOriginate(call, Options(), CarrierBalance.C1, 22, 3);
        Assert.True(c1.Contains("@c1"), "forzado a C1");
    }

    [Test]
    public static void Agente_con_mas_espera_gana()
    {
        var agents = new[]
        {
            new Agent { EmployeeId = "1", Status = AgentStatus.Avail, Since = T0.AddSeconds(-5) },
            new Agent { EmployeeId = "2", Status = AgentStatus.Avail, Since = T0.AddSeconds(-30) },
            new Agent { EmployeeId = "3", Status = AgentStatus.Swarn, Since = T0.AddSeconds(-90) },
        };
        Assert.Equal("2", CallLogic.PickAgent(agents, T0)?.EmployeeId);
    }
}
