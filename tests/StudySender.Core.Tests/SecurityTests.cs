using StudySender.Core.Security;

namespace StudySender.Core.Tests;

public class SecurityTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss-sec-" + Guid.NewGuid().ToString("N"));
    public SecurityTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void SelfSigned_RoundtripsThroughPfx()
    {
        var c = CertTools.CreateSelfSigned("server.test.example");
        var pfx = c.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, "pw");
        var (loaded, err) = CertTools.LoadPfx(pfx, "pw");
        Assert.NotNull(loaded); Assert.Null(err);
        var info = CertTools.Info(loaded!);
        Assert.Contains("server.test.example", info.DnsNames);
        Assert.True(info.DaysLeft > 1700);
        Assert.NotNull(CertTools.LoadPfx(pfx, "zle").Error);
    }

    [Fact]
    public void Csr_ThenImportSignedCertificate_Works()
    {
        var keyFile = Path.Combine(_tmp, "k.pem");
        var csr = CertTools.CreateCsr("web.test.example", ["alias.test.example"], keyFile);
        Assert.Contains("BEGIN CERTIFICATE REQUEST", csr);
        // „podpíšeme“ vlastným kľúčom z CSR (simulácia CA): vytvoríme self-signed s rovnakým kľúčom
        using var rsa = System.Security.Cryptography.RSA.Create(); rsa.ImportFromPem(File.ReadAllText(keyFile));
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=web.test.example", rsa, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var pem = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddYears(1)).ExportCertificatePem();
        var (cert, error) = CertTools.ImportSigned(pem, keyFile);
        Assert.NotNull(cert); Assert.Null(error);
        Assert.True(cert!.HasPrivateKey);
        Assert.NotNull(CertTools.ImportSigned(pem, Path.Combine(_tmp, "none.pem")).Error);
    }

    [Fact]
    public void TrustStore_AcceptsUploadedInternalCa_AndRejectsUnknown()
    {
        var ca = CertTools.CreateSelfSigned("interna-ca.test.example");
        var store = new TrustStore(Path.Combine(_tmp, "trusted"));
        Assert.False(store.Validate(ca, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, false));
        Assert.True(store.Add(ca.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Cert), "ca.crt").Ok);
        Assert.Single(store.List());
        Assert.True(store.Validate(ca, null, System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(ca.ExportCertificatePem()) is not null ? System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors : 0, false));
        Assert.True(store.Validate(null, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, true));   // overovanie vypnuté
        Assert.False(store.Add([1, 2, 3], "zle.crt").Ok);
        Assert.True(store.Remove(store.List()[0].Thumbprint));
    }

    [Fact]
    public void Ldap_FilterEscaping_BlocksInjection() =>
        Assert.Equal("a\\2ab\\28c\\29\\5cd", LdapAuth.Escape("a*b(c)\\d"));
}
