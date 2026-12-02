using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.DataProtection;
using StudySender.Core;
using StudySender.Core.Config;
using StudySender.Core.Notify;
using StudySender.Core.Security;
using StudySender.Core.Storage;
using StudySender.Core.Sync;
using StudySender.Core.Transfer;

namespace StudySender.Host;

public sealed class ServerSettings { public int Port { get; set; } = 0; public bool? ManageFirewall { get; set; } }
public sealed class CertSettings { public string Path { get; set; } = ""; public string Password { get; set; } = ""; }

/// <summary>Šifrovanie hesiel uložených v nastaveniach (DataProtection, kľúče v priečinku dát).</summary>
public sealed class SecretBox(IDataProtectionProvider provider)
{
    private readonly IDataProtector _p = provider.CreateProtector("StudySender.Secrets.v1");
    public string Protect(string plain) => string.IsNullOrEmpty(plain) ? "" : "enc:" + _p.Protect(plain);
    public string Unprotect(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return "";
        if (!stored.StartsWith("enc:")) return stored;
        try { return _p.Unprotect(stored[4..]); } catch { return ""; }
    }
}

/// <summary>Aktuálny certifikát HTTPS. Výmena za behu bez reštartu (Kestrel si ho pýta pri každom spojení).</summary>
public sealed class CertHolder
{
    public X509Certificate2? Current { get; private set; }
    public void Set(X509Certificate2? c) => Current = c;
}

public sealed class AppPaths(string dataDir)
{
    public string Data { get; } = dataDir;
    public string Certs => Path.Combine(Data, "certs");
    public string Trusted => Path.Combine(Data, "trusted");
    public string PendingKey => Path.Combine(Certs, "pending-csr.key");
    public string UiPfx => Path.Combine(Certs, "server-ui.pfx");
}

public sealed class AppCore(Db db, ConfigStore config, ParticipantStore participants, ParticipantService participantService, TrustStore trust,
    Notifier notifier, SecretBox secrets, CertHolder cert, AppPaths paths, JobRunner runner)
{
    public Db Db { get; } = db;
    public ConfigStore Config { get; } = config;
    public ParticipantStore Participants { get; } = participants;
    public ParticipantService ParticipantService { get; } = participantService;
    public TrustStore Trust { get; } = trust;
    public Notifier Notifier { get; } = notifier;
    public SecretBox Secrets { get; } = secrets;
    public CertHolder Cert { get; } = cert;
    public AppPaths Paths { get; } = paths;
    public JobRunner Runner { get; } = runner;

    /// <summary>Stiahne getae.xml z adresy inštancie a spracuje ho. Chyby sa zapíšu do behov synchronizácie.</summary>
    public async Task<SyncResult> SyncFromUrlAsync(ServiceInstance inst, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(inst.ListUrl)) return new SyncResult(false, false, 0, 0, 0, 0, "Adresa zoznamu nie je nastavená.");
        if (!Uri.TryCreate(inst.ListUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return ParticipantServiceFail(inst.Id, "Adresa zoznamu musí začínať http:// alebo https://.");
        try
        {
            using var http = Trust.CreateHttpClient(false);
            using var resp = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return ParticipantServiceFail(inst.Id, $"Server zoznamu vrátil HTTP {(int)resp.StatusCode}.");
            if (resp.Content.Headers.ContentLength is > 200_000_000) return ParticipantServiceFail(inst.Id, "Zoznam je neprimerane veľký.");
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            return ParticipantService.ApplyList(inst.Id, bytes);
        }
        catch (HttpRequestException ex) { return ParticipantServiceFail(inst.Id, "Zoznam sa nepodarilo stiahnuť: " + (ex.InnerException?.Message ?? ex.Message)); }
        catch (TaskCanceledException) { return ParticipantServiceFail(inst.Id, "Sťahovanie zoznamu vypršalo."); }
    }

    private SyncResult ParticipantServiceFail(int instance, string msg) => ParticipantService.RecordFailure(instance, msg);

    public async Task NotifyAsync(string kind, string subject, string body)
    {
        var s = Config.GetSetting<SmtpSettings>("smtp");
        var on = kind switch { "transfer-error" => s.OnTransferError, "transfer-ok" => s.OnTransferOk, "sync" => s.OnSyncFailure, "cert" => s.OnCertExpiring, _ => true };
        if (!s.Enabled || !on) return;
        var r = await Notifier.SendAsync("[Via.Imagia Teleradiology Gateway] " + subject, body);
        if (!r.Ok) Config.Audit("systém", "notifikácia-chyba", null, r.Message);
    }

    public void ReloadCertificate(CertSettings? explicitSettings = null)
    {
        var s = explicitSettings ?? Config.GetSetting<CertSettings>("cert");
        if (string.IsNullOrEmpty(s.Path) || !File.Exists(s.Path)) return;
        var (c, _) = CertTools.LoadPfx(File.ReadAllBytes(s.Path), Secrets.Unprotect(s.Password));
        if (c is not null) Cert.Set(c);
    }
}

/// <summary>Pravidelná aktualizácia zoznamov účastníkov podľa intervalu inštancie + denná kontrola platnosti certifikátu.</summary>
public sealed class Scheduler(AppCore app, ILogger<Scheduler> log) : BackgroundService
{
    private readonly Dictionary<int, DateTimeOffset> _last = new();
    private DateTimeOffset _certChecked = DateTimeOffset.MinValue;
    private string _lastCertWarn = "";

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                foreach (var inst in app.Config.Instances().Where(i => i.Active && i.ListIntervalMin > 0 && !string.IsNullOrWhiteSpace(i.ListUrl)))
                {
                    if (_last.TryGetValue(inst.Id, out var t) && DateTimeOffset.Now - t < TimeSpan.FromMinutes(inst.ListIntervalMin)) continue;
                    _last[inst.Id] = DateTimeOffset.Now;
                    var r = await app.SyncFromUrlAsync(inst, stop);
                    if (!r.Ok) await app.NotifyAsync("sync", $"Synchronizácia zlyhala: {inst.Name}", r.Message);
                }
                if (DateTimeOffset.Now - _certChecked > TimeSpan.FromHours(12)) { _certChecked = DateTimeOffset.Now; await CheckCertAsync(); }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogWarning("Plánovač: {Type}", ex.GetType().Name); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), stop); } catch (OperationCanceledException) { }
        }
    }

    private async Task CheckCertAsync()
    {
        if (app.Cert.Current is null) return;
        var info = CertTools.Info(app.Cert.Current);
        if (info.DaysLeft is < 0 or > 30) return;
        var key = info.Thumbprint + info.DaysLeft / 7;
        if (key == _lastCertWarn) return;
        _lastCertWarn = key;
        await app.NotifyAsync("cert", "Certifikát servera čoskoro vyprší", $"Certifikát {info.Subject} platí do {info.NotAfter:d.M.yyyy} (zostáva {info.DaysLeft} dní). Vymeňte ho v administrácii (Server).");
    }
}

public sealed class QueueWorker(AppCore app) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stop) => app.Runner.LoopAsync(stop);
}
