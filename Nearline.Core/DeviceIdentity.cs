using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Nearline.Core;

public static class DeviceIdentity
{
    public static X509Certificate2 LoadOrCreate(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "transport-identity.dat");
        if (File.Exists(path))
        {
            var clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            try { return Load(clear); }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }

        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Nearline", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        var pkcs12 = certificate.Export(X509ContentType.Pkcs12);
        try
        {
            var temporary = path + ".new";
            File.WriteAllBytes(temporary, ProtectedData.Protect(pkcs12, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, path, overwrite: true);
            return Load(pkcs12);
        }
        finally { CryptographicOperations.ZeroMemory(pkcs12); }
    }

    private static X509Certificate2 Load(byte[] pkcs12) =>
        X509CertificateLoader.LoadPkcs12(pkcs12, null, X509KeyStorageFlags.UserKeySet);

    public static string Fingerprint(X509Certificate certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);
}
