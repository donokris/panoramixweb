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

    /// <summary>
    /// Carpeta de la campania en Predictivo (variable "campaign" del original). Ej: "citisofom".
    /// Se agrega al final de dialerprefix, click2dialprefix y allocate_911. Vacio = se usa Id.
    /// </summary>
    public string PredictivoCampaign { get; set; } = "";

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

    /// <summary>
    /// (Compatibilidad) Nombre de una conexion en "AsteriskServers" de appsettings.
    /// Solo se usa la primera vez para llenar AsteriskHost, puertos y usuario.
    /// </summary>
    public string AsteriskServer { get; set; } = "";

    /// <summary>IP del Asterisk (asteriskNodeIP). Ej: "172.43.62.140".</summary>
    public string AsteriskHost { get; set; } = "";
    public int AsteriskEventsPort { get; set; } = 5038;
    /// <summary>Puerto de comandos (puertoProxy en el original: 5039).</summary>
    public int AsteriskCommandsPort { get; set; } = 5039;
    /// <summary>Usuario AMI (usrPredictivo).</summary>
    public string AsteriskUser { get; set; } = "";
    /// <summary>Contrasena AMI (passwdPredictivo). Nunca se muestra en la web.</summary>
    public string AsteriskSecret { get; set; } = "";

    /// <summary>Gateways SIP, solo informativo (gwSIP). Ej: "62.130 DIR &amp; 62.135 DIR".</summary>
    public string GatewayInfo { get; set; } = "";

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

    /// <summary>Carpeta efectiva en Predictivo.</summary>
    public string PredictivoFolder => string.IsNullOrWhiteSpace(PredictivoCampaign) ? Id : PredictivoCampaign.Trim();

    public string DialerLinkUrl => Combine(DialerLinkBaseUrl, PredictivoFolder);
    public string Click2DialUrl => Combine(Click2DialBaseUrl, PredictivoFolder);
    public string AllocateUrl => Combine(AllocateBaseUrl, PredictivoFolder);

    /// <summary>Llave de la conexion AMI: campanias con el mismo Asterisk y usuario comparten conexion.</summary>
    public string AmiKey => $"{AsteriskHost.Trim()}|{AsteriskEventsPort}|{AsteriskCommandsPort}|{AsteriskUser}";

    public CampaignOptions Clone()
    {
        var c = (CampaignOptions)MemberwiseClone();
        c.Carrier1 = new TrunkOptions { Prefix = Carrier1.Prefix, Suffix = Carrier1.Suffix };
        c.Carrier2 = new TrunkOptions { Prefix = Carrier2.Prefix, Suffix = Carrier2.Suffix };
        return c;
    }

    private static string Combine(string baseUrl, string id) =>
        baseUrl.TrimEnd('/') + "/" + id.Trim('/') + "/";

    /// <summary>
    /// Valida la configuracion. Devuelve la lista de errores en espanol (vacia = OK).
    /// <paramref name="requireAsterisk"/> = false en modo simulacion.
    /// </summary>
    public IReadOnlyList<string> Validate(bool requireAsterisk = true)
    {
        var errors = new List<string>();
        var name = string.IsNullOrWhiteSpace(Id) ? "(sin id)" : Id;

        if (!IsSlug(Id)) errors.Add("Id: de 2 a 40 letras minusculas, numeros, guion o guion bajo (ej. citisofom).");
        if (!string.IsNullOrWhiteSpace(PredictivoCampaign) && !IsSlug(PredictivoCampaign.Trim(), allowUpper: true))
            errors.Add($"{name}: campaign solo puede tener letras, numeros, guion o guion bajo.");
        if (!IsHttpUrl(DialerLinkBaseUrl)) errors.Add($"{name}: dialerprefix debe ser una URL http:// o https:// valida.");
        if (!IsHttpUrl(Click2DialBaseUrl)) errors.Add($"{name}: click2dialprefix debe ser una URL http:// o https:// valida.");
        if (!IsHttpUrl(AllocateBaseUrl)) errors.Add($"{name}: servidor de precarga debe ser una URL http:// o https:// valida.");
        if (string.IsNullOrWhiteSpace(AsteriskNodeId) || !AsteriskNodeId.Trim().All(char.IsDigit))
            errors.Add($"{name}: asterisknodeid debe ser un numero.");
        if (string.IsNullOrWhiteSpace(CampaignNumber)) errors.Add($"{name}: numero de campania (r2) es obligatorio.");
        if (requireAsterisk)
        {
            if (!IsHost(AsteriskHost)) errors.Add($"{name}: asteriskNodeIP debe ser una IP o nombre de servidor valido.");
            if (AsteriskEventsPort is < 1 or > 65535) errors.Add($"{name}: puerto de eventos invalido.");
            if (AsteriskCommandsPort is < 1 or > 65535) errors.Add($"{name}: puerto de comandos invalido.");
        }
        if (Carrier1.Suffix.Contains(' ') || Carrier2.Suffix.Contains(' ')) errors.Add($"{name}: las troncales no llevan espacios.");
        if (string.IsNullOrWhiteSpace(Carrier1.Prefix) || string.IsNullOrWhiteSpace(Carrier2.Prefix))
            errors.Add($"{name}: la tecnologia de marcado (ej. SIP/) es obligatoria.");
        if (MaxLines is < 1 or > 2000) errors.Add($"{name}: maximo de lineas debe estar entre 1 y 2000.");
        if (MaxValidation < 0 || MaxValidation >= MaxLines) errors.Add($"{name}: lineas de validacion debe ser menor al maximo de lineas.");
        if (InterDialingDelayMs is < 0 or > 5000) errors.Add($"{name}: retardo entre llamadas debe estar entre 0 y 5000 ms.");
        if (AmdDelayDeliverySeconds is < 0 or > 10) errors.Add($"{name}: retardo de entrega debe estar entre 0 y 10 s.");
        if (MaxRingingSeconds is < 19 or > 32) errors.Add($"{name}: timbrado maximo debe estar entre 19 y 32 segundos.");
        if (UseTomcatPreAvail && !IsHttpUrl(TomcatBaseUrl)) errors.Add($"{name}: falta la URL de Tomcat.");
        return errors;
    }

    private static bool IsSlug(string? s, bool allowUpper = false) =>
        !string.IsNullOrEmpty(s) && s.Length is >= 2 and <= 40 &&
        s.All(c => (c is >= 'a' and <= 'z') || (allowUpper && c is >= 'A' and <= 'Z') || char.IsAsciiDigit(c) || c is '-' or '_');

    private static bool IsHttpUrl(string? s) =>
        Uri.TryCreate(s?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
        && string.IsNullOrEmpty(u.Query);

    private static bool IsHost(string? s) =>
        !string.IsNullOrWhiteSpace(s) && Uri.CheckHostName(s.Trim()) != UriHostNameType.Unknown;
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
