using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using StudySender.Core.Config;
using StudySender.Core.Security;

namespace StudySender.Core.Notify;

public enum SmtpSecurity { None = 0, StartTls = 1, SslTls = 2 }

public sealed class SmtpSettings
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.StartTls;
    /// <summary>Neoverovať certifikát SMTP servera (nezabezpečené). Inak sa použije systémová dôvera a nahrané CA.</summary>
    public bool SkipCertificateCheck { get; set; }
    /// <summary>[ZMENA 0.4.0 STARŠIE SMTP] Povoliť staré protokoly TLS 1.0 a 1.1 (staršie servery). Operačný systém ich musí tiež dovoliť.</summary>
    public bool LegacyTls { get; set; }
    /// <summary>Prijať certifikát, ktorý nemá názov servera (staré interné certifikáty bez SAN), ak ho podpísala dôveryhodná CA.</summary>
    public bool AllowNameMismatch { get; set; }
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";       // v databáze uložené šifrovane (pozri SecretBox v hostiteľovi)
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "Via.Imagia Teleradiology Gateway";
    public List<string> Recipients { get; set; } = [];
    public bool OnTransferError { get; set; } = true;
    public bool OnSyncFailure { get; set; } = true;
    public bool OnCertExpiring { get; set; } = true;
    public bool OnTransferOk { get; set; }
}

/// <summary>Posielanie e-mailových notifikácií. Texty neobsahujú údaje o pacientoch.</summary>
public sealed class Notifier(ConfigStore config, TrustStore trust, Func<string, string>? unprotect = null)
{
    public async Task<OpResult> SendAsync(string subject, string body, IEnumerable<string>? to = null, SmtpSettings? settings = null, CancellationToken ct = default)
    {
        var s = settings ?? config.GetSetting<SmtpSettings>("smtp");
        if (!s.Enabled && settings is null) return OpResult.Fail("Notifikácie sú vypnuté.");
        var rcpt = (to ?? s.Recipients).Where(r => !string.IsNullOrWhiteSpace(r)).ToList();
        if (string.IsNullOrWhiteSpace(s.Host)) return OpResult.Fail("SMTP server nie je nastavený.");
        if (rcpt.Count == 0) return OpResult.Fail("Nie je zadaný žiadny príjemca notifikácií.");
        if (!MailboxAddress.TryParse(s.FromAddress, out var from)) return OpResult.Fail("Adresa odosielateľa nie je platná.");
        try
        {
            var msg = new MimeMessage();
            msg.From.Add(new MailboxAddress(s.FromName, from.Address));
            foreach (var r in rcpt) msg.To.Add(MailboxAddress.Parse(r.Trim()));
            msg.Subject = subject;
            msg.Body = new TextPart("plain") { Text = body };

            using var client = new SmtpClient();
            client.Timeout = 20000;
            client.ServerCertificateValidationCallback = (_, c, ch, e) => trust.Validate(c as System.Security.Cryptography.X509Certificates.X509Certificate2, ch, e, s.SkipCertificateCheck, s.AllowNameMismatch);
            client.SslProtocols = Protocols(s);
            client.CheckCertificateRevocation = false;
            var opt = s.Security switch { SmtpSecurity.SslTls => SecureSocketOptions.SslOnConnect, SmtpSecurity.StartTls => SecureSocketOptions.StartTls, _ => SecureSocketOptions.None };
            await client.ConnectAsync(s.Host, s.Port, opt, ct);
            if (!string.IsNullOrEmpty(s.Username))
                await client.AuthenticateAsync(s.Username, unprotect is null ? s.Password : unprotect(s.Password), ct);
            await client.SendAsync(msg, ct);
            await client.DisconnectAsync(true, ct);
            return OpResult.Success("E-mail bol odoslaný.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return OpResult.Fail("Odoslanie e-mailu zlyhalo: " + Describe(ex)); }
    }

    public static System.Security.Authentication.SslProtocols Protocols(SmtpSettings s)
    {
#pragma warning disable SYSLIB0039 // TLS 1.0/1.1 sú zámerne povolené len v režime pre staršie servery
        var p = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
        if (s.LegacyTls) p |= System.Security.Authentication.SslProtocols.Tls | System.Security.Authentication.SslProtocols.Tls11;
#pragma warning restore SYSLIB0039
        return p;
    }

    private static string Describe(Exception ex) => ex switch
    {
        AuthenticationException => "prihlásenie k SMTP serveru bolo odmietnuté.",
        SslHandshakeException => "zabezpečené spojenie sa nepodarilo nadviazať. Nahrajte certifikačnú autoritu servera (Server a SSL) alebo zapnite režim pre staršie servery (TLS 1.0/1.1, certifikát bez názvu).",
        System.Net.Sockets.SocketException s => "spojenie zlyhalo (" + s.Message + ").",
        SmtpCommandException c => "server odmietol správu (" + c.StatusCode + ").",
        _ => ex.Message,
    };
}
