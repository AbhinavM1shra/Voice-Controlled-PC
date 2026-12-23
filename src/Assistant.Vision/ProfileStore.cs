using System.Security.Cryptography;
using System.Text.Json;

namespace Assistant.Vision;

/// <summary>
/// The calibration profile on disk (Step 4): head ranges and gesture ranges, numbers only, encrypted with DPAPI for
/// this Windows user (the folder itself is not encrypted), in %LOCALAPPDATA%\VoiceAccess\vision-profile.dat next to
/// the personal phrases. A file that does not decrypt or parse is ignored (calibrate again).
/// </summary>
public sealed class ProfileStore(string? path = null)
{
    private static readonly byte[] Entropy = "VoicePc vision profile v1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public const string FileName = "vision-profile.dat";

    public string Path { get; } = path ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceAccess", FileName);

    public HeadProfile? Load()
    {
        try
        {
            if (!File.Exists(Path)) return null;
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(Path), Entropy, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<HeadProfile>(clear, Json);
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(HeadProfile profile)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var secret = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(profile, Json), Entropy, DataProtectionScope.CurrentUser);
        var temp = Path + ".tmp";
        File.WriteAllBytes(temp, secret);
        File.Move(temp, Path, overwrite: true);
    }
}
