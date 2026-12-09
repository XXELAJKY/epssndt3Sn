using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StudySender.Core.Security;

public sealed record CertInfo(string Subject, string Issuer, string Thumbprint, DateTimeOffset NotBefore, DateTimeOffset NotAfter, string[] DnsNames, bool SelfSigned)
{
    public int DaysLeft => (int)Math.Floor((NotAfter - DateTimeOffset.Now).TotalDays);
}

/// <summary>Práca s SSL certifikátmi servera: načítanie PFX, self-signed, žiadosť o podpis (CSR) a import podpísaného certifikátu.</summary>
public static class CertTools
{
    public static CertInfo Info(X509Certificate2 c)
    {
        var san = c.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        var dns = san?.EnumerateDnsNames().ToArray() ?? [];
        return new CertInfo(c.Subject, c.Issuer, c.Thumbprint, c.NotBefore, c.NotAfter, dns, c.Subject == c.Issuer);
    }

    /// <summary>Načíta PFX a overí, že obsahuje súkromný kľúč a ešte platí.</summary>
    public static (X509Certificate2? Cert, string? Error) LoadPfx(byte[] data, string? password)
    {
        try
        {
            // [ZMENA 0.5.6 TLS] Na Windowse (služba pod SYSTEM) musí byť súkromný kľúč v úložisku počítača; s EphemeralKeySet Schannel pri serverovom certifikáte často zlyhá vo vyjednávaní TLS.
            var c = X509CertificateLoader.LoadPkcs12(data, password, OperatingSystem.IsWindows() ? X509KeyStorageFlags.Exportable | X509KeyStorageFlags.MachineKeySet : X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
            if (!c.HasPrivateKey) return (null, "Súbor neobsahuje súkromný kľúč.");
            if (c.NotAfter < DateTime.Now) return (null, $"Certifikát vypršal {c.NotAfter:d.M.yyyy}.");
            return (c, null);
        }
        catch (CryptographicException) { return (null, "Súbor PFX sa nepodarilo načítať. Skontrolujte heslo a formát."); }
    }

    public static X509Certificate2 CreateSelfSigned(string hostname, int years = 5)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={hostname}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(hostname); san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(years));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx, ""), "", X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }

    /// <summary>Vytvorí kľúč a CSR. Kľúč sa uloží do <paramref name="keyFile"/> (PEM), vráti sa CSR v PEM.</summary>
    public static string CreateCsr(string hostname, IEnumerable<string> dnsNames, string keyFile)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest($"CN={hostname}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in dnsNames.Append(hostname).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase)) san.AddDnsName(n.Trim());
        req.CertificateExtensions.Add(san.Build());
        File.WriteAllText(keyFile, rsa.ExportPkcs8PrivateKeyPem());
        return req.CreateSigningRequestPem();
    }

    /// <summary>Spojí podpísaný certifikát (PEM) s kľúčom z CSR do PFX.</summary>
    public static (X509Certificate2? Cert, string? Error) ImportSigned(string certPem, string keyFile)
    {
        if (!File.Exists(keyFile)) return (null, "Nie je rozpracovaná žiadna žiadosť o certifikát (CSR). Najprv ju vytvorte.");
        try
        {
            var c = X509Certificate2.CreateFromPem(certPem, File.ReadAllText(keyFile));
            return (X509CertificateLoader.LoadPkcs12(c.Export(X509ContentType.Pfx, ""), "", X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet), null);
        }
        catch (CryptographicException) { return (null, "Certifikát nezodpovedá kľúču z žiadosti alebo nie je platný PEM."); }
    }
}

/// <summary>Zdroj dôveryhodných (aj starších interných) certifikačných autorít, nahraných správcom.</summary>
public sealed class TrustStore(string folder)
{
    public IReadOnlyList<CertInfo> List() => Load().Select(CertTools.Info).ToList();

    public (bool Ok, string Message) Add(byte[] data, string fileName)
    {
        try
        {
            X509Certificate2 c = fileName.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
                ? X509Certificate2.CreateFromPem(System.Text.Encoding.ASCII.GetString(data))
                : X509CertificateLoader.LoadCertificate(data);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, c.Thumbprint + ".pem"), c.ExportCertificatePem());
            return (true, $"Certifikačná autorita pridaná: {c.Subject}");
        }
        catch (CryptographicException) { return (false, "Súbor nie je platný certifikát (podporované: .crt, .cer, .pem)."); }
    }

    public bool Remove(string thumbprint)
    {
        var f = Path.Combine(folder, Path.GetFileName(thumbprint) + ".pem");
        if (!File.Exists(f)) return false;
        File.Delete(f); return true;
    }

    private List<X509Certificate2> Load()
    {
        var list = new List<X509Certificate2>();
        if (!Directory.Exists(folder)) return list;
        foreach (var f in Directory.GetFiles(folder, "*.pem"))
            try { list.Add(X509Certificate2.CreateFromPem(File.ReadAllText(f))); } catch { /* poškodený súbor ignorovať */ }
        return list;
    }

    /// <summary>Overenie certifikátu protistrany: systémová dôvera alebo nahrané CA. insecure = neoverovať vôbec.</summary>
    public bool Validate(X509Certificate2? cert, X509Chain? chain, System.Net.Security.SslPolicyErrors errors, bool insecure, bool allowNameMismatch = false)
    {
        if (insecure || errors == System.Net.Security.SslPolicyErrors.None) return true;
        if (cert is null || (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNotAvailable) != 0) return false;
        if (allowNameMismatch && errors == System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) return true;
        var custom = Load();
        if (custom.Count == 0) return false;
        using var c2 = new X509Chain();
        c2.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        c2.ChainPolicy.CustomTrustStore.AddRange(custom.ToArray());
        c2.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null) foreach (var e in chain.ChainElements.Skip(1)) c2.ChainPolicy.ExtraStore.Add(e.Certificate);
        var nameErr = (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) != 0;
        return (!nameErr || allowNameMismatch) && c2.Build(cert);
    }

    public HttpClient CreateHttpClient(bool insecure)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            SslOptions = { RemoteCertificateValidationCallback = (_, c, ch, e) => Validate(c as X509Certificate2, ch, e, insecure) },
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
    }
}
