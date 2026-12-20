using System.Text;

namespace Panoramix.Core.Ami;

/// <summary>
/// Un evento o respuesta de Asterisk Manager Interface: lineas "Clave: valor" terminadas por una linea vacia.
/// Port de la clase AsteriskEvent.
/// CORRECCION: el original partia por ':' y se quedaba solo con el segundo pedazo, asi que un valor
/// con ':' (ej. "Channel: SIP/1.2.3.4:5060-0001") se cortaba. Aqui se parte solo en el primer ':'.
/// </summary>
public sealed class AmiMessage
{
    private readonly Dictionary<string, string> _fields = new(StringComparer.OrdinalIgnoreCase);

    public string this[string key] => _fields.TryGetValue(key, out var v) ? v : "";

    public string Event => this["Event"];

    public bool Has(string key) => _fields.ContainsKey(key);

    public IReadOnlyDictionary<string, string> Fields => _fields;

    /// <summary>Agrega una linea. Devuelve false si la linea esta vacia (fin del mensaje).</summary>
    public bool AddLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        var idx = line.IndexOf(':');
        string key, value;
        if (idx < 0)
        {
            key = line.Trim();
            value = "";
        }
        else
        {
            key = line[..idx].Trim();
            value = line[(idx + 1)..].Trim();
        }

        // Compatibilidad con Asterisk 1.4 (igual que el original).
        if (key.Equals("Event", StringComparison.OrdinalIgnoreCase) && value == "Newcallerid") value = "NewCallerid";
        if (key == "State") key = "ChannelStateDesc";

        // Solo se conserva el primer valor de cada clave (igual que el original).
        _fields.TryAdd(key, value);
        return true;
    }

    public static AmiMessage Parse(string block)
    {
        var msg = new AmiMessage();
        foreach (var line in block.Replace("\r\n", "\n").Split('\n'))
            msg.AddLine(line);
        return msg;
    }

    /// <summary>Numero de causa de colgado. CORRECCION: el original comparaba texto ("4" &gt;= "31" era verdadero).</summary>
    public int? CauseCode => int.TryParse(this["Cause"], out var c) ? c : null;
}

/// <summary>Construye acciones AMI. Centraliza el texto que el original concatenaba en varios lugares.</summary>
public static class AmiCommands
{
    public static string Action(string action, params (string Key, string Value)[] fields)
    {
        var sb = new StringBuilder();
        sb.Append("Action: ").Append(action).Append("\r\n");
        foreach (var (k, v) in fields)
            sb.Append(k).Append(": ").Append(Sanitize(v)).Append("\r\n");
        sb.Append("\r\n");
        return sb.ToString();
    }

    /// <summary>Evita que un valor con salto de linea inyecte otra accion AMI.</summary>
    private static string Sanitize(string value) => value.Replace("\r", "").Replace("\n", "");

    public static string Login(string user, string secret, bool events) =>
        Action("Login", ("Username", user), ("Secret", secret), ("Events", events ? "on" : "off"));

    public static string Logoff() => Action("Logoff");

    public static string Hangup(string channel) => Action("Hangup", ("Channel", channel));

    public static string Command(string cliCommand) => Action("Command", ("Command", cliCommand));

    public static string MeetmeKick(string meetme, int user) => Command($"meetme kick {meetme} {user}");

    public static string MeetmeUnmute(string meetme, int user) => Command($"meetme unmute {meetme} {user}");

    public static string MeetmeMuteAll(string meetme) => Command($"meetme mute {meetme} all");

    public static string Redirect(string channel, string exten, string context, string callerId) =>
        Action("Redirect",
            ("Channel", channel),
            ("Exten", exten),
            ("Context", context),
            ("Variable", $"reCallerID={callerId}"),
            ("Priority", "1"));

    /// <summary>Sonido de "colgado" para el agente (contexto playclose).</summary>
    public static string PlayClose(string meetme) =>
        Action("Originate",
            ("Channel", $"Local/{meetme}@meetme"),
            ("WaitTime", "20"),
            ("Async", "true"),
            ("Exten", "0"),
            ("Context", "playclose"),
            ("Priority", "1"));
}
