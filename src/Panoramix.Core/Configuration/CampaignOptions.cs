namespace Panoramix.Core.Configuration;

/// <summary>
/// Modo de marcacion heredado de Panoramix ("normal", "desfasado", "amex").
/// </summary>
public enum DialMode
{
    Normal,
    Desfasado,
    Amex,
}

/// <summary>
/// Balanceo entre los dos carriers: solo C1, solo C2 o alternado (2C).
/// </summary>
public enum CarrierBalance
{
    C1,
    C2,
    Both,
}

/// <summary>
/// Una troncal de salida. Equivale a cadenaMarcado + cadenaMarcadoTrk del Panoramix original.
/// El canal final queda: Prefix + tipoMarcacion + telefono + Suffix. Ej: "SIP/" + "01" + "4421234567" + "@prdctvsfm140to130".
/// </summary>
public sealed class TrunkOptions
{
    public string Prefix { get; set; } = "SIP/";
    public string Suffix { get; set; } = "";
}

/// <summary>
/// Configuracion de UNA campania. Antes eran constantes dentro de panoramix.vb y habia un .exe por campania.
/// Ahora vive en appsettings.json (seccion "Campaigns") y un solo motor maneja varias.
/// </summary>
public sealed class CampaignOptions
{
    /// <summary>Identificador corto y unico (ej. "citisofom"). Se usa en las URLs de Predictivo.</summary>
    public string Id { get; set; } = "";

    /// <summary>Nombre visible en la web.</summary>
    public string DisplayName { get; set; } = "";

    /// <summary>Numero de campania que se manda como r2 a Predictivo (campaignNumber).</summary>
    public string CampaignNumber { get; set; } = "1";

    /// <summary>Centro o base de precarga (centroPrecarga). Ej: "SJR2".</summary>
    public string Center { get; set; } = "";

    /// <summary>Centro de costo que viaja en el CallerID (campaniaCtroCosto). Ej: "ITS_O_CITI_TDC".</summary>
    public string CostCenter { get; set; } = "";

    // ---------------- Servidores de Predictivo ----------------

    /// <summary>Base de dialer_link (dialerprefix sin la campania). Ej: "http://172.43.62.113/dialer_link/".</summary>
    public string DialerLinkBaseUrl { get; set; } = "";

    /// <summary>Base de click2dial (click2dialprefix sin la campania). Ej: "http://172.43.62.102/click2dial/".</summary>
    public string Click2DialBaseUrl { get; set; } = "";

    /// <summary>Base de allocate_911 (precarga_server). Ej: "http://172.43.62.113/allocate_911/".</summary>
    public string AllocateBaseUrl { get; set; } = "";

    // ---------------- Asterisk ----------------

    /// <summary>Id del nodo de Asterisk (asterisknodeid).</summary>
    public string AsteriskNodeId { get; set; } = "";

    /// <summary>Nombre de la conexion AMI (seccion "Asterisk:Servers") que usa esta campania.</summary>
    public string AsteriskServer { get; set; } = "default";

    public TrunkOptions Carrier1 { get; set; } = new();
    public TrunkOptions Carrier2 { get; set; } = new();

    /// <summary>true = predictivoEnPBX "si": se balancean carriers. false = fijo por C1, celular por C2.</summary>
    public bool PredictiveOnPbx { get; set; } = true;

    /// <summary>Campania con carrier SIP: al recibir NewCallerid se pasa a Ringing (CarrierSIP "si").</summary>
    public bool SipCarrierRinging { get; set; }

    /// <summary>Campania "telefonica": usa la troncal que viene en el registro y su propio CallerID.</summary>
    public bool TelefonicaMode { get; set; }

    // ---------------- Ritmo de marcacion ----------------

    public int MaxLines { get; set; } = 240;
    public int MaxValidation { get; set; }
    public DialMode DialMode { get; set; } = DialMode.Normal;

    /// <summary>Retardo entre llamadas (interDailingDelay). Maxcom soporta 600 ms.</summary>
    public int InterDialingDelayMs { get; set; } = 300;

    /// <summary>Segundos que espera una llamada contestada antes de entregarse (amdDelayDelivery).</summary>
    public int AmdDelayDeliverySeconds { get; set; } = 1;

    /// <summary>Tiempo maximo de timbrado en segundos (19 a 32). El original iniciaba en 22.</summary>
    public int MaxRingingSeconds { get; set; } = 22;

    public double InitialOverdialFactor { get; set; } = 0.001;

    // ---------------- Opciones ----------------

    /// <summary>Remarcado por causas 17/19 (callagain).</summary>
    public bool CallAgain { get; set; }

    /// <summary>Calificar registros en precarga al unir (RaiteRecords).</summary>
    public bool RateRecords { get; set; }

    /// <summary>Usar getpre_avail.jsp de Tomcat en lugar de getpre_avail.php.</summary>
    public bool UseTomcatPreAvail { get; set; }
    public string TomcatBaseUrl { get; set; } = "";

    // ---------------- Derivados (no se configuran) ----------------

    public string DialerLinkUrl => Combine(DialerLinkBaseUrl, Id);
    public string Click2DialUrl => Combine(Click2DialBaseUrl, Id);
    public string AllocateUrl => Combine(AllocateBaseUrl, Id);

    private static string Combine(string baseUrl, string id) =>
        baseUrl.TrimEnd('/') + "/" + id.Trim('/') + "/";

    /// <summary>Valida lo minimo para arrancar. Devuelve la lista de errores (vacia = OK).</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Id)) errors.Add("Id es obligatorio.");
        if (string.IsNullOrWhiteSpace(DialerLinkBaseUrl)) errors.Add($"{Id}: DialerLinkBaseUrl es obligatorio.");
        if (string.IsNullOrWhiteSpace(Click2DialBaseUrl)) errors.Add($"{Id}: Click2DialBaseUrl es obligatorio.");
        if (string.IsNullOrWhiteSpace(AllocateBaseUrl)) errors.Add($"{Id}: AllocateBaseUrl es obligatorio.");
        if (string.IsNullOrWhiteSpace(AsteriskNodeId)) errors.Add($"{Id}: AsteriskNodeId es obligatorio.");
        if (MaxLines <= 0) errors.Add($"{Id}: MaxLines debe ser mayor a 0.");
        if (MaxRingingSeconds is < 19 or > 32) errors.Add($"{Id}: MaxRingingSeconds debe estar entre 19 y 32.");
        if (UseTomcatPreAvail && string.IsNullOrWhiteSpace(TomcatBaseUrl)) errors.Add($"{Id}: TomcatBaseUrl es obligatorio con UseTomcatPreAvail.");
        return errors;
    }
}

/// <summary>Conexion AMI. Usuario y contrasena NO van en el codigo: van en secretos o variables de entorno.</summary>
public sealed class AsteriskServerOptions
{
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>Puerto de eventos (5038 en el original).</summary>
    public int EventsPort { get; set; } = 5038;

    /// <summary>Puerto para comandos; el original usaba un proxy en 5039.</summary>
    public int CommandsPort { get; set; } = 5039;

    public string Username { get; set; } = "";
    public string Secret { get; set; } = "";
}
