using System.Text.Json.Serialization;
using StudySender.Core.Config;
using StudySender.Core.Dicom;
using StudySender.Core.Storage;

namespace StudySender.Core.Transfer;

public sealed class GeneralSettings
{
    public string LocalAe { get; set; } = "STUDYSENDER";
    public string CacheDir { get; set; } = "";
    /// <summary>Port lokálneho SCP pre C-MOVE zálohu. 0 = záloha vypnutá.</summary>
    public int MoveScpPort { get; set; } = 0;
    public int StoreBatch { get; set; } = 200;
    [JsonIgnore] public string EffectiveAe => string.IsNullOrWhiteSpace(LocalAe) ? "STUDYSENDER" : LocalAe.Trim();
}

public sealed record TransferOutcome(bool Ok, string Message, int Total, int Sent);

/// <summary>
/// Prenos jednej štúdie: zdrojový PACS → cache (C-GET, záloha C-MOVE) → router (C-STORE po dávkach) → zmazanie cache.
/// V správach a denníku nie sú žiadne údaje o pacientoch, iba AE, názov služby a počty objektov.
/// </summary>
public sealed class TransferEngine(ConfigStore config, ParticipantStore participants)
{
    public async Task<TransferOutcome> RunAsync(JobRow job, Action<string, int, int, string> report, CancellationToken ct)
    {
        var pacs = config.PacsById(job.PacsId);
        var inst = config.InstanceById(job.InstanceId);
        if (pacs is null || inst is null) return Fail("Zdroj alebo služba už neexistuje.");
        // [ZMENA 0.8.0 AI] Cieľ AI je pevný DICOM uzol (adresa, port a AE title v nastavení služby); príjemca sa nehľadá v zozname účastníkov.
        var isAi = inst.Kind == ServiceKind.Ai;
        Participant? recipient = null;
        (string Host, int Port) endpoint;
        string calledAe;
        if (isAi)
        {
            if (!inst.Active) return Fail($"Cieľ AI {inst.Name} je vypnutý.");
            if (string.IsNullOrWhiteSpace(inst.RouterHost) || inst.RouterPort is null || string.IsNullOrWhiteSpace(inst.TestAe)) return Fail("Cieľ AI nemá úplnú adresu (adresa, port, AE title).");
            endpoint = (inst.RouterHost!.Trim(), inst.RouterPort.Value); calledAe = inst.TestAe.Trim();
        }
        else
        {
            recipient = participants.Get(inst.Id, job.RecipientAe);
            if (recipient is null) return Fail($"Príjemca {job.RecipientAe} nie je v zozname.");
            if (!recipient.Active || !recipient.Accept) return Fail($"Príjemca {job.RecipientAe} neprijíma štúdie.");
            var addr = AddressResolver.Resolve(recipient, new InstanceNetwork(inst.Mode, inst.RouterHost, inst.RouterPort));
            if (!addr.Ok) return Fail(addr.Error!);
            endpoint = (addr.Endpoint!.Host, addr.Endpoint.Port); calledAe = recipient.Ae;
        }

        var general = config.GetSetting<GeneralSettings>("general");
        var ae = string.IsNullOrWhiteSpace(inst.CallingAe) ? general.EffectiveAe : inst.CallingAe.Trim();
        var cacheRoot = string.IsNullOrWhiteSpace(general.CacheDir) ? Path.Combine(Path.GetTempPath(), "StudySenderCache") : general.CacheDir;
        var dir = Path.Combine(cacheRoot, $"job-{job.Id}");
        var series = job.Series is { Count: > 0 } ? job.Series : null;   // null = celé štúdium
        var what = series is null ? "" : $" ({series.Count} {(series.Count == 1 ? "séria" : series.Count < 5 ? "série" : "sérií")})";
        var source = new DicomPeer(pacs.Host, pacs.Port, pacs.Ae);
        var target = new DicomPeer(endpoint.Host, endpoint.Port, calledAe);

        try
        {
            report("Prebieha", 0, 0, $"Sťahujem zo zdroja {pacs.Name}{what}");
            var (get, count) = await DicomOps.GetStudyAsync(source, general.EffectiveAe, job.StudyUid, dir, series, ct);
            if (!get.Ok || count == 0)
            {
                if (general.MoveScpPort > 0)
                {
                    report("Prebieha", 0, 0, "C-GET zlyhal, skúšam C-MOVE");
                    var studyDir = Path.Combine(cacheRoot, DicomOps.Safe(job.StudyUid));
                    var mv = await DicomOps.MoveStudyAsync(source, general.EffectiveAe, general.EffectiveAe, job.StudyUid, series, ct);
                    if (!mv.Ok) return Fail($"Sťahovanie zlyhalo. C-GET: {get.Message} C-MOVE: {mv.Message}");
                    if (Directory.Exists(studyDir)) { Directory.CreateDirectory(dir); foreach (var f in Directory.GetFiles(studyDir)) File.Move(f, Path.Combine(dir, Path.GetFileName(f)), true); Directory.Delete(studyDir, true); }
                }
                else return Fail($"Sťahovanie zo zdroja zlyhalo. {get.Message}");
            }

            var files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.dcm") : [];
            if (files.Length == 0) return Fail("Zo zdroja neprišli žiadne objekty.");

            report("Prebieha", files.Length, 0, $"Odosielam cez {target.Host}:{target.Port} (Calling AE {ae}, Called AE {target.CalledAe})");
            var (store, sent) = await DicomOps.StoreFilesAsync(new DicomPeer(target.Host, target.Port, target.CalledAe), ae, files, general.StoreBatch,
                n => report("Prebieha", files.Length, n, $"C-STORE → {target.CalledAe}: {n}/{files.Length}"), ct, isAi ? TimeSpan.FromSeconds(inst.TimeoutSec) : null);
            if (!store.Ok) return new TransferOutcome(false, $"C-STORE {target.CalledAe}: {store.Message}", files.Length, sent);

            return new TransferOutcome(true, $"Odoslané: {sent} objektov{what} príjemcovi {target.CalledAe}", files.Length, sent);
        }
        catch (OperationCanceledException) { return Fail("Prenos bol zrušený."); }
        catch (Exception ex) { return Fail(DicomOps.Describe(ex)); }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* cache sa upratuje aj pri ďalšom štarte */ }
        }

        static TransferOutcome Fail(string m) => new(false, m, 0, 0);
    }
}
