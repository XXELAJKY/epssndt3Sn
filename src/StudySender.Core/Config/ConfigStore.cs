using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StudySender.Core.Config;

public static class Roles
{
    public const string Reception = "Recepcia", Technician = "Laborant", Doctor = "Lekár", Marketing = "Marketing", Admin = "Admin";
    public static readonly string[] All = [Reception, Technician, Doctor, Marketing, Admin];
    public static bool CanSend(string role) => role is Reception or Technician or Doctor or Admin;
    public static bool SeesFullJournal(string role) => role is Marketing or Admin;
}

/// <summary>[ZMENA 0.8.0 AI] Globálne vypínače a oprávnenia podľa rolí pre sekciu AI a náhľad štúdií (konfigurovateľné správcom).</summary>
public sealed class FeatureSettings
{
    public bool AiEnabled { get; set; } = true;
    public bool PreviewEnabled { get; set; } = true;
    public Dictionary<string, bool> RoleAi { get; set; } = new() { [Roles.Reception] = true, [Roles.Technician] = true, [Roles.Doctor] = true, [Roles.Marketing] = false, [Roles.Admin] = true };
    public Dictionary<string, bool> RolePreview { get; set; } = new() { [Roles.Reception] = true, [Roles.Technician] = true, [Roles.Doctor] = true, [Roles.Marketing] = false, [Roles.Admin] = true };
    public int PreviewConcurrency { get; set; } = 2;
    public int PreviewMaxImages { get; set; } = 600;
    public int PreviewCacheMin { get; set; } = 10;
    public int PreviewCacheMb { get; set; } = 500;
    public bool PreviewAutoThumbs { get; set; } = true;
}

public sealed record PacsSource(int Id, string Name, string Host, int Port, string Ae, bool Active);
public sealed record ServiceInstance(int Id, ServiceKind Kind, string Name, string CallingAe, string? RouterHost, int? RouterPort,
    AddressMode Mode, string? ListUrl, int ListIntervalMin, bool Active, string TestAe = "", int TimeoutSec = 60, bool Confirm = true);
public sealed record AppUser(int Id, string Username, string Display, string Role, string Source, bool Active, DateTimeOffset? LastLogin, bool? AiPerm = null, bool? PreviewPerm = null);
public sealed record AccessPair(int PacsId, int InstanceId);
public sealed record JobRow(long Id, DateTimeOffset Created, string User, int PacsId, int InstanceId, string RecipientAe, string StudyUid,
    string Status, int Total, int Sent, string Message, DateTimeOffset? Finished, IReadOnlyList<string>? Series = null);
internal sealed record LoginRow(int Id, string? Pw, bool Active, string Src);
public sealed record AuditRow(long Id, DateTimeOffset Time, string User, string Action, int? InstanceId, string Detail);

/// <summary>Konfigurácia, používatelia, prístupy, fronta úloh a denník. Nikdy neukladá údaje o pacientoch.</summary>
public sealed class ConfigStore
{
    private readonly Db _db;
    private readonly Func<DateTimeOffset> _now;

    public ConfigStore(Db db, Func<DateTimeOffset>? clock = null)
    {
        _db = db;
        _now = clock ?? (() => DateTimeOffset.Now);
        _db.Exec("""
            CREATE TABLE IF NOT EXISTS pacs(id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE, host TEXT NOT NULL, port INTEGER NOT NULL, ae TEXT NOT NULL, active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS instances(id INTEGER PRIMARY KEY AUTOINCREMENT, kind INTEGER NOT NULL, name TEXT NOT NULL UNIQUE,
              router_ae TEXT NOT NULL DEFAULT '', test_ae TEXT NOT NULL DEFAULT '', router_host TEXT, router_port INTEGER, mode INTEGER NOT NULL DEFAULT 0,
              list_url TEXT, list_interval INTEGER NOT NULL DEFAULT 0, active INTEGER NOT NULL DEFAULT 1);
            CREATE TABLE IF NOT EXISTS users(id INTEGER PRIMARY KEY AUTOINCREMENT, username TEXT NOT NULL UNIQUE COLLATE NOCASE, display TEXT NOT NULL,
              role TEXT NOT NULL, source TEXT NOT NULL DEFAULT 'local', pw TEXT, active INTEGER NOT NULL DEFAULT 1, last_login TEXT);
            CREATE TABLE IF NOT EXISTS access(user_id INTEGER NOT NULL, pacs_id INTEGER NOT NULL, instance_id INTEGER NOT NULL, PRIMARY KEY(user_id,pacs_id,instance_id));
            CREATE TABLE IF NOT EXISTS settings(k TEXT PRIMARY KEY, v TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS jobs(id INTEGER PRIMARY KEY AUTOINCREMENT, created TEXT NOT NULL, user_name TEXT NOT NULL, pacs_id INTEGER NOT NULL,
              instance_id INTEGER NOT NULL, recipient_ae TEXT NOT NULL, study_uid TEXT NOT NULL, status TEXT NOT NULL, total INTEGER NOT NULL DEFAULT 0,
              sent INTEGER NOT NULL DEFAULT 0, msg TEXT NOT NULL DEFAULT '', finished TEXT);
            CREATE TABLE IF NOT EXISTS audit(id INTEGER PRIMARY KEY AUTOINCREMENT, t TEXT NOT NULL, user_name TEXT NOT NULL, action TEXT NOT NULL, instance_id INTEGER, detail TEXT NOT NULL DEFAULT '');
            """);
        // [ZMENA 0.5.0 SÉRIE] Starší databázy nemajú stĺpec s vybranými sériami – doplní sa.
        if (!_db.Query("PRAGMA table_info(jobs)", r => r.GetString(1)).Contains("series_uids"))
            _db.Exec("ALTER TABLE jobs ADD COLUMN series_uids TEXT");
        // [ZMENA 0.6.0 JAZYKY] Jazyk rozhrania sa prideľuje konkrétnemu používateľovi (prázdny = zatiaľ nevybraný).
        if (!_db.Query("PRAGMA table_info(users)", r => r.GetString(1)).Contains("lang"))
            _db.Exec("ALTER TABLE users ADD COLUMN lang TEXT");
        // [ZMENA 0.8.0 AI] Ciele AI: časový limit a potvrdenie; používateľ: výnimky z oprávnení rolí (NULL = podľa roly).
        var ic = _db.Query("PRAGMA table_info(instances)", r => r.GetString(1));
        if (!ic.Contains("timeout_s")) _db.Exec("ALTER TABLE instances ADD COLUMN timeout_s INTEGER NOT NULL DEFAULT 60");
        if (!ic.Contains("confirm")) _db.Exec("ALTER TABLE instances ADD COLUMN confirm INTEGER NOT NULL DEFAULT 1");
        var uc = _db.Query("PRAGMA table_info(users)", r => r.GetString(1));
        if (!uc.Contains("ai_perm")) _db.Exec("ALTER TABLE users ADD COLUMN ai_perm INTEGER");
        if (!uc.Contains("preview_perm")) _db.Exec("ALTER TABLE users ADD COLUMN preview_perm INTEGER");
    }

    // ---------- [ZMENA 0.8.0 AI] oprávnenia a vypínače ----------

    public FeatureSettings Features() => GetSetting<FeatureSettings>("features");

    public bool CanAi(AppUser u)
    {
        var f = Features();
        if (!f.AiEnabled || !u.Active) return false;
        if (u.Role == Roles.Admin) return true;
        return u.AiPerm ?? f.RoleAi.GetValueOrDefault(u.Role, false);
    }

    public bool CanPreview(AppUser u)
    {
        var f = Features();
        if (!f.PreviewEnabled || !u.Active) return false;
        if (u.Role == Roles.Admin) return true;
        return u.PreviewPerm ?? f.RolePreview.GetValueOrDefault(u.Role, false);
    }

    public OpResult SaveFeatures(FeatureSettings f)
    {
        if (f.PreviewConcurrency is < 1 or > 8) return OpResult.Fail("Súbežné načítania náhľadu musia byť 1–8.");
        if (f.PreviewMaxImages is < 10 or > 5000) return OpResult.Fail("Maximum obrazov náhľadu musí byť 10–5000.");
        if (f.PreviewCacheMin is < 1 or > 240) return OpResult.Fail("Cache náhľadu musí byť 1–240 minút.");
        if (f.PreviewCacheMb is < 50 or > 20000) return OpResult.Fail("Veľkosť cache náhľadu musí byť 50–20000 MB.");
        foreach (var r in Roles.All) { f.RoleAi.TryAdd(r, false); f.RolePreview.TryAdd(r, false); }
        SetSetting("features", f);
        return OpResult.Success("Nastavenia uložené.");
    }

    // ---------- nastavenia (JSON) ----------

    public T GetSetting<T>(string key) where T : new()
    {
        var v = _db.One("SELECT v FROM settings WHERE k=$k", r => r.GetString(0), ("$k", key));
        if (v is null) return new T();
        try { return JsonSerializer.Deserialize<T>(v) ?? new T(); } catch { return new T(); }
    }

    public void SetSetting<T>(string key, T value) =>
        _db.Exec("INSERT INTO settings(k,v) VALUES($k,$v) ON CONFLICT(k) DO UPDATE SET v=$v", ("$k", key), ("$v", JsonSerializer.Serialize(value)));

    // ---------- PACS zdroje ----------

    private static PacsSource ReadPacs(SqliteDataReader r) => new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetInt32(5) == 1);

    public List<PacsSource> Pacs() => _db.Query("SELECT id,name,host,port,ae,active FROM pacs ORDER BY name", ReadPacs);
    public PacsSource? PacsById(int id) => _db.One("SELECT id,name,host,port,ae,active FROM pacs WHERE id=$i", ReadPacs, ("$i", id));

    public OpResult SavePacs(PacsSource p)
    {
        if (string.IsNullOrWhiteSpace(p.Name)) return OpResult.Fail("Názov PACS je povinný.");
        if (string.IsNullOrWhiteSpace(p.Host)) return OpResult.Fail("Adresa PACS je povinná.");
        if (!AeRules.IsValidPort(p.Port)) return OpResult.Fail("Port musí byť v rozsahu 1–65535.");
        if (!AeRules.IsValid(p.Ae)) return OpResult.Fail("AE Title PACS je neplatný (1–16 znakov ASCII).");
        try
        {
            if (p.Id == 0)
                _db.Insert("INSERT INTO pacs(name,host,port,ae,active) VALUES($n,$h,$p,$a,$x)", ("$n", p.Name.Trim()), ("$h", p.Host.Trim()), ("$p", p.Port), ("$a", p.Ae.Trim()), ("$x", p.Active ? 1 : 0));
            else
                _db.Exec("UPDATE pacs SET name=$n,host=$h,port=$p,ae=$a,active=$x WHERE id=$i", ("$n", p.Name.Trim()), ("$h", p.Host.Trim()), ("$p", p.Port), ("$a", p.Ae.Trim()), ("$x", p.Active ? 1 : 0), ("$i", p.Id));
        }
        catch (SqliteException) { return OpResult.Fail("PACS s týmto názvom už existuje."); }
        return OpResult.Success("PACS uložený.");
    }

    public void DeletePacs(int id)
    {
        _db.Exec("DELETE FROM access WHERE pacs_id=$i", ("$i", id));
        _db.Exec("DELETE FROM pacs WHERE id=$i", ("$i", id));
    }

    // ---------- inštancie služieb ----------

    private static ServiceInstance ReadInst(SqliteDataReader r) => new(r.GetInt32(0), (ServiceKind)r.GetInt32(1), r.GetString(2), r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4), r.IsDBNull(5) ? null : r.GetInt32(5), (AddressMode)r.GetInt32(6),
        r.IsDBNull(7) ? null : r.GetString(7), r.GetInt32(8), r.GetInt32(9) == 1, r.GetString(10), r.GetInt32(11), r.GetInt32(12) == 1);

    private const string InstCols = "id,kind,name,router_ae,router_host,router_port,mode,list_url,list_interval,active,test_ae,timeout_s,confirm";
    public List<ServiceInstance> Instances() => _db.Query($"SELECT {InstCols} FROM instances ORDER BY kind,name", ReadInst);
    public ServiceInstance? InstanceById(int id) => _db.One($"SELECT {InstCols} FROM instances WHERE id=$i", ReadInst, ("$i", id));

    public OpResult SaveInstance(ServiceInstance s)
    {
        if (string.IsNullOrWhiteSpace(s.Name)) return OpResult.Fail("Názov inštancie je povinný.");
        if (s.CallingAe.Length > 0 && !AeRules.IsValid(s.CallingAe.Trim())) return OpResult.Fail("Volajúci AE je neplatný (max. 16 znakov ASCII).");
        if (s.TestAe.Length > 0 && !AeRules.IsValid(s.TestAe.Trim())) return OpResult.Fail("Testovací AE je neplatný (max. 16 znakov ASCII).");
        if (s.RouterPort is not null && !AeRules.IsValidPort(s.RouterPort)) return OpResult.Fail("Port routera musí byť v rozsahu 1–65535.");
        if (s.Mode == AddressMode.Fixed && (string.IsNullOrWhiteSpace(s.RouterHost) || s.RouterPort is null))
            return OpResult.Fail("Pri pevnej adrese zadajte IP aj port routera.");
        if (s.ListIntervalMin < 0) return OpResult.Fail("Interval aktualizácie nemôže byť záporný.");
        if (s.Kind == ServiceKind.Ai)
        {
            // [ZMENA 0.8.0 AI] Cieľ AI je pevný DICOM uzol: adresa, port a AE title cieľa sú povinné, zoznam účastníkov sa nepoužíva.
            if (string.IsNullOrWhiteSpace(s.RouterHost)) return OpResult.Fail("Zadajte adresu cieľa AI (IP alebo názov).");
            if (s.RouterPort is null) return OpResult.Fail("Zadajte port cieľa AI.");
            if (string.IsNullOrWhiteSpace(s.TestAe) || !AeRules.IsValid(s.TestAe.Trim())) return OpResult.Fail("AE title cieľa AI je povinný (1–16 znakov ASCII).");
            if (s.TimeoutSec is < 5 or > 600) return OpResult.Fail("Časový limit musí byť 5–600 sekúnd.");
            s = s with { Mode = AddressMode.Fixed, ListUrl = null, ListIntervalMin = 0 };
        }
        var args = new (string, object?)[] { ("$k", (int)s.Kind), ("$n", s.Name.Trim()), ("$ae", s.CallingAe.Trim()), ("$ta", s.TestAe.Trim()), ("$h", string.IsNullOrWhiteSpace(s.RouterHost) ? null : s.RouterHost.Trim()),
            ("$p", s.RouterPort), ("$m", (int)s.Mode), ("$u", string.IsNullOrWhiteSpace(s.ListUrl) ? null : s.ListUrl.Trim()), ("$iv", s.ListIntervalMin), ("$x", s.Active ? 1 : 0), ("$i", s.Id), ("$to", s.TimeoutSec), ("$cf", s.Confirm ? 1 : 0) };
        try
        {
            if (s.Id == 0)
                _db.Insert("INSERT INTO instances(kind,name,router_ae,test_ae,router_host,router_port,mode,list_url,list_interval,active,timeout_s,confirm) VALUES($k,$n,$ae,$ta,$h,$p,$m,$u,$iv,$x,$to,$cf)", args);
            else
                _db.Exec("UPDATE instances SET kind=$k,name=$n,router_ae=$ae,test_ae=$ta,router_host=$h,router_port=$p,mode=$m,list_url=$u,list_interval=$iv,active=$x,timeout_s=$to,confirm=$cf WHERE id=$i", args);
        }
        catch (SqliteException) { return OpResult.Fail("Inštancia s týmto názvom už existuje."); }
        return OpResult.Success("Inštancia uložená.");
    }

    public void DeleteInstance(int id)
    {
        _db.Exec("DELETE FROM access WHERE instance_id=$i", ("$i", id));
        _db.Exec("DELETE FROM instances WHERE id=$i", ("$i", id));
    }

    // ---------- používatelia ----------

    private static AppUser ReadUser(SqliteDataReader r) => new(r.GetInt32(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5) == 1,
        r.IsDBNull(6) ? null : DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        r.IsDBNull(7) ? null : r.GetInt32(7) == 1, r.IsDBNull(8) ? null : r.GetInt32(8) == 1);

    private const string UserCols = "id,username,display,role,source,active,last_login,ai_perm,preview_perm";
    public List<AppUser> Users() => _db.Query($"SELECT {UserCols} FROM users ORDER BY username", ReadUser);
    public static readonly string[] Languages = ["sk", "cs", "en", "pl", "hu", "de"];
    public string? UserLang(int id) => _db.One("SELECT lang FROM users WHERE id=$i", r => r.IsDBNull(0) ? null : r.GetString(0), ("$i", id));
    public OpResult SetUserLang(int id, string? lang)
    {
        if (!string.IsNullOrEmpty(lang) && !Languages.Contains(lang)) return OpResult.Fail("Nepodporovaný jazyk.");
        _db.Exec("UPDATE users SET lang=$l WHERE id=$i", ("$l", string.IsNullOrEmpty(lang) ? null : lang), ("$i", id));
        return OpResult.Success("Jazyk uložený.");
    }
    public AppUser? UserById(int id) => _db.One($"SELECT {UserCols} FROM users WHERE id=$i", ReadUser, ("$i", id));
    public AppUser? UserByName(string name) => _db.One($"SELECT {UserCols} FROM users WHERE username=$u", ReadUser, ("$u", name));
    public bool AnyAdmin() => _db.Scalar("SELECT COUNT(*) FROM users WHERE role='Admin' AND active=1") > 0;

    public OpResult SaveUser(AppUser u, string? newPassword)
    {
        if (string.IsNullOrWhiteSpace(u.Username)) return OpResult.Fail("Používateľské meno je povinné.");
        if (!Roles.All.Contains(u.Role)) return OpResult.Fail("Neznáma rola.");
        if (u.Source == "local" && u.Id == 0 && !PasswordRules.IsAcceptable(newPassword)) return OpResult.Fail(PasswordRules.Requirement);
        if (!string.IsNullOrEmpty(newPassword) && !PasswordRules.IsAcceptable(newPassword)) return OpResult.Fail(PasswordRules.Requirement);
        // posledný aktívny admin sa nesmie zrušiť ani degradovať
        if (u.Id != 0)
        {
            var old = UserById(u.Id);
            if (old is { Role: Roles.Admin, Active: true } && (u.Role != Roles.Admin || !u.Active) && _db.Scalar("SELECT COUNT(*) FROM users WHERE role='Admin' AND active=1 AND id<>$i", ("$i", u.Id)) == 0)
                return OpResult.Fail("Nemožno zrušiť ani zmeniť rolu posledného aktívneho správcu.");
        }
        try
        {
            if (u.Id == 0)
                _db.Insert("INSERT INTO users(username,display,role,source,pw,active,ai_perm,preview_perm) VALUES($u,$d,$r,$s,$p,$a,$ap,$pp)", ("$ap", u.AiPerm is null ? null : u.AiPerm.Value ? 1 : 0), ("$pp", u.PreviewPerm is null ? null : u.PreviewPerm.Value ? 1 : 0), ("$u", u.Username.Trim()), ("$d", u.Display.Trim().Length == 0 ? u.Username.Trim() : u.Display.Trim()),
                    ("$r", u.Role), ("$s", u.Source), ("$p", string.IsNullOrEmpty(newPassword) ? null : PasswordHasher.Hash(newPassword)), ("$a", u.Active ? 1 : 0));
            else
            {
                _db.Exec("UPDATE users SET display=$d,role=$r,active=$a,ai_perm=$ap,preview_perm=$pp WHERE id=$i", ("$d", u.Display.Trim()), ("$r", u.Role), ("$a", u.Active ? 1 : 0), ("$i", u.Id),
                    ("$ap", u.AiPerm is null ? null : u.AiPerm.Value ? 1 : 0), ("$pp", u.PreviewPerm is null ? null : u.PreviewPerm.Value ? 1 : 0));
                if (!string.IsNullOrEmpty(newPassword)) _db.Exec("UPDATE users SET pw=$p WHERE id=$i", ("$p", PasswordHasher.Hash(newPassword)), ("$i", u.Id));
            }
        }
        catch (SqliteException) { return OpResult.Fail("Používateľ s týmto menom už existuje."); }
        return OpResult.Success("Používateľ uložený.");
    }

    public OpResult DeleteUser(int id)
    {
        var u = UserById(id);
        if (u is null) return OpResult.Fail("Používateľ neexistuje.");
        if (u is { Role: Roles.Admin, Active: true } && _db.Scalar("SELECT COUNT(*) FROM users WHERE role='Admin' AND active=1 AND id<>$i", ("$i", id)) == 0)
            return OpResult.Fail("Nemožno zmazať posledného aktívneho správcu.");
        _db.Exec("DELETE FROM access WHERE user_id=$i", ("$i", id));
        _db.Exec("DELETE FROM users WHERE id=$i", ("$i", id));
        return OpResult.Success("Používateľ zmazaný.");
    }

    /// <summary>Overí lokálne heslo. Vráti používateľa alebo null (rovnaký čas pri neznámom mene).</summary>
    public AppUser? VerifyLocal(string username, string password)
    {
        var row = _db.One("SELECT id,pw,active,source FROM users WHERE username=$u", r => new LoginRow(r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2) == 1, r.GetString(3)), ("$u", username));
        var ok = PasswordHasher.Verify(password, row?.Pw);
        if (row is null || !ok || !row.Active || row.Src != "local") return null;
        TouchLogin(row.Id);
        return UserById(row.Id);
    }

    public void TouchLogin(int id) => _db.Exec("UPDATE users SET last_login=$t WHERE id=$i", ("$t", _now().ToString("o", CultureInfo.InvariantCulture)), ("$i", id));

    /// <summary>Vytvorí/aktualizuje účet z adresára (LDAP) pri prihlásení.</summary>
    public AppUser UpsertDirectoryUser(string username, string display, string role)
    {
        var u = UserByName(username);
        if (u is null)
        {
            var id = _db.Insert("INSERT INTO users(username,display,role,source,active) VALUES($u,$d,$r,'ldap',1)", ("$u", username), ("$d", display), ("$r", role));
            u = UserById((int)id)!;
        }
        else if (u.Source == "ldap")
            _db.Exec("UPDATE users SET display=$d, role=$r WHERE id=$i", ("$d", display), ("$r", role), ("$i", u.Id));
        TouchLogin(u.Id);
        return UserById(u.Id)!;
    }

    // ---------- prístupová matica ----------

    public List<AccessPair> AccessOf(int userId) =>
        _db.Query("SELECT pacs_id,instance_id FROM access WHERE user_id=$u", r => new AccessPair(r.GetInt32(0), r.GetInt32(1)), ("$u", userId));

    /// <summary>[ZMENA 0.5.11 SPRÁVCA VIDÍ VŠETKO] Správca má automaticky prístup ku všetkým aktívnym zdrojom a službám, ostatným sa prideľuje po dvojiciach.</summary>
    public List<AccessPair> EffectiveAccess(AppUser u) => u.Role == Roles.Admin
        ? _db.Query("SELECT p.id,i.id FROM pacs p CROSS JOIN instances i WHERE p.active=1 AND i.active=1 ORDER BY i.name,p.name", r => new AccessPair(r.GetInt32(0), r.GetInt32(1)))
        : AccessOf(u.Id);

    public void SetAccess(int userId, IEnumerable<AccessPair> pairs)
    {
        _db.Exec("DELETE FROM access WHERE user_id=$u", ("$u", userId));
        foreach (var p in pairs.Distinct())
            _db.Exec("INSERT OR IGNORE INTO access(user_id,pacs_id,instance_id) VALUES($u,$p,$i)", ("$u", userId), ("$p", p.PacsId), ("$i", p.InstanceId));
    }

    /// <summary>[ZMENA 0.8.0 AI] Prístup k cieľu AI: oprávnenie „Odoslať do AI“ (rola/výnimka) + pridelená dvojica PACS × cieľ.</summary>
    public bool HasAiAccess(AppUser u, int pacsId, int instanceId) =>
        CanAi(u) && InstanceById(instanceId) is { Kind: ServiceKind.Ai, Active: true } && HasPair(u, pacsId, instanceId);

    private bool HasPair(AppUser u, int pacsId, int instanceId) => u.Role == Roles.Admin
        ? _db.Scalar("SELECT COUNT(*) FROM pacs p, instances i WHERE p.id=$p AND i.id=$i AND p.active=1 AND i.active=1", ("$p", pacsId), ("$i", instanceId)) > 0
        : _db.Scalar("SELECT COUNT(*) FROM access a JOIN pacs p ON p.id=a.pacs_id JOIN instances i ON i.id=a.instance_id WHERE a.user_id=$u AND a.pacs_id=$p AND a.instance_id=$i AND p.active=1 AND i.active=1",
            ("$u", u.Id), ("$p", pacsId), ("$i", instanceId)) > 0;

    public bool HasAccess(AppUser u, int pacsId, int instanceId) =>
        u.Active && Roles.CanSend(u.Role) && InstanceById(instanceId) is { Kind: not ServiceKind.Ai } && (u.Role == Roles.Admin
        ? _db.Scalar("SELECT COUNT(*) FROM pacs p, instances i WHERE p.id=$p AND i.id=$i AND p.active=1 AND i.active=1", ("$p", pacsId), ("$i", instanceId)) > 0
        :
        _db.Scalar("SELECT COUNT(*) FROM access a JOIN pacs p ON p.id=a.pacs_id JOIN instances i ON i.id=a.instance_id WHERE a.user_id=$u AND a.pacs_id=$p AND a.instance_id=$i AND p.active=1 AND i.active=1",
            ("$u", u.Id), ("$p", pacsId), ("$i", instanceId)) > 0);

    // ---------- fronta úloh ----------

    private const string JobCols = "id,created,user_name,pacs_id,instance_id,recipient_ae,study_uid,status,total,sent,msg,finished,series_uids";
    private static JobRow ReadJob(SqliteDataReader r) => new(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        r.GetString(2), r.GetInt32(3), r.GetInt32(4), r.GetString(5), r.GetString(6), r.GetString(7), r.GetInt32(8), r.GetInt32(9), r.GetString(10),
        r.IsDBNull(11) ? null : DateTimeOffset.Parse(r.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
        r.IsDBNull(12) || r.GetString(12).Length == 0 ? null : r.GetString(12).Split(',', StringSplitOptions.RemoveEmptyEntries));

    /// <param name="seriesUids">Ak je zadané, odošlú sa len tieto série štúdia; inak celé štúdium.</param>
    public long EnqueueJob(string user, int pacsId, int instanceId, string recipientAe, string studyUid, IReadOnlyList<string>? seriesUids = null) =>
        _db.Insert("INSERT INTO jobs(created,user_name,pacs_id,instance_id,recipient_ae,study_uid,status,series_uids) VALUES($t,$u,$p,$i,$a,$s,'Čaká',$se)",
            ("$t", _now().ToString("o", CultureInfo.InvariantCulture)), ("$u", user), ("$p", pacsId), ("$i", instanceId), ("$a", recipientAe), ("$s", studyUid),
            ("$se", seriesUids is { Count: > 0 } ? string.Join(',', seriesUids) : null));

    public JobRow? Job(long id) => _db.One($"SELECT {JobCols} FROM jobs WHERE id=$i", ReadJob, ("$i", id));
    public JobRow? NextWaiting() => _db.One($"SELECT {JobCols} FROM jobs WHERE status='Čaká' ORDER BY id LIMIT 1", ReadJob);

    public List<JobRow> Jobs(string? user, int limit = 200) =>
        _db.Query($"SELECT {JobCols} FROM jobs WHERE ($u IS NULL OR user_name=$u) ORDER BY id DESC LIMIT $l", ReadJob, ("$u", user), ("$l", limit));

    public void UpdateJob(long id, string status, int total, int sent, string message, bool finished) =>
        _db.Exec("UPDATE jobs SET status=$s,total=$t,sent=$n,msg=$m,finished=CASE WHEN $f=1 THEN $now ELSE finished END WHERE id=$i",
            ("$s", status), ("$t", total), ("$n", sent), ("$m", message), ("$f", finished ? 1 : 0), ("$now", _now().ToString("o", CultureInfo.InvariantCulture)), ("$i", id));

    /// <summary>Po reštarte služby: rozpracované úlohy vráti do stavu „Čaká“.</summary>
    public int RequeueInterrupted() => _db.Exec("UPDATE jobs SET status='Čaká', msg='Obnovené po reštarte služby' WHERE status='Prebieha'");

    public bool CancelWaiting(long id, string user, bool any) =>
        _db.Exec("UPDATE jobs SET status='Zrušené', finished=$t WHERE id=$i AND status='Čaká' AND ($a=1 OR user_name=$u)",
            ("$t", _now().ToString("o", CultureInfo.InvariantCulture)), ("$i", id), ("$a", any ? 1 : 0), ("$u", user)) > 0;

    // ---------- denník ----------

    public void Audit(string user, string action, int? instanceId, string detail) =>
        _db.Exec("INSERT INTO audit(t,user_name,action,instance_id,detail) VALUES($t,$u,$a,$i,$d)",
            ("$t", _now().ToString("o", CultureInfo.InvariantCulture)), ("$u", user), ("$a", action), ("$i", instanceId), ("$d", detail));

    public List<AuditRow> AuditRows(string? user, string? action, int limit = 500) =>
        _db.Query("SELECT id,t,user_name,action,instance_id,detail FROM audit WHERE ($u IS NULL OR user_name=$u) AND ($a IS NULL OR action=$a) ORDER BY id DESC LIMIT $l",
            r => new AuditRow(r.GetInt64(0), DateTimeOffset.Parse(r.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt32(4), r.GetString(5)), ("$u", user), ("$a", action), ("$l", limit));
}

public static class PasswordRules
{
    public const string Requirement = "Heslo musí mať aspoň 10 znakov.";
    public static bool IsAcceptable(string? p) => p is { Length: >= 10 };
}

public static class PasswordHasher
{
    private const int Iterations = 210_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var h = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(h)}";
    }

    /// <summary>Overí heslo. Pri chýbajúcom hashi vykoná fiktívny výpočet (rovnaký čas).</summary>
    public static bool Verify(string password, string? stored)
    {
        var parts = stored?.Split('$');
        if (parts is not { Length: 4 } || parts[0] != "pbkdf2")
        {
            Rfc2898DeriveBytes.Pbkdf2(password, new byte[16], Iterations, HashAlgorithmName.SHA256, 32);
            return false;
        }
        var h = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[2]), int.Parse(parts[1], CultureInfo.InvariantCulture), HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(h, Convert.FromBase64String(parts[3]));
    }
}
