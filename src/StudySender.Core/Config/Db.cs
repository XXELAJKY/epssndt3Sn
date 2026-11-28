using Microsoft.Data.Sqlite;

namespace StudySender.Core.Config;

/// <summary>Tenká obálka nad SQLite: jedno pripojenie, zámok, pomocné dotazy.</summary>
public sealed class Db : IDisposable
{
    private readonly SqliteConnection _c;
    private readonly object _gate = new();

    public Db(string path)
    {
        _c = new SqliteConnection($"Data Source={path};Default Timeout=30");
        _c.Open();
        if (path != ":memory:") Exec("PRAGMA journal_mode=WAL;");
    }

    public int Exec(string sql, params (string, object?)[] p)
    {
        lock (_gate)
        {
            using var cmd = Make(sql, p);
            return cmd.ExecuteNonQuery();
        }
    }

    public long Insert(string sql, params (string, object?)[] p)
    {
        lock (_gate)
        {
            using (var cmd = Make(sql, p)) cmd.ExecuteNonQuery();
            using var id = Make("SELECT last_insert_rowid()", []);
            return (long)id.ExecuteScalar()!;
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p)
    {
        lock (_gate)
        {
            using var cmd = Make(sql, p);
            using var r = cmd.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    public T? One<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] p) where T : class
        => Query(sql, map, p).FirstOrDefault();

    public long Scalar(string sql, params (string, object?)[] p)
    {
        lock (_gate)
        {
            using var cmd = Make(sql, p);
            var v = cmd.ExecuteScalar();
            return v is null or DBNull ? 0 : Convert.ToInt64(v);
        }
    }

    private SqliteCommand Make(string sql, (string, object?)[] p)
    {
        var cmd = _c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public void Dispose() => _c.Dispose();
}
