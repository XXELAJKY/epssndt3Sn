using System.Security.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using StudySender.Core.Config;
using StudySender.Core.Notify;
using StudySender.Core.Security;
using StudySender.Host;

namespace StudySender.Core.Tests;

public class HardeningTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss-hard-" + Guid.NewGuid().ToString("N"));
    public HardeningTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    [Fact]
    public void Smtp_DefaultsToModernTlsOnly()
    {
        var p = Notifier.Protocols(new SmtpSettings());
#pragma warning disable SYSLIB0039
        Assert.True(p.HasFlag(SslProtocols.Tls12)); Assert.True(p.HasFlag(SslProtocols.Tls13));
        Assert.False(p.HasFlag(SslProtocols.Tls)); Assert.False(p.HasFlag(SslProtocols.Tls11));
        var legacy = Notifier.Protocols(new SmtpSettings { LegacyTls = true });
        Assert.True(legacy.HasFlag(SslProtocols.Tls)); Assert.True(legacy.HasFlag(SslProtocols.Tls11));
#pragma warning restore SYSLIB0039
    }

    [Fact]
    public void Trust_NameMismatchOnlyAcceptedWhenAllowed()
    {
        var trust = new TrustStore(Path.Combine(_tmp, "trusted"));
        var cert = CertTools.CreateSelfSigned("server.test.example");
        var e = System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch;
        Assert.False(trust.Validate(cert, null, e, false));
        Assert.True(trust.Validate(cert, null, e, false, allowNameMismatch: true));
        Assert.False(trust.Validate(cert, null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, false, allowNameMismatch: true));
    }

    [Fact]
    public void SetupGate_RequiresCode_AndRemovesFileAfterAdminCreated()
    {
        var paths = new AppPaths(_tmp);
        var cfg = new ConfigStore(new Db(Path.Combine(_tmp, "t.db")));
        var gate = new SetupGate(paths, cfg, NullLogger.Instance);
        gate.Prepare();
        Assert.True(File.Exists(gate.CodeFile));
        var txt = File.ReadAllText(gate.CodeFile);
        var code = System.Text.RegularExpressions.Regex.Match(txt, @"[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}").Value;
        Assert.NotEmpty(code);
        Assert.False(gate.Verify(""));
        Assert.False(gate.Verify("AAAA-AAAA-AAAA"));
        Assert.False(gate.Verify(code[..8]));
        Assert.True(gate.Verify(code.ToLowerInvariant()));
        gate.Done();
        Assert.False(File.Exists(gate.CodeFile));
        Assert.False(gate.Verify(code));
    }

    [Fact]
    public void SetupGate_CreatesAdminFromBootstrapFile_AndDeletesIt()
    {
        var paths = new AppPaths(_tmp);
        var cfg = new ConfigStore(new Db(Path.Combine(_tmp, "b.db")));
        var gate = new SetupGate(paths, cfg, NullLogger.Instance);
        File.WriteAllText(gate.BootstrapFile, "AdminUser=sprava\r\nAdminPassword=Dlhe-Heslo-123\r\n");
        gate.Prepare();
        Assert.True(cfg.AnyAdmin());
        Assert.False(File.Exists(gate.BootstrapFile));
        Assert.False(File.Exists(gate.CodeFile));
        Assert.NotNull(cfg.VerifyLocal("sprava", "Dlhe-Heslo-123"));
    }

    [Fact]
    public void FileLogger_WritesRotatesAndTails()
    {
        var p = new FileLoggerProvider(Path.Combine(_tmp, "logs"), maxBytes: 300, keep: 2);
        var log = p.CreateLogger("Test.Kategoria");
        for (var i = 0; i < 20; i++) log.LogInformation("záznam číslo {N}", i);
        Assert.True(File.Exists(p.File_));
        Assert.True(File.Exists(p.File_ + ".1"));
        Assert.False(File.Exists(p.File_ + ".3"));
        Assert.Contains("záznam číslo 19", p.Tail(5));
    }
}
