using System.DirectoryServices.Protocols;
using System.Net;
using StudySender.Core.Config;

namespace StudySender.Core.Security;

public enum LdapSecurity { Ldaps = 0, StartTls = 1, None = 2 }

public sealed class GroupRole
{
    public string Group { get; set; } = "";      // CN skupiny alebo plné DN
    public string Role { get; set; } = Roles.Reception;
}

public sealed class LdapSettings
{
    public bool Enabled { get; set; }
    public string Server { get; set; } = "";
    public int Port { get; set; } = 636;
    public LdapSecurity Security { get; set; } = LdapSecurity.Ldaps;
    public bool SkipCertificateCheck { get; set; }
    public string BaseDn { get; set; } = "";
    public string BindDn { get; set; } = "";         // účet na vyhľadanie používateľa (voliteľný, inak anonymne)
    public string BindPassword { get; set; } = "";   // uložené šifrovane
    public string UserAttribute { get; set; } = "sAMAccountName";
    public List<GroupRole> Groups { get; set; } = [];
}

public sealed record LdapUser(string Username, string Display, string Role);

/// <summary>Prihlásenie voči AD/LDAP: vyhľadanie používateľa, bind jeho heslom, rola podľa členstva v skupine.</summary>
public static class LdapAuth
{
    public static (LdapUser? User, string? Error) Authenticate(LdapSettings s, string username, string password, TrustStore trust, Func<string, string>? unprotect = null)
    {
        if (!s.Enabled) return (null, "Prihlásenie cez AD/LDAP je vypnuté.");
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return (null, "Zadajte meno aj heslo.");
        try
        {
            string userDn; string display; List<string> memberOf;
            using (var svc = Connect(s, trust))
            {
                if (!string.IsNullOrWhiteSpace(s.BindDn))
                    svc.Bind(new NetworkCredential(s.BindDn, unprotect is null ? s.BindPassword : unprotect(s.BindPassword)));
                else svc.Bind();
                var filter = $"(&(objectClass=user)({s.UserAttribute}={Escape(username)}))";
                var resp = (SearchResponse)svc.SendRequest(new SearchRequest(s.BaseDn, filter, SearchScope.Subtree, "distinguishedName", "displayName", "memberOf", "cn"));
                if (resp.Entries.Count != 1) return (null, null);          // neznámy používateľ – rovnaká odpoveď ako pri zlom hesle
                var e = resp.Entries[0];
                userDn = e.DistinguishedName;
                display = Attr(e, "displayName") ?? Attr(e, "cn") ?? username;
                memberOf = Enumerable.Range(0, e.Attributes["memberOf"]?.Count ?? 0).Select(i => (string)e.Attributes["memberOf"][i]).ToList();
            }
            using (var user = Connect(s, trust)) user.Bind(new NetworkCredential(userDn, password));   // overenie hesla

            var role = s.Groups.Select(g => (g, hit: memberOf.Any(m => Matches(m, g.Group)))).Where(x => x.hit)
                .Select(x => x.g.Role).OrderBy(r => Array.IndexOf(Roles.All, r) is var i && i < 0 ? 99 : -i).FirstOrDefault();
            if (role is null) return (null, "Používateľ nie je členom žiadnej povolenej skupiny.");
            return (new LdapUser(username, display, role), null);
        }
        catch (LdapException ex) when (ex.ErrorCode == 49) { return (null, null); }
        catch (LdapException ex) { return (null, "Chyba spojenia s adresárom: " + ex.Message); }
        catch (DirectoryOperationException ex) { return (null, "Chyba adresára: " + ex.Message); }
    }

    private static LdapConnection Connect(LdapSettings s, TrustStore trust)
    {
        var c = new LdapConnection(new LdapDirectoryIdentifier(s.Server, s.Port)) { AuthType = AuthType.Basic, Timeout = TimeSpan.FromSeconds(15) };
        c.SessionOptions.ProtocolVersion = 3;
        c.SessionOptions.VerifyServerCertificate = (_, cert) => trust.Validate(new System.Security.Cryptography.X509Certificates.X509Certificate2(cert), null, System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors, s.SkipCertificateCheck);
        if (s.Security == LdapSecurity.Ldaps) c.SessionOptions.SecureSocketLayer = true;
        else if (s.Security == LdapSecurity.StartTls) c.SessionOptions.StartTransportLayerSecurity(null);
        return c;
    }

    private static string? Attr(SearchResultEntry e, string name) => e.Attributes.Contains(name) && e.Attributes[name].Count > 0 ? (string)e.Attributes[name][0] : null;

    private static bool Matches(string memberDn, string group) =>
        string.Equals(memberDn, group, StringComparison.OrdinalIgnoreCase) || memberDn.StartsWith("CN=" + group + ",", StringComparison.OrdinalIgnoreCase);

    /// <summary>Escapovanie hodnoty do LDAP filtra (RFC 4515) – ochrana pred LDAP injection.</summary>
    public static string Escape(string v) => v.Replace("\\", "\\5c").Replace("*", "\\2a").Replace("(", "\\28").Replace(")", "\\29").Replace("\0", "\\00");
}
