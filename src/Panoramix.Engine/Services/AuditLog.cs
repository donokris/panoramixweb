using System.Text.Json;

namespace Panoramix.Engine.Services;

public sealed record AuditEntry(DateTime Utc, string User, string Action, string Target, string Detail);

/// <summary>
/// Bitacora de cambios: quien inicio, detuvo o ajusto que campania y cuando. Un renglon JSON por cambio.
/// Antes no habia registro de quien movia el overdial o el crucero.
/// </summary>
public sealed class AuditLog
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly LinkedList<AuditEntry> _recent = new();
    private const int Keep = 500;

    public AuditLog(string path)
    {
        _path = path;
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        if (File.Exists(path))
        {
            foreach (var line in File.ReadLines(path).TakeLast(Keep))
            {
                try { if (JsonSerializer.Deserialize<AuditEntry>(line) is { } e) _recent.AddLast(e); }
                catch (JsonException) { }
            }
        }
    }

    public void Write(string user, string action, string target, string detail = "")
    {
        var entry = new AuditEntry(DateTime.UtcNow, user, action, target, detail);
        lock (_gate)
        {
            File.AppendAllText(_path, JsonSerializer.Serialize(entry) + "\n");
            _recent.AddLast(entry);
            while (_recent.Count > Keep) _recent.RemoveFirst();
        }
    }

    public IReadOnlyList<AuditEntry> Recent(int take, string? target = null)
    {
        lock (_gate)
        {
            return _recent.Reverse()
                .Where(e => target is null || e.Target.Equals(target, StringComparison.OrdinalIgnoreCase))
                .Take(take).ToList();
        }
    }
}
