using System.Text;
using FellowOakDicom;
using FellowOakDicom.Network;
using FellowOakDicom.Network.Client;

namespace StudySender.Core.Dicom;

/// <summary>Štúdium nájdené v PACS. Mená pacientov sa používajú len na zobrazenie, nikdy sa nelogujú ani neukladajú.</summary>
public sealed record StudyInfo(string StudyUid, string PatientName, string PatientId, string BirthDate, string StudyDate,
    string Description, string Modalities, string Accession, int Instances);

/// <summary>[ZMENA 0.5.0 SÉRIE] Séria v štúdiu. Počet objektov môže byť 0, ak ho PACS v odpovedi neuvedie.</summary>
public sealed record SeriesInfo(string SeriesUid, int Number, string Modality, string Description, string BodyPart, int Instances);

public sealed record StudyQuery(string? PatientName, string? PatientId, string? DateFrom, string? DateTo, string? Modality, string? Accession, int Max = 200);

public sealed record DicomPeer(string Host, int Port, string CalledAe);

/// <summary>Sieťové operácie DICOM: C-ECHO, C-FIND, C-GET (záloha C-MOVE), C-STORE. DICOM dáta sa nikdy nemenia.</summary>
public static class DicomOps
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static IDicomClient Client(DicomPeer p, string callingAe, TimeSpan? timeout = null)
    {
        var c = DicomClientFactory.Create(p.Host, p.Port, false, callingAe, p.CalledAe);
        c.ServiceOptions.LogDimseDatasets = false;   // do logov žiadne údaje o pacientoch
        c.ServiceOptions.RequestTimeout = timeout ?? Timeout;
        c.ServiceOptions.LogDataPDUs = false;
        return c;
    }

    public static async Task<OpResult> EchoAsync(DicomPeer peer, string callingAe, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        // [ZMENA 0.5.12 ECHO] Výsledok vždy uvádza cieľ (host:port), Called a Calling AE a čas, aby sa dalo zistiť, prečo test zlyhal.
        var ctx = $"cieľ {peer.Host}:{peer.Port} · Called AE {peer.CalledAe} · Calling AE {callingAe}";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var client = Client(peer, callingAe, timeout);
            DicomStatus? status = null;
            await client.AddRequestAsync(new DicomCEchoRequest { OnResponseReceived = (_, r) => status = r.Status });
            await client.SendAsync(ct);
            return status == DicomStatus.Success
                ? OpResult.Success($"C-ECHO úspešný ({sw.ElapsedMilliseconds} ms) · {ctx}")
                : OpResult.Fail(status is null ? $"Cieľ neodpovedal na C-ECHO (asociácia bola nadviazaná, odpoveď neprišla) · {ctx}" : $"C-ECHO skončil so stavom {St(status)} · {ctx}");
        }
        catch (Exception ex) { return OpResult.Fail($"{Describe(ex)} · {ctx}"); }
    }

    public static async Task<(OpResult Result, List<StudyInfo> Studies)> FindStudiesAsync(DicomPeer peer, string callingAe, StudyQuery q, CancellationToken ct = default)
    {
        var list = new List<StudyInfo>();
        try
        {
            var req = new DicomCFindRequest(DicomQueryRetrieveLevel.Study);
            var ds = req.Dataset;
            ds.AddOrUpdate(DicomTag.PatientName, Wildcard(q.PatientName));
            ds.AddOrUpdate(DicomTag.PatientID, Wildcard(q.PatientId));
            ds.AddOrUpdate(DicomTag.AccessionNumber, Wildcard(q.Accession));
            ds.AddOrUpdate(DicomTag.StudyDate, DateRange(q.DateFrom, q.DateTo));
            ds.AddOrUpdate(DicomTag.ModalitiesInStudy, string.IsNullOrWhiteSpace(q.Modality) ? "" : q.Modality.Trim());
            ds.AddOrUpdate(DicomTag.PatientBirthDate, "");
            ds.AddOrUpdate(DicomTag.StudyDescription, "");
            ds.AddOrUpdate(DicomTag.StudyInstanceUID, "");
            ds.AddOrUpdate(DicomTag.NumberOfStudyRelatedInstances, "");
            var cancel = false;
            DicomStatus? finalStatus = null;
            req.OnResponseReceived = (_, r) =>
            {
                // [ZMENA 0.5.7 HĽADANIE] Záverečný stav z PACS sa kontroloval len nepriamo – chyba PACS (napr. nepodporovaný kľúč) sa javila ako "0 štúdií".
                if (r.Status.State != DicomState.Pending) finalStatus = r.Status;
                if (r.Status.State != DicomState.Pending || r.Dataset is null || cancel) return;
                var d = r.Dataset;
                list.Add(new StudyInfo(d.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, ""), d.GetSingleValueOrDefault(DicomTag.PatientName, ""),
                    d.GetSingleValueOrDefault(DicomTag.PatientID, ""), d.GetSingleValueOrDefault(DicomTag.PatientBirthDate, ""),
                    d.GetSingleValueOrDefault(DicomTag.StudyDate, ""), d.GetSingleValueOrDefault(DicomTag.StudyDescription, ""),
                    string.Join("/", d.GetValues<string>(DicomTag.ModalitiesInStudy)), d.GetSingleValueOrDefault(DicomTag.AccessionNumber, ""),
                    d.GetSingleValueOrDefault(DicomTag.NumberOfStudyRelatedInstances, 0)));
                if (list.Count >= q.Max) cancel = true;
            };
            var client = Client(peer, callingAe);
            await client.AddRequestAsync(req);
            await client.SendAsync(ct);
            if (finalStatus is not null && finalStatus != DicomStatus.Success && finalStatus != DicomStatus.Cancel)
                return (OpResult.Fail($"PACS odmietol vyhľadávanie (stav {finalStatus.Code:X4}: {finalStatus.Description}). Skontrolujte, či je AE titul tejto služby zaregistrovaný v PACS a či PACS podporuje hľadanie na úrovni štúdií."), list);
            var found = list.Where(s => s.StudyUid.Length > 0).ToList();
            return (OpResult.Success($"Nájdených štúdií: {found.Count}" + (found.Count == 0 ? " (PACS odpovedal bez výsledkov)" : "")), found);
        }
        catch (Exception ex) { return (OpResult.Fail(Describe(ex)), list); }
    }

    /// <summary>Zoznam sérií jedného štúdia (C-FIND na úrovni SERIES).</summary>
    public static async Task<(OpResult Result, List<SeriesInfo> Series)> FindSeriesAsync(DicomPeer peer, string callingAe, string studyUid, CancellationToken ct = default)
    {
        var list = new List<SeriesInfo>();
        try
        {
            var req = new DicomCFindRequest(DicomQueryRetrieveLevel.Series);
            var ds = req.Dataset;
            ds.AddOrUpdate(DicomTag.StudyInstanceUID, studyUid);
            ds.AddOrUpdate(DicomTag.SeriesInstanceUID, "");
            ds.AddOrUpdate(DicomTag.SeriesNumber, "");
            ds.AddOrUpdate(DicomTag.Modality, "");
            ds.AddOrUpdate(DicomTag.SeriesDescription, "");
            ds.AddOrUpdate(DicomTag.BodyPartExamined, "");
            ds.AddOrUpdate(DicomTag.NumberOfSeriesRelatedInstances, "");
            DicomStatus? finalStatus = null;
            req.OnResponseReceived = (_, r) =>
            {
                // [ZMENA 0.5.13 SÉRIE] Stav Pending s varovaním (FF01) sa predtým zahadzoval, preto zdroj "nevrátil žiadne série". Kontroluje sa DicomState, nie rovnosť so Pending.
                if (r.Status.State != DicomState.Pending) finalStatus = r.Status;
                if (r.Status.State != DicomState.Pending || r.Dataset is null) return;
                var d = r.Dataset;
                list.Add(new SeriesInfo(d.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, ""), d.GetSingleValueOrDefault(DicomTag.SeriesNumber, 0),
                    d.GetSingleValueOrDefault(DicomTag.Modality, ""), d.GetSingleValueOrDefault(DicomTag.SeriesDescription, ""),
                    d.GetSingleValueOrDefault(DicomTag.BodyPartExamined, ""), d.GetSingleValueOrDefault(DicomTag.NumberOfSeriesRelatedInstances, 0)));
            };
            var client = Client(peer, callingAe);
            await client.AddRequestAsync(req);
            await client.SendAsync(ct);
            if (finalStatus is not null && finalStatus != DicomStatus.Success && finalStatus != DicomStatus.Cancel)
                return (OpResult.Fail($"PACS odmietol vyhľadávanie sérií (stav {finalStatus.Code:X4}: {finalStatus.Description})."), list);
            var rows = list.Where(x => x.SeriesUid.Length > 0).OrderBy(x => x.Number).ThenBy(x => x.SeriesUid, StringComparer.Ordinal).ToList();
            return (OpResult.Success($"Nájdených sérií: {rows.Count}"), rows);
        }
        catch (Exception ex) { return (OpResult.Fail(Describe(ex)), list); }
    }

    /// <summary>
    /// Stiahne štúdium do <paramref name="folder"/> cez C-GET. Ak je zadaný <paramref name="seriesUids"/>, stiahnu sa len tieto série
    /// (jeden C-GET na sériu). Vráti počet uložených objektov.
    /// </summary>
    public static async Task<(OpResult Result, int Count)> GetStudyAsync(DicomPeer peer, string callingAe, string studyUid, string folder,
        IReadOnlyList<string>? seriesUids = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var count = 0;
        try
        {
            var client = Client(peer, callingAe);
            client.AdditionalPresentationContexts.AddRange(StoragePresentationContexts());
            client.OnCStoreRequest = async req =>
            {
                var sop = req.SOPInstanceUID.UID;
                await req.File.SaveAsync(Path.Combine(folder, Safe(sop) + ".dcm"));
                Interlocked.Increment(ref count);
                return new DicomCStoreResponse(req, DicomStatus.Success);
            };
            DicomStatus? bad = null;
            void Final(DicomCGetResponse r)
            {
                if (r.Status == DicomStatus.Pending) return;
                if (r.Status != DicomStatus.Success && r.Status.State != DicomState.Warning) bad ??= r.Status;
            }
            if (seriesUids is { Count: > 0 })
                foreach (var se in seriesUids) await client.AddRequestAsync(new DicomCGetRequest(studyUid, se) { OnResponseReceived = (_, r) => Final(r) });
            else await client.AddRequestAsync(new DicomCGetRequest(studyUid) { OnResponseReceived = (_, r) => Final(r) });
            await client.SendAsync(ct);
            if (count > 0 && bad is null) return (OpResult.Success($"Stiahnutých objektov: {count}"), count);
            return (OpResult.Fail(count == 0 ? "C-GET nevrátil žiadne objekty." : $"C-GET skončil so stavom {St(bad)}."), count);
        }
        catch (Exception ex) { return (OpResult.Fail(Describe(ex)), count); }
    }

    /// <summary>Záloha: C-MOVE na náš AE. Objekty príjme <see cref="CacheScp"/> do priečinka podľa Study UID.</summary>
    public static async Task<OpResult> MoveStudyAsync(DicomPeer peer, string callingAe, string destinationAe, string studyUid,
        IReadOnlyList<string>? seriesUids = null, CancellationToken ct = default)
    {
        try
        {
            var client = Client(peer, callingAe);
            DicomStatus? bad = null; var answered = 0;
            void Final(DicomCMoveResponse r)
            {
                if (r.Status == DicomStatus.Pending) return;
                answered++;
                if (r.Status != DicomStatus.Success && r.Status.State != DicomState.Warning) bad ??= r.Status;
            }
            if (seriesUids is { Count: > 0 })
                foreach (var se in seriesUids) await client.AddRequestAsync(new DicomCMoveRequest(destinationAe, studyUid, se) { OnResponseReceived = (_, r) => Final(r) });
            else await client.AddRequestAsync(new DicomCMoveRequest(destinationAe, studyUid) { OnResponseReceived = (_, r) => Final(r) });
            await client.SendAsync(ct);
            return bad is null && answered > 0 ? OpResult.Success("C-MOVE dokončený.") : OpResult.Fail($"C-MOVE skončil so stavom {St(bad)}.");
        }
        catch (Exception ex) { return OpResult.Fail(Describe(ex)); }
    }

    /// <summary>Odošle súbory na router po dávkach (predvolene 200). Súbory sa neupravujú. Vráti počet úspešne odoslaných.</summary>
    public static async Task<(OpResult Result, int Sent)> StoreFilesAsync(DicomPeer peer, string callingAe, IReadOnlyList<string> files, int batch,
        Action<int>? progress = null, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var sent = 0;
        try
        {
            foreach (var chunk in files.Chunk(Math.Max(1, batch)))
            {
                var failed = 0; var answered = 0;
                string? firstError = null;
                using var linger = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var client = Client(peer, callingAe, timeout);
                foreach (var f in chunk)
                {
                    var req = new DicomCStoreRequest(f);
                    req.OnResponseReceived = (_, r) =>
                    {
                        if (r.Status == DicomStatus.Success || r.Status.State == DicomState.Warning) Interlocked.Increment(ref sent);
                        else { Interlocked.Increment(ref failed); firstError ??= St(r.Status); }
                        // Ochrana pred visením: všetky odpovede prišli, router do 10 s neuvoľní spojenie → ukončiť ako úspech.
                        if (Interlocked.Increment(ref answered) == chunk.Length) linger.CancelAfter(TimeSpan.FromSeconds(10));
                    };
                    await client.AddRequestAsync(req);
                }
                try { await client.SendAsync(linger.Token); }
                catch (OperationCanceledException) when (answered == chunk.Length && !ct.IsCancellationRequested) { }
                progress?.Invoke(sent);
                if (failed > 0) return (OpResult.Fail($"Príjemca odmietol {failed} objektov (stav {firstError})."), sent);
            }
            return sent == files.Count ? (OpResult.Success($"Odoslaných objektov: {sent}"), sent) : (OpResult.Fail($"Odoslaných len {sent} z {files.Count} objektov."), sent);
        }
        catch (Exception ex) { return (OpResult.Fail(Describe(ex)), sent); }
    }

    // ---------- [ZMENA 0.8.0 NÁHĽAD] objekty série a stiahnutie jedného objektu pre náhľad ----------

    public sealed record InstanceRef(string SopUid, int Number);

    /// <summary>Zoznam objektov jednej série (C-FIND na úrovni IMAGE), zoradený podľa čísla obrazu.</summary>
    public static async Task<(OpResult Result, List<InstanceRef> Items)> FindInstancesAsync(DicomPeer peer, string callingAe, string studyUid, string seriesUid, CancellationToken ct = default)
    {
        var list = new List<InstanceRef>();
        try
        {
            var req = new DicomCFindRequest(DicomQueryRetrieveLevel.Image);
            var ds = req.Dataset;
            ds.AddOrUpdate(DicomTag.StudyInstanceUID, studyUid);
            ds.AddOrUpdate(DicomTag.SeriesInstanceUID, seriesUid);
            ds.AddOrUpdate(DicomTag.SOPInstanceUID, "");
            ds.AddOrUpdate(DicomTag.InstanceNumber, "");
            DicomStatus? finalStatus = null;
            req.OnResponseReceived = (_, r) =>
            {
                if (r.Status.State != DicomState.Pending) finalStatus = r.Status;
                if (r.Status.State != DicomState.Pending || r.Dataset is null) return;
                var d = r.Dataset;
                list.Add(new InstanceRef(d.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, ""), d.GetSingleValueOrDefault(DicomTag.InstanceNumber, 0)));
            };
            var client = Client(peer, callingAe);
            await client.AddRequestAsync(req);
            await client.SendAsync(ct);
            if (finalStatus is not null && finalStatus != DicomStatus.Success && finalStatus != DicomStatus.Cancel)
                return (OpResult.Fail($"PACS odmietol vyhľadávanie objektov (stav {finalStatus.Code:X4}: {finalStatus.Description})."), list);
            var rows = list.Where(x => x.SopUid.Length > 0).OrderBy(x => x.Number).ThenBy(x => x.SopUid, StringComparer.Ordinal).ToList();
            return (OpResult.Success($"Objektov: {rows.Count}"), rows);
        }
        catch (Exception ex) { return (OpResult.Fail(Describe(ex)), list); }
    }

    /// <summary>Stiahne jeden objekt (C-GET na úrovni IMAGE) do súboru <paramref name="file"/> – len pre náhľad, nič sa neodosiela.</summary>
    public static async Task<OpResult> GetInstanceAsync(DicomPeer peer, string callingAe, string studyUid, string seriesUid, string sopUid, string file, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var got = false;
        try
        {
            var client = Client(peer, callingAe);
            client.AdditionalPresentationContexts.AddRange(StoragePresentationContexts());
            client.OnCStoreRequest = async req =>
            {
                await req.File.SaveAsync(file);
                got = true;
                return new DicomCStoreResponse(req, DicomStatus.Success);
            };
            DicomStatus? bad = null;
            await client.AddRequestAsync(new DicomCGetRequest(studyUid, seriesUid, sopUid)
            {
                OnResponseReceived = (_, r) => { if (r.Status.State != DicomState.Pending && r.Status != DicomStatus.Success && r.Status.State != DicomState.Warning) bad ??= r.Status; }
            });
            await client.SendAsync(ct);
            return got ? OpResult.Success("OK") : OpResult.Fail(bad is null ? "PACS nevrátil objekt." : $"C-GET skončil so stavom {St(bad)}.");
        }
        catch (Exception ex) { return OpResult.Fail(Describe(ex)); }
    }

    // ---------- pomocné ----------

    // [ZMENA 0.8.0 SR/DOC] Okrem obrazov sa pri C-GET navrhujú aj SR (vrátane KO), PDF dokumenty, presentation state a waveform, inak by PACS tieto objekty
    // neposlal (a štúdium by sa odoslalo neúplné). Spolu ~82 kontextov, limit asociácie je 128.
    private static IEnumerable<DicomPresentationContext> StoragePresentationContexts() =>
        new[] { DicomStorageCategory.Image, DicomStorageCategory.StructuredReport, DicomStorageCategory.Document, DicomStorageCategory.PresentationState, DicomStorageCategory.Waveform }
        .SelectMany(cat => DicomPresentationContext.GetScpRolePresentationContextsFromStorageUids(cat, DicomTransferSyntax.ExplicitVRLittleEndian,
            DicomTransferSyntax.ImplicitVRLittleEndian, DicomTransferSyntax.ExplicitVRBigEndian, DicomTransferSyntax.JPEGLSLossless, DicomTransferSyntax.JPEG2000Lossless,
            DicomTransferSyntax.JPEGProcess14SV1, DicomTransferSyntax.RLELossless, DicomTransferSyntax.JPEGProcess1, DicomTransferSyntax.JPEG2000Lossy, DicomTransferSyntax.DeflatedExplicitVRLittleEndian));

    private static string Wildcard(string? s) => string.IsNullOrWhiteSpace(s) ? "" : s.Trim().Contains('*') ? s.Trim() : s.Trim() + "*";

    private static string DateRange(string? from, string? to)
    {
        static string D(string? s) => (s ?? "").Replace("-", "").Trim();
        var f = D(from); var t = D(to);
        if (f == "" && t == "") return "";
        return f == t ? f : $"{f}-{t}";
    }

    private static string St(DicomStatus? s) => s is null ? "bez odpovede" : s.Code.ToString("X4");

    public static string Safe(string s) => new(s.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_').ToArray());

    private static string RejectText(DicomAssociationRejectedException r) => r.RejectReason switch
    {
        DicomRejectReason.CalledAENotRecognized => "cieľ nepozná Called AE (skontrolujte testovací AE alebo AE príjemcu)",
        DicomRejectReason.CallingAENotRecognized => "cieľ nepozná Calling AE tejto služby (povoľte ho na cieli)",
        DicomRejectReason.ApplicationContextNotSupported => "nepodporovaný aplikačný kontext",
        DicomRejectReason.ProtocolVersionNotSupported => "nepodporovaná verzia protokolu",
        DicomRejectReason.NoReasonGiven => "cieľ spojenie odmietol bez udania dôvodu",
        _ => r.RejectReason.ToString(),
    };

    /// <summary>Slovenský text chyby bez únikov citlivých údajov.</summary>
    public static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "Operácia bola zrušená.",
        DicomAssociationRejectedException r => $"Asociácia odmietnutá: {RejectText(r)}",
        DicomAssociationAbortedException => "Spojenie bolo prerušené druhou stranou.",
        DicomNetworkException n => "Sieťová chyba: " + n.Message,
        System.Net.Sockets.SocketException s => "Spojenie zlyhalo: " + s.Message,
        _ => ex.InnerException is not null ? Describe(ex.InnerException) : "Chyba: " + ex.Message,
    };
}

/// <summary>Jednoduchý SCP, ktorý prijíma C-STORE (pre C-MOVE zálohu) a C-ECHO. Súbory ukladá do cache/{StudyUID}/.</summary>
public sealed class CacheScp : DicomService, IDicomServiceProvider, IDicomCStoreProvider, IDicomCEchoProvider
{
    public static string CacheRoot { get; set; } = Path.Combine(Path.GetTempPath(), "StudySenderCache");

    public CacheScp(INetworkStream stream, Encoding fallbackEncoding, Microsoft.Extensions.Logging.ILogger log, DicomServiceDependencies deps)
        : base(stream, fallbackEncoding, log, deps) { }

    public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        foreach (var pc in association.PresentationContexts)
        {
            if (pc.AbstractSyntax == DicomUID.Verification || pc.AbstractSyntax.StorageCategory != DicomStorageCategory.None)
                pc.AcceptTransferSyntaxes(pc.GetTransferSyntaxes().ToArray());
            else pc.SetResult(DicomPresentationContextResult.RejectAbstractSyntaxNotSupported);
        }
        return SendAssociationAcceptAsync(association);
    }

    public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
    public void OnConnectionClosed(Exception? exception) { }
    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest request) => Task.FromResult(new DicomCEchoResponse(request, DicomStatus.Success));

    public async Task<DicomCStoreResponse> OnCStoreRequestAsync(DicomCStoreRequest request)
    {
        var study = DicomOps.Safe(request.Dataset.GetSingleValueOrDefault(DicomTag.StudyInstanceUID, "unknown"));
        var dir = Path.Combine(CacheRoot, study);
        Directory.CreateDirectory(dir);
        await request.File.SaveAsync(Path.Combine(dir, DicomOps.Safe(request.SOPInstanceUID.UID) + ".dcm"));
        return new DicomCStoreResponse(request, DicomStatus.Success);
    }

    public Task OnCStoreRequestExceptionAsync(string tempFileName, Exception e) => Task.CompletedTask;
}
