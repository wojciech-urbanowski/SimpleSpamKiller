using System.Security.Cryptography;
using System.Text;

namespace SimpleSpamKiller.Core.Cloud;

/// <summary>
/// Para kluczy agenta (RSA-3072). Klucz publiczny (SPKI, base64) trafia do chmury; strona i import szyfrują nim hasła
/// (RSA-OAEP z SHA-256 – to samo co WebCrypto „RSA-OAEP” z hash „SHA-256”), a odszyfrować je może tylko agent z kluczem
/// prywatnym (plik PEM na Raspberry Pi). ARCHITEKTURA.md, „Hasła”.
/// </summary>
public sealed class AgentKeyPair : IDisposable
{
    public const int KeySize = 3072;

    private readonly RSA _rsa;

    private AgentKeyPair(RSA rsa)
    {
        _rsa = rsa;
        PublicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        Fingerprint = AgentKeys.Fingerprint(PublicKey);
    }

    /// <summary>Klucz publiczny – SPKI (DER) w base64.</summary>
    public string PublicKey { get; }

    /// <summary>Pierwsze 16 znaków szesnastkowych SHA-256 z SPKI – ten sam liczy baza (<c>spamkiller.key_fingerprint</c>).</summary>
    public string Fingerprint { get; }

    public static AgentKeyPair Generate() => new(RSA.Create(KeySize));

    /// <summary>Klucz prywatny z PEM (PKCS#8).</summary>
    public static AgentKeyPair FromPem(string pem)
    {
        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
            return new AgentKeyPair(rsa);
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
    }

    /// <summary>Klucz prywatny w PEM (PKCS#8, bez hasła – plik chroniony prawami dostępu).</summary>
    public string ExportPrivateKeyPem() => _rsa.ExportPkcs8PrivateKeyPem();

    /// <summary>Odszyfrowuje tekst zaszyfrowany kluczem publicznym tej pary; null, gdy się nie da (inny klucz, uszkodzony).</summary>
    public string? TryDecrypt(string ciphertextBase64)
    {
        try
        {
            var plain = _rsa.Decrypt(Convert.FromBase64String(ciphertextBase64), RSAEncryptionPadding.OaepSHA256);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return null;
        }
    }

    public void Dispose() => _rsa.Dispose();
}

public static class AgentKeys
{
    /// <summary>Najdłuższy tekst do zaszyfrowania (RSA-3072 z OAEP SHA-256: 384 − 2·32 − 2 = 318 bajtów UTF-8).</summary>
    public const int MaxPlaintextBytes = (AgentKeyPair.KeySize / 8) - (2 * 32) - 2;

    public static string Fingerprint(string publicKeyBase64) =>
        Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(publicKeyBase64)))[..16];

    /// <summary>Szyfruje tekst kluczem publicznym agenta (import konfiguracji; strona robi to samo w przeglądarce).</summary>
    public static string Encrypt(string publicKeyBase64, string plaintext)
    {
        var bytes = Encoding.UTF8.GetBytes(plaintext);
        if (bytes.Length > MaxPlaintextBytes)
            throw new ArgumentException($"Tekst do zaszyfrowania ma więcej niż {MaxPlaintextBytes} bajtów.", nameof(plaintext));
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
        return Convert.ToBase64String(rsa.Encrypt(bytes, RSAEncryptionPadding.OaepSHA256));
    }
}
