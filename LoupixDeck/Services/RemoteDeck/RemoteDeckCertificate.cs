using System.Buffers.Text;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace LoupixDeck.Services.RemoteDeck;

/// <summary>
/// The self-signed certificate of the remote deck server. Paired devices remember its public key, so
/// it is created once and kept.
/// </summary>
public static class RemoteDeckCertificate
{
    /// <summary>Loads the certificate, or creates it when there is none. A damaged file is kept as
    /// <c>.bad</c>. Any other read error is thrown: replacing a file that is only locked would cut off
    /// every paired device.</summary>
    public static X509Certificate2 LoadOrCreate(string path)
    {
        if (File.Exists(path))
        {
            byte[] stored = File.ReadAllBytes(path);
            try
            {
                return Load(stored);
            }
            // The Windows key store reports its own errors with the same exception.
            catch (CryptographicException ex) when (IsDamaged(stored))
            {
                Console.WriteLine($"[RemoteDeck] The certificate is damaged and is replaced: {ex.Message}");
                File.Move(path, path + ".bad", true);
            }
        }

        byte[] created = Create();
        PrivateFile.Write(path, created);
        return Load(created);
    }

    /// <summary>SHA-256 over the SubjectPublicKeyInfo, base64url without padding.</summary>
    public static string Fingerprint(X509Certificate2 certificate) =>
        Base64Url.EncodeToString(SHA256.HashData(certificate.PublicKey.ExportSubjectPublicKeyInfo()));

    // Default flags on purpose: Windows cannot use an ephemeral key for a TLS server.
    private static X509Certificate2 Load(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null);

    /// <summary>Whether the file itself is unreadable, checked without the key store.</summary>
    private static bool IsDamaged(byte[] pfx)
    {
        try
        {
            using X509Certificate2 certificate =
                X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.EphemeralKeySet);
            return false;
        }
        catch (CryptographicException)
        {
            return true;
        }
    }

    private static byte[] Create()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        CertificateRequest request = new("CN=LoupixDeck", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 certificate = request.CreateSelfSigned(now.AddDays(-1), now.AddYears(20));
        return certificate.Export(X509ContentType.Pfx);
    }
}
