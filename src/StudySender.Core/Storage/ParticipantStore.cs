using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StudySender.Core.Storage;

/// <summary>
/// SQLite úložisko zoznamu účastníkov. Každá inštancia služby (instance_id) má vlastný zoznam, históriu,
/// behy synchronizácie a meta údaje. Nikdy sa neukladajú mená pacientov.
/// </summary>
public sealed class ParticipantStore : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _gate = new();
    private SqliteTransaction? _tx;

    private ParticipantStore(SqliteConnection conn) => _conn = conn;

    /// <summary>Otvorí (alebo vytvorí) databázu. Cesta ":memory:" je pre testy.</summary>
    public static ParticipantStore Open(string path)
    {
        var conn = new SqliteConnection($"Data Source={path}");
        conn.Open();
        var store = new ParticipantStore(conn);
        store.Init(path != ":memory:");
        return store;
    }

    private void Init(bool file)
    {
        if (file) Exec("PRAGMA journal_mode=WAL;");
        Exec("""
            CREATE TABLE IF NOT EXISTS recipients(
              instance_id INTEGER NOT NULL,
              ae TEXT NOT NULL COLLATE NOCASE,
              name TEXT NOT NULL,
              short TEXT NOT NULL DEFAULT '',
              city TEXT NOT NULL DEFAULT '',
              host TEXT,
              port INTEGER,
              accept INTEGER NOT NULL DEFAULT 1,
              active INTEGER NOT NULL DEFAULT 1,
              origin INTEGER NOT NULL DEFAULT 0,
              note TEXT NOT NULL DEFAULT '',
              updated TEXT NOT NULL,
              PRIMARY KEY(instance_id, ae));
            CREATE TABLE IF NOT EXISTS history(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              t TEXT NOT NULL, instance_id INTEGER NOT NULL, ae TEXT NOT NULL,
              field TEXT NOT NULL, old_value TEXT, new_value TEXT);
            CREATE TABLE IF NOT EXISTS runs(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              t TEXT NOT NULL, instance_id INTEGER NOT NULL, ok INTEGER NOT NULL,
              total INTEGER NOT NULL, added INTEGER NOT NULL, modified INTEGER NOT NULL,
              deactivated INTEGER NOT NULL, msg TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS meta(
              instance_id INTEGER NOT NULL, k TEXT NOT NULL, v TEXT,
              PRIMARY KEY(instance_id, k));
            CREATE TABLE IF NOT EXISTS favorites(
              user_name TEXT NOT NULL, instance_id INTEGER NOT NULL, ae TEXT NOT NULL COLLATE NOCASE,
              PRIMARY KEY(user_name, instance_id, ae));
            CREATE TABLE IF NOT EXISTS recent(
              user_name TEXT NOT NULL, instance_id INTEGER NOT NULL, ae TEXT NOT NULL COLLATE NOCASE, t TEXT NOT NULL,
              PRIMARY KEY(user_name, instance_id, ae));
            """);
    }

    // ---------- transakcie ----------

    /// <summary>Vykoná zmeny atomicky. Pri výnimke sa všetko vráti späť.</summary>
    public T InTransaction<T>(Func<T> work)
    {
        lock (_gate)
        {
            if (_tx is not null) return work();
            _tx = _conn.BeginTransaction();
            try
            {
                var result = work();
                _tx.Commit();
                return result;
            }
            catch
            {
                _tx.Rollback();
                throw;
            }
            finally
            {
                _tx.Dispose();
                _tx = null;
            }
        }
    }

    // ---------- účastníci ----------

    public IReadOnlyList<Participant> GetAll(int instance)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT ae,name,short,city,host,port,accept,active,origin,note,updated FROM recipients WHERE instance_id=$i ORDER BY ae");
            cmd.Parameters.AddWithValue("$i", instance);
            using var r = cmd.ExecuteReader();
            var list = new List<Participant>();
            while (r.Read()) list.Add(Read(r));
            return list;
        }
    }

    public Participant? Get(int instance, string ae)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT ae,name,short,city,host,port,accept,active,origin,note,updated FROM recipients WHERE instance_id=$i AND ae=$ae");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$ae", ae);
            using var r = cmd.ExecuteReader();
            return r.Read() ? Read(r) : null;
        }
    }

    public void Save(int instance, Participant p)
    {
        lock (_gate)
        {
            using var cmd = Cmd("""
                INSERT INTO recipients(instance_id,ae,name,short,city,host,port,accept,active,origin,note,updated)
                VALUES($i,$ae,$name,$short,$city,$host,$port,$accept,$active,$origin,$note,$updated)
                ON CONFLICT(instance_id,ae) DO UPDATE SET
                  name=$name, short=$short, city=$city, host=$host, port=$port, accept=$accept,
                  active=$active, origin=$origin, note=$note, updated=$updated;
                """);
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$ae", p.Ae);
            cmd.Parameters.AddWithValue("$name", p.Name);
            cmd.Parameters.AddWithValue("$short", p.Short);
            cmd.Parameters.AddWithValue("$city", p.City);
            cmd.Parameters.AddWithValue("$host", (object?)p.Host ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$port", (object?)p.Port ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$accept", p.Accept ? 1 : 0);
            cmd.Parameters.AddWithValue("$active", p.Active ? 1 : 0);
            cmd.Parameters.AddWithValue("$origin", (int)p.Origin);
            cmd.Parameters.AddWithValue("$note", p.Note);
            cmd.Parameters.AddWithValue("$updated", p.Updated.ToString("o", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    public bool Delete(int instance, string ae)
    {
        lock (_gate)
        {
            using var cmd = Cmd("DELETE FROM recipients WHERE instance_id=$i AND ae=$ae");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$ae", ae);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Vymaže zoznam, históriu, behy a meta inštancie. Ručné záznamy len ak includeManual.</summary>
    public int Clear(int instance, bool includeManual)
    {
        return InTransaction(() =>
        {
            int removed;
            using (var cmd = Cmd(includeManual
                       ? "DELETE FROM recipients WHERE instance_id=$i"
                       : "DELETE FROM recipients WHERE instance_id=$i AND origin=0"))
            {
                cmd.Parameters.AddWithValue("$i", instance);
                removed = cmd.ExecuteNonQuery();
            }
            foreach (var table in new[] { "history", "runs", "meta" })
            {
                using var cmd = Cmd($"DELETE FROM {table} WHERE instance_id=$i");
                cmd.Parameters.AddWithValue("$i", instance);
                cmd.ExecuteNonQuery();
            }
            return removed;
        });
    }

    public int CountActive(int instance)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT COUNT(*) FROM recipients WHERE instance_id=$i AND active=1");
            cmd.Parameters.AddWithValue("$i", instance);
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
    }

    // ---------- história, behy, meta ----------

    public void AddHistory(int instance, string ae, string field, string? oldValue, string? newValue, DateTimeOffset t)
    {
        lock (_gate)
        {
            using var cmd = Cmd("INSERT INTO history(t,instance_id,ae,field,old_value,new_value) VALUES($t,$i,$ae,$f,$o,$n)");
            cmd.Parameters.AddWithValue("$t", t.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$ae", ae);
            cmd.Parameters.AddWithValue("$f", field);
            cmd.Parameters.AddWithValue("$o", (object?)oldValue ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$n", (object?)newValue ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<HistoryEntry> GetHistory(int instance, int limit = 200)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT t,ae,field,old_value,new_value FROM history WHERE instance_id=$i ORDER BY id DESC LIMIT $l");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$l", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<HistoryEntry>();
            while (r.Read())
                list.Add(new HistoryEntry(ParseTime(r.GetString(0)), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
            return list;
        }
    }

    public void AddRun(int instance, RunInfo run)
    {
        lock (_gate)
        {
            using var cmd = Cmd("INSERT INTO runs(t,instance_id,ok,total,added,modified,deactivated,msg) VALUES($t,$i,$ok,$tot,$a,$m,$d,$msg)");
            cmd.Parameters.AddWithValue("$t", run.Time.ToString("o", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$ok", run.Ok ? 1 : 0);
            cmd.Parameters.AddWithValue("$tot", run.Total);
            cmd.Parameters.AddWithValue("$a", run.Added);
            cmd.Parameters.AddWithValue("$m", run.Modified);
            cmd.Parameters.AddWithValue("$d", run.Deactivated);
            cmd.Parameters.AddWithValue("$msg", run.Message);
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<RunInfo> GetRuns(int instance, int limit = 50)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT t,ok,total,added,modified,deactivated,msg FROM runs WHERE instance_id=$i ORDER BY id DESC LIMIT $l");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$l", limit);
            using var r = cmd.ExecuteReader();
            var list = new List<RunInfo>();
            while (r.Read())
                list.Add(new RunInfo(ParseTime(r.GetString(0)), r.GetInt32(1) == 1, r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetString(6)));
            return list;
        }
    }

    public string? GetMeta(int instance, string key)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT v FROM meta WHERE instance_id=$i AND k=$k");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$k", key);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? null : (string)v;
        }
    }

    public int GetMetaInt(int instance, string key) =>
        int.TryParse(GetMeta(instance, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public void SetMeta(int instance, string key, string value)
    {
        lock (_gate)
        {
            using var cmd = Cmd("INSERT INTO meta(instance_id,k,v) VALUES($i,$k,$v) ON CONFLICT(instance_id,k) DO UPDATE SET v=$v");
            cmd.Parameters.AddWithValue("$i", instance);
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- obľúbení a naposledy použití (na používateľa) ----------

    public bool ToggleFavorite(string user, int instance, string ae)
    {
        lock (_gate)
        {
            using (var del = Cmd("DELETE FROM favorites WHERE user_name=$u AND instance_id=$i AND ae=$ae"))
            {
                del.Parameters.AddWithValue("$u", user);
                del.Parameters.AddWithValue("$i", instance);
                del.Parameters.AddWithValue("$ae", ae);
                if (del.ExecuteNonQuery() > 0) return false;
            }
            using var ins = Cmd("INSERT INTO favorites(user_name,instance_id,ae) VALUES($u,$i,$ae)");
            ins.Parameters.AddWithValue("$u", user);
            ins.Parameters.AddWithValue("$i", instance);
            ins.Parameters.AddWithValue("$ae", ae);
            ins.ExecuteNonQuery();
            return true;
        }
    }

    /// <summary>Zapíše príjemcu na začiatok „Naposledy“ (najviac 10 na používateľa a inštanciu).</summary>
    public void TouchRecent(string user, int instance, string ae, DateTimeOffset t, int keep = 10)
    {
        InTransaction(() =>
        {
            using (var up = Cmd("INSERT INTO recent(user_name,instance_id,ae,t) VALUES($u,$i,$ae,$t) ON CONFLICT(user_name,instance_id,ae) DO UPDATE SET t=$t"))
            {
                up.Parameters.AddWithValue("$u", user);
                up.Parameters.AddWithValue("$i", instance);
                up.Parameters.AddWithValue("$ae", ae);
                up.Parameters.AddWithValue("$t", t.ToString("o", CultureInfo.InvariantCulture));
                up.ExecuteNonQuery();
            }
            using var trim = Cmd("""
                DELETE FROM recent WHERE user_name=$u AND instance_id=$i AND ae NOT IN
                  (SELECT ae FROM recent WHERE user_name=$u AND instance_id=$i ORDER BY t DESC LIMIT $k)
                """);
            trim.Parameters.AddWithValue("$u", user);
            trim.Parameters.AddWithValue("$i", instance);
            trim.Parameters.AddWithValue("$k", keep);
            trim.ExecuteNonQuery();
            return 0;
        });
    }

    // ---------- vyhľadávanie príjemcu ----------

    /// <summary>
    /// Vyhľadávanie od 2 znakov (podreťazec v Názov + Skratka + Mesto + AE, bez diakritiky a veľkých písmen).
    /// Len aktívni účastníci, najviac <paramref name="limit"/> riadkov. Pri „Všetci“ a menej ako 2 znakoch je výsledok prázdny.
    /// </summary>
    public SearchResult Search(int instance, string user, string? query, RecipientFilter filter, int limit = 200)
    {
        var all = GetAll(instance).Where(p => p.Active).ToList();
        var favorites = new HashSet<string>(ReadAeSet("SELECT ae FROM favorites WHERE user_name=$u AND instance_id=$i", user, instance), StringComparer.OrdinalIgnoreCase);
        var recent = ReadRecent(user, instance);

        var q = Text.Normalize(query?.Trim());
        var useQuery = q.Length >= 2;

        if (filter == RecipientFilter.All && !useQuery)
            return new SearchResult([], 0, false);

        IEnumerable<Participant> rows = all;
        if (filter == RecipientFilter.Favorites) rows = rows.Where(p => favorites.Contains(p.Ae));
        if (filter == RecipientFilter.Recent) rows = rows.Where(p => recent.ContainsKey(p.Ae));
        if (useQuery) rows = rows.Where(p => Text.Normalize($"{p.Name} {p.Short} {p.City} {p.Ae}").Contains(q, StringComparison.Ordinal));

        var ordered = filter == RecipientFilter.Recent
            ? rows.OrderByDescending(p => recent[p.Ae]).ToList()
            : rows.OrderBy(p => Text.Normalize(p.Name), StringComparer.Ordinal).ToList();

        var page = ordered.Take(limit)
            .Select(p => new RecipientRow(p, favorites.Contains(p.Ae), recent.ContainsKey(p.Ae)))
            .ToList();
        return new SearchResult(page, ordered.Count, ordered.Count > limit);
    }

    // ---------- pomocné ----------

    private List<string> ReadAeSet(string sql, string user, int instance)
    {
        lock (_gate)
        {
            using var cmd = Cmd(sql);
            cmd.Parameters.AddWithValue("$u", user);
            cmd.Parameters.AddWithValue("$i", instance);
            using var r = cmd.ExecuteReader();
            var list = new List<string>();
            while (r.Read()) list.Add(r.GetString(0));
            return list;
        }
    }

    private Dictionary<string, DateTimeOffset> ReadRecent(string user, int instance)
    {
        lock (_gate)
        {
            using var cmd = Cmd("SELECT ae,t FROM recent WHERE user_name=$u AND instance_id=$i");
            cmd.Parameters.AddWithValue("$u", user);
            cmd.Parameters.AddWithValue("$i", instance);
            using var r = cmd.ExecuteReader();
            var d = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
            while (r.Read()) d[r.GetString(0)] = ParseTime(r.GetString(1));
            return d;
        }
    }

    private static Participant Read(SqliteDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
        r.IsDBNull(4) ? null : r.GetString(4),
        r.IsDBNull(5) ? null : r.GetInt32(5),
        r.GetInt32(6) == 1, r.GetInt32(7) == 1, (Origin)r.GetInt32(8), r.GetString(9), ParseTime(r.GetString(10)));

    private static DateTimeOffset ParseTime(string s) =>
        DateTimeOffset.Parse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private SqliteCommand Cmd(string sql)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = _tx;
        return cmd;
    }

    private void Exec(string sql)
    {
        using var cmd = Cmd(sql);
        cmd.ExecuteNonQuery();
    }

    public void Dispose() => _conn.Dispose();
}
