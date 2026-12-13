using System.Security.Cryptography;
using System.Text;

namespace CricZTV.Core.Parsers;

/// <summary>
/// Decodes obfuscated/encrypted JSON responses returned by the CricZ backend (mirroring Android o4.n and yb.a.b).
/// </summary>
public static class CricZPayloadCrypto
{
    private const string CipherAlphabet = "fFgGjJkKaApPbBmMoOzZeEnNcCdDrRqQtTvVuUxXhHiIwWyYlLsS";
    private const string PlainAlphabet = "aAbBcCdDeEfFgGhHiIjJkKlLmMnNoOpPqQrRsStTuUvVwWxXyYzZ";

    // AES-128-CBC parameters extracted from APK classes3.dex (com.google.android.gms.internal.measurement.o4)
    private static readonly byte[] AesKey = "M8mkKlNL75K4nl15"u8.ToArray();
    private static readonly byte[] AesIv = "kN7m5Kl1pN5nk4xK"u8.ToArray();

    private static readonly Dictionary<char, char> DecodeCharMap = BuildMap(CipherAlphabet, PlainAlphabet);
    private static readonly Dictionary<char, char> EncodeCharMap = BuildMap(PlainAlphabet, CipherAlphabet);

    private static Dictionary<char, char> BuildMap(string from, string to)
    {
        var map = new Dictionary<char, char>(from.Length);
        for (var i = 0; i < from.Length && i < to.Length; i++)
        {
            map[from[i]] = to[i];
        }
        return map;
    }

    public static bool TryDecryptEnvelope(string? rawBody, out string decrypted)
    {
        decrypted = string.Empty;
        if (string.IsNullOrWhiteSpace(rawBody)) return false;

        var trimmed = rawBody.Trim();
        // Skip plaintext JSON, M3U, XML, or HTML responses
        if (trimmed.StartsWith('{') || trimmed.StartsWith('[') || trimmed.StartsWith('#') || trimmed.StartsWith('<'))
        {
            return false;
        }

        try
        {
            var sb = new StringBuilder(trimmed.Length);
            foreach (var ch in trimmed)
            {
                if (char.IsWhiteSpace(ch)) continue;
                sb.Append(DecodeCharMap.TryGetValue(ch, out var mapped) ? mapped : ch);
            }

            var cipherBytes = Convert.FromBase64String(sb.ToString());
            using var aes = Aes.Create();
            aes.Key = AesKey;
            aes.IV = AesIv;
            aes.Mode = CipherMode.CBC;
            aes.Padding = PaddingMode.PKCS7;

            using var decryptor = aes.CreateDecryptor();
            var plainBytes = decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);
            var text = Encoding.UTF8.GetString(plainBytes).Trim();
            if (string.IsNullOrEmpty(text)) return false;

            decrypted = text;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string EncryptEnvelope(string plainJson)
    {
        var plainBytes = Encoding.UTF8.GetBytes(plainJson);
        using var aes = Aes.Create();
        aes.Key = AesKey;
        aes.IV = AesIv;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var encryptor = aes.CreateEncryptor();
        var cipherBytes = encryptor.TransformFinalBlock(plainBytes, 0, plainBytes.Length);
        var b64 = Convert.ToBase64String(cipherBytes);

        var sb = new StringBuilder(b64.Length);
        foreach (var ch in b64)
        {
            sb.Append(EncodeCharMap.TryGetValue(ch, out var mapped) ? mapped : ch);
        }
        return sb.ToString();
    }
}
