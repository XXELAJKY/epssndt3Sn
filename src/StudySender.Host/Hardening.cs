using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using StudySender.Core.Config;

namespace StudySender.Host;

// [ZMENA 0.4.0 ZABEZPEČENIE] Ochrana prvého správcu, súbor logu a správa pravidiel firewallu.
// © 2026 VIAIMAGIA.COM & Claude

/// <summary>
/// Ochrana vytvorenia prvého správcu. Kým neexistuje žiadny správca, služba vygeneruje jednorazový kód
/// a uloží ho do súboru v priečinku dát (prístupný len správcom servera). Bez kódu sa správca vytvoriť nedá,
/// takže ním nemôže byť ktokoľvek, kto otvorí web ako prvý. Inštalátor môže správcu vytvoriť aj priamo
/// (súbor bootstrap.txt, ktorý sa po spracovaní zmaže).
/// </summary>
public sealed class SetupGate(AppPaths paths, ConfigStore config, ILogger log)
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private string? _code;

    public string CodeFile => Path.Combine(paths.Data, "setup-code.txt");
    public string BootstrapFile => Path.Combine(paths.Data, "bootstrap.txt");
    public bool Required => !config.AnyAdmin();

    public void Prepare()
    {
        if (config.AnyAdmin()) { Remove(CodeFile); Remove(BootstrapFile); return; }

        if (File.Exists(BootstrapFile) && TryBootstrap()) return;

        var chars = new char[12];
        for (var i = 0; i < chars.Length; i++) chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        _code = new string(chars);
        var shown = $"{_code[..4]}-{_code[4..8]}-{_code[8..]}";
        File.WriteAllText(CodeFile,
            "Kód na vytvorenie prvého správcu (zadajte ho na úvodnej stránke služby):\r\n\r\n" + shown + "\r\n\r\nSúbor sa po vytvorení správcu automaticky zmaže.\r\n", Encoding.UTF8);
        log.LogWarning("Služba nemá žiadneho správcu. Kód na vytvorenie prvého správcu je v súbore {File}", CodeFile);
        if (Environment.UserInteractive) Console.WriteLine($"Kód prvého správcu: {shown}  (uložený aj v {CodeFile})");
    }

    private bool TryBootstrap()
    {
        try
        {
            var kv = File.ReadAllLines(BootstrapFile, Encoding.UTF8).Select(l => l.Split('=', 2)).Where(a => a.Length == 2).ToDictionary(a => a[0].Trim(), a => a[1].TrimEnd('\r'));
            var user = kv.GetValueOrDefault("AdminUser", "").Trim();
            var pwd = kv.GetValueOrDefault("AdminPassword", "");
            if (user.Length == 0 || pwd.Length == 0) { Remove(BootstrapFile); return false; }
            var r = config.SaveUser(new AppUser(0, user, user, Roles.Admin, "local", true, null), pwd);
            Remove(BootstrapFile);
            if (r.Ok) { config.Audit(user, "prvé-nastavenie", null, "Správca vytvorený inštalátorom."); log.LogInformation("Prvý správca bol vytvorený inštalátorom."); return true; }
            log.LogWarning("Správcu z inštalátora sa nepodarilo vytvoriť: {Msg}", r.Message);
        }
        catch (Exception ex) { log.LogWarning("Súbor bootstrap.txt sa nepodarilo spracovať: {Type}", ex.GetType().Name); Remove(BootstrapFile); }
        return false;
    }

    public bool Verify(string? input)
    {
        if (_code is null) return false;
        var clean = new string((input ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(clean.PadRight(32)), Encoding.ASCII.GetBytes(_code.PadRight(32))) && clean.Length == _code.Length;
    }

    public void Done() { _code = null; Remove(CodeFile); }

    private static void Remove(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { /* súbor môže byť zamknutý, skúsi sa pri ďalšom štarte */ } }
}

/// <summary>Jednoduchý súbor logu s rotáciou (app.log, app.log.1 … app.log.5). Do logu sa nezapisujú údaje o pacientoch.</summary>
public sealed class FileLoggerProvider(string folder, long maxBytes = 5_000_000, int keep = 5) : ILoggerProvider
{
    private readonly object _lock = new();
    public string File_ { get; } = Path.Combine(folder, "app.log");

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    internal void Write(LogLevel level, string category, string message, Exception? ex)
    {
        var tag = level switch { LogLevel.Critical => "CRT", LogLevel.Error => "ERR", LogLevel.Warning => "WRN", LogLevel.Information => "INF", _ => "DBG" };
        var cat = category.Contains('.') ? category[(category.LastIndexOf('.') + 1)..] : category;
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {tag} {cat}: {message}";
        if (ex is not null) line += $"{Environment.NewLine}    {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}";
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(folder);
                if (System.IO.File.Exists(File_) && new FileInfo(File_).Length > maxBytes) Rotate();
                System.IO.File.AppendAllText(File_, line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { /* log nesmie zhodiť službu */ }
        }
    }

    private void Rotate()
    {
        for (var i = keep; i >= 1; i--)
        {
            var from = i == 1 ? File_ : $"{File_}.{i - 1}";
            var to = $"{File_}.{i}";
            if (!System.IO.File.Exists(from)) continue;
            if (System.IO.File.Exists(to)) System.IO.File.Delete(to);
            System.IO.File.Move(from, to);
        }
    }

    /// <summary>Posledných n riadkov aktuálneho logu.</summary>
    public string Tail(int lines)
    {
        lock (_lock)
        {
            if (!System.IO.File.Exists(File_)) return "";
            using var fs = new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(fs.Length, 400_000);
            fs.Seek(-len, SeekOrigin.End);
            var buf = new byte[len]; var n = fs.Read(buf, 0, len);
            var all = Encoding.UTF8.GetString(buf, 0, n).Split('\n');
            return string.Join('\n', all.Skip(Math.Max(0, all.Length - lines - 1))).TrimEnd();
        }
    }

    private sealed class FileLogger(FileLoggerProvider p, string cat) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel l) => l != LogLevel.None;
        public void Log<TState>(LogLevel l, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> f)
        { if (IsEnabled(l)) p.Write(l, cat, f(state, ex), ex); }
    }
}

/// <summary>Pravidlá Windows Firewallu pre port webu (a voliteľne port SCP pre C-MOVE). Mimo Windowsu nerobí nič.</summary>
public static class Firewall
{
    public const string WebRule = "StudySender";
    public const string ScpRule = "StudySender SCP";

    public static bool Exists(string rule = WebRule) => Netsh($"advfirewall firewall show rule name=\"{rule}\"").Code == 0;

    /// <summary>Nastaví pravidlo tak, aby povoľovalo práve daný port (existujúce pravidlo sa nahradí). port 0 = pravidlo zmaže.</summary>
    public static (bool Ok, string Message) Ensure(string rule, int port)
    {
        if (!OperatingSystem.IsWindows()) return (true, "Firewall sa mimo Windowsu nespravuje.");
        Netsh($"advfirewall firewall delete rule name=\"{rule}\"");
        if (port <= 0) return (true, "Pravidlo odstránené.");
        var r = Netsh($"advfirewall firewall add rule name=\"{rule}\" dir=in action=allow protocol=TCP localport={port}");
        return r.Code == 0 ? (true, $"Pravidlo firewallu „{rule}“ povoľuje TCP {port}.") : (false, "Pravidlo firewallu sa nepodarilo nastaviť: " + r.Output.Trim());
    }

    private static (int Code, string Output) Netsh(string args)
    {
        if (!OperatingSystem.IsWindows()) return (1, "");
        try
        {
            using var p = Process.Start(new ProcessStartInfo("netsh.exe", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return (-1, "vypršal čas"); }
            return (p.ExitCode, o);
        }
        catch (Exception ex) { return (-1, ex.Message); }
    }
}
