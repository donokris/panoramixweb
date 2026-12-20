using System.Security.Cryptography;
using System.Text.Json;

namespace Panoramix.Engine.Security;

/// <summary>Roles de la web.</summary>
public static class Roles
{
    /// <summary>Todo, incluida la administracion de usuarios.</summary>
    public const string Admin = "Admin";
    /// <summary>Inicia, detiene y ajusta campanias.</summary>
    public const string Supervisor = "Supervisor";
    /// <summary>Solo ve.</summary>
    public const string Monitor = "Monitor";

    public static readonly string[] All = [Admin, Supervisor, Monitor];
    public static bool IsValid(string role) => All.Contains(role);
}

public static class Policies
{
    public const string CanControl = "CanControl";
    public const string CanAdmin = "CanAdmin";
}

public sealed class UserRecord
{
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Role { get; set; } = Roles.Monitor;
    public string PasswordHash { get; set; } = "";
    public bool Active { get; set; } = true;
    /// <summary>Campanias que puede ver/controlar. Vacio = todas.</summary>
    public List<string> Campaigns { get; set; } = [];
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastLoginUtc { get; set; }

    public bool CanSee(string campaignId) =>
        Role == Roles.Admin || Campaigns.Count == 0 || Campaigns.Contains(campaignId, StringComparer.OrdinalIgnoreCase);
}

public sealed record UserView(string UserName, string DisplayName, string Role, bool Active, IReadOnlyList<string> Campaigns,
    DateTime CreatedUtc, DateTime? LastLoginUtc)
{
    public static UserView From(UserRecord u) =>
        new(u.UserName, u.DisplayName, u.Role, u.Active, u.Campaigns, u.CreatedUtc, u.LastLoginUtc);
}

/// <summary>Contrasenas con PBKDF2-SHA256 (100,000 iteraciones, sal aleatoria de 16 bytes).</summary>
public static class PasswordHasher
{
    private const int Iterations = 100_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" || !int.TryParse(parts[1], out var iterations)) return false;
        var salt = Convert.FromBase64String(parts[2]);
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Regla minima: 10 caracteres, con letra y numero.</summary>
    public static string? Weakness(string password) =>
        password.Length < 10 ? "La contrasena debe tener al menos 10 caracteres."
        : !password.Any(char.IsLetter) || !password.Any(char.IsDigit) ? "La contrasena debe tener letras y numeros."
        : null;
}

/// <summary>
/// Usuarios guardados en un archivo JSON (por defecto /var/lib/panoramix/users.json).
/// Se eligio archivo en lugar de base de datos para no agregar dependencias en esta fase;
/// la interfaz permite cambiarlo a PostgreSQL despues sin tocar la web.
/// </summary>
public sealed class UserStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path;
    private readonly object _gate = new();
    private List<UserRecord> _users;

    public UserStore(string path)
    {
        _path = path;
        _users = File.Exists(path)
            ? JsonSerializer.Deserialize<List<UserRecord>>(File.ReadAllText(path)) ?? []
            : [];
    }

    public bool IsEmpty { get { lock (_gate) return _users.Count == 0; } }

    public IReadOnlyList<UserRecord> All() { lock (_gate) return _users.ToList(); }

    public UserRecord? Find(string userName)
    {
        lock (_gate) return _users.FirstOrDefault(u => u.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
    }

    public UserRecord? Authenticate(string userName, string password)
    {
        var user = Find(userName);
        // Se verifica aunque no exista el usuario para no revelar por tiempo de respuesta si existe.
        var ok = PasswordHasher.Verify(password, user?.PasswordHash ?? PasswordHasher.Hash("x"));
        if (user is null || !user.Active || !ok) return null;
        Update(user.UserName, u => u.LastLoginUtc = DateTime.UtcNow);
        return user;
    }

    public string? Create(string userName, string displayName, string role, string password, IEnumerable<string>? campaigns = null)
    {
        userName = userName.Trim();
        if (userName.Length is < 3 or > 40 || !userName.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-'))
            return "El usuario debe tener de 3 a 40 letras, numeros, punto, guion o guion bajo.";
        if (!Roles.IsValid(role)) return "Rol invalido.";
        if (PasswordHasher.Weakness(password) is { } weak) return weak;
        lock (_gate)
        {
            if (_users.Any(u => u.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase))) return "El usuario ya existe.";
            _users.Add(new UserRecord
            {
                UserName = userName,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? userName : displayName.Trim(),
                Role = role,
                PasswordHash = PasswordHasher.Hash(password),
                Campaigns = campaigns?.ToList() ?? [],
            });
            Save();
        }
        return null;
    }

    public bool Update(string userName, Action<UserRecord> change)
    {
        lock (_gate)
        {
            var u = _users.FirstOrDefault(x => x.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase));
            if (u is null) return false;
            change(u);
            Save();
            return true;
        }
    }

    public bool Delete(string userName)
    {
        lock (_gate)
        {
            var removed = _users.RemoveAll(u => u.UserName.Equals(userName, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) Save();
            return removed;
        }
    }

    public int ActiveAdmins() { lock (_gate) return _users.Count(u => u.Active && u.Role == Roles.Admin); }

    private void Save()
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_users, Json));
        File.Move(tmp, _path, overwrite: true);
    }
}
