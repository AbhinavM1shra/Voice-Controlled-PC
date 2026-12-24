using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Assistant.Understand.Files;

namespace Assistant.App.Engine;

/// <summary>
/// The profile in profile.json in the user's folder. The password is never in it, nor anywhere else: only what PBKDF2 makes of it
/// with a salt, in so many rounds that guessing takes long.
/// </summary>
internal sealed class OwnProfile : IProfile
{
    public const string FileName = "profile.json";

    /// <summary>As the OWASP password guide asks for PBKDF2 with SHA-256.</summary>
    public const int Rounds = 600_000;

    public const int LeastPassword = 4, MostLetters = 60;

    private const int Version = 1, SaltBytes = 16, HashBytes = 32;

    /// <param name="Number">A random number for this profile, for the time when it can be on more than one PC.</param>
    /// <param name="IsSignedOut">The user has signed out. That is no word about the starts after the next sign-in.</param>
    /// <param name="Rounds">How the hash was made. A later version of the app can take more.</param>
    private sealed record Saved(int Version, string Name, string Id, Guid Number, string Salt, string Hash, int Rounds, bool StaysSignedIn, bool IsSignedOut = false);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly UserFile? _file;
    private readonly int _rounds;
    private readonly Lock _gate = new();
    private Saved? _now;
    private bool _signedIn;

    /// <param name="folder">Null: only in memory.</param>
    /// <param name="rounds">Tests take fewer, or they would take minutes.</param>
    public OwnProfile(string? folder, int rounds = Rounds)
    {
        _rounds = rounds;
        if (folder is null) return;
        _file = new UserFile(Path.Combine(folder, FileName));
        try
        {
            if (_file.Read() is not { } text) return;
            _now = JsonSerializer.Deserialize<Saved>(text, Json) is { Name: not null, Id: not null, Salt: not null, Hash: not null, Rounds: > 0 } saved && IsWhole(saved) ? saved : throw new JsonException();
            _signedIn = _now is { StaysSignedIn: true, IsSignedOut: false };
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            // Then it is as if there was none. The old file is kept, and nothing the user has taught the app is in it.
            _file.SetAside();
        }
    }

    private static bool IsWhole(Saved saved)
    {
        Span<byte> bytes = stackalloc byte[256];
        return Convert.TryFromBase64String(saved.Salt, bytes, out var salt) && salt >= 8 && Convert.TryFromBase64String(saved.Hash, bytes, out var hash) && hash >= 16;
    }

    public event Action? Changed;

    /// <summary>Done when every change so far is in the file.</summary>
    public Task Written => _file?.Written ?? Task.CompletedTask;

    public bool Exists => Now is not null;

    public string Name => Now?.Name ?? "";

    public string Id => Now?.Id ?? "";

    public bool IsSignedIn
    {
        get
        {
            lock (_gate) return _now is not null && _signedIn;
        }
    }

    public bool StaysSignedIn
    {
        get => Now?.StaysSignedIn ?? true;
        set => Change(p => p with { StaysSignedIn = value });
    }

    private Saved? Now
    {
        get
        {
            lock (_gate) return _now;
        }
    }

    public async Task<string?> CreateAsync(string name, string id, string password, bool stay)
    {
        (name, id) = (name.Trim(), id.Trim());
        if (WhyNot(name, id) is { } why) return why;
        if (WhyNotPassword(password) is { } weak) return weak;
        var (salt, hash) = await HashAsync(password).ConfigureAwait(false);
        lock (_gate)
        {
            if (_now is not null) return "There is a profile on this PC already.";
            (_now, _signedIn) = (new Saved(Version, name, id, Guid.NewGuid(), salt, hash, _rounds, stay), true);
            Save();
        }
        Changed?.Invoke();
        return null;
    }

    public async Task<SignIn> SignInAsync(string id, string password, bool stay)
    {
        if (Now is not { } profile || !string.Equals(profile.Id, id.Trim(), StringComparison.OrdinalIgnoreCase)) return SignIn.NotOnThisPc;
        var salt = Convert.FromBase64String(profile.Salt);
        var known = Convert.FromBase64String(profile.Hash);
        var given = await Task.Run(() => Hash(password, salt, profile.Rounds, known.Length)).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(known, given)) return SignIn.WrongPassword;
        lock (_gate) _signedIn = true;
        Change(p => p with { StaysSignedIn = stay, IsSignedOut = false });
        return SignIn.Done;
    }

    public void SignOut()
    {
        lock (_gate)
        {
            if (!_signedIn) return;
            _signedIn = false;
        }
        // Or the next start would sign in by itself.
        Change(p => p with { IsSignedOut = true });
    }

    public string? Rename(string name, string id)
    {
        (name, id) = (name.Trim(), id.Trim());
        if (WhyNot(name, id) is { } why) return why;
        Change(p => p with { Name = name, Id = id });
        return null;
    }

    public async Task<string?> SetPasswordAsync(string password)
    {
        if (WhyNotPassword(password) is { } weak) return weak;
        var (salt, hash) = await HashAsync(password).ConfigureAwait(false);
        lock (_gate) _signedIn = _now is not null;
        Change(p => p with { Salt = salt, Hash = hash, Rounds = _rounds, IsSignedOut = false });
        return null;
    }

    public void Delete()
    {
        lock (_gate)
        {
            (_now, _signedIn) = (null, false);
            _file?.Write(null);
        }
        Changed?.Invoke();
    }

    private void Change(Func<Saved, Saved> change)
    {
        lock (_gate)
        {
            if (_now is null) return;
            var changed = change(_now);
            if (changed != _now)
            {
                _now = changed;
                Save();
            }
        }
        Changed?.Invoke();
    }

    // Under the lock, so that the changes get to the file in their order.
    private void Save() => _file?.Write(JsonSerializer.Serialize(_now, Json));

    private static string? WhyNot(string name, string id) =>
        name.Length == 0 ? "Type your name."
        : id.Length == 0 ? "Type a profile ID. It can be any word."
        : name.Length > MostLetters || id.Length > MostLetters ? $"A name or an ID can have up to {MostLetters} letters."
        : null;

    private static string? WhyNotPassword(string password) =>
        password.Length < LeastPassword ? $"Choose a password with {LeastPassword} letters or more." : null;

    private Task<(string Salt, string Hash)> HashAsync(string password) => Task.Run(() =>
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(Hash(password, salt, _rounds, HashBytes)));
    });

    private static byte[] Hash(string password, byte[] salt, int rounds, int length)
    {
        // The same letters can be written in two ways: "é", or "e" and an accent.
        var bytes = Encoding.UTF8.GetBytes(password.Normalize());
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, rounds, HashAlgorithmName.SHA256, length);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }
}
