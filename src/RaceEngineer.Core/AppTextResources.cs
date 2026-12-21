using System.Security.Cryptography;
using System.Text;

namespace RaceEngineer.Core;

/// <summary>Packaging-time resource protection, not a secret vault or DRM.</summary>
public static class AppTextResources
{
    // Replaced with a fresh random key in a staging assembly by Protect-App.ps1.
    // The key necessarily ships with the client; determined reverse engineering can recover it.
    private static string BuildKey() => "RACE_ENGINEER_PACKAGING_KEY_PLACEHOLDER";

    public static Stream Open(string name)
    {
        using var source = typeof(AppTextResources).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("Application text resource missing.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        var bytes = buffer.ToArray();
        var buildKey = BuildKey();
        if (!bytes.AsSpan().StartsWith("RETXT001"u8))
        {
            if (buildKey != "RACE_ENGINEER_PACKAGING_KEY_PLACEHOLDER")
                throw new InvalidDataException("Protected text resource header invalid.");
            return new MemoryStream(bytes, writable: false);
        }
        if (bytes.Length < 36) throw new InvalidDataException("Protected text resource truncated.");
        var key = Convert.FromBase64String(buildKey);
        var plain = new byte[bytes.Length - 36];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(bytes.AsSpan(8, 12), bytes.AsSpan(36), bytes.AsSpan(20, 16), plain,
                Encoding.UTF8.GetBytes(name));
            return new MemoryStream(plain, writable: false);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
