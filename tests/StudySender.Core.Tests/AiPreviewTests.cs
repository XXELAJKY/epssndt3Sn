using System.Net;
using System.Net.Sockets;
using FellowOakDicom;
using FellowOakDicom.Network;
using StudySender.Core;
using StudySender.Core.Config;
using StudySender.Core.Dicom;
using StudySender.Core.Preview;
using StudySender.Core.Storage;
using StudySender.Core.Transfer;

namespace StudySender.Core.Tests;

/// <summary>[ZMENA 0.8.0 AI/NÁHĽAD] Cieľ AI (model, oprávnenia, prenos) a náhľad (obraz, PDF, SR).</summary>
[Collection("dicom")]
public class AiPreviewTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss-ai-" + Guid.NewGuid().ToString("N"));
    public AiPreviewTests() { Directory.CreateDirectory(_tmp); CacheScp.CacheRoot = Path.Combine(_tmp, "router"); }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }
    private static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    private static ServiceInstance Ai(string name = "AI cieľ 1", string host = "192.0.2.40", int port = 104, string ae = "AI1", bool active = true) =>
        new(0, ServiceKind.Ai, name, "", host, port, AddressMode.Fixed, null, 0, active, ae, 60, true);

    [Fact]
    public void AiTarget_Validation_RequiresAddressPortAndAe()
    {
        using var db = new Db(":memory:"); var cfg = new ConfigStore(db);
        Assert.False(cfg.SaveInstance(Ai(host: "")).Ok);
        Assert.False(cfg.SaveInstance(Ai(ae: "")).Ok);
        Assert.False(cfg.SaveInstance(Ai() with { TimeoutSec = 1 }).Ok);
        Assert.False(cfg.SaveInstance(Ai() with { RouterPort = null }).Ok);
        Assert.True(cfg.SaveInstance(Ai()).Ok);
        var saved = cfg.Instances().Single();
        Assert.Equal(ServiceKind.Ai, saved.Kind); Assert.Equal(AddressMode.Fixed, saved.Mode); Assert.True(saved.Confirm); Assert.Equal(60, saved.TimeoutSec);
    }

    [Fact]
    public void AiPermission_ByRole_UserOverride_AndGlobalSwitch()
    {
        using var db = new Db(":memory:"); var cfg = new ConfigStore(db);
        cfg.SaveUser(new AppUser(0, "lab", "Lab", Roles.Technician, "local", true, null), "dlheheslo123");
        cfg.SaveUser(new AppUser(0, "rec", "Rec", Roles.Reception, "local", true, null), "dlheheslo123");
        cfg.SaveUser(new AppUser(0, "adm", "Adm", Roles.Admin, "local", true, null), "dlheheslo123");
        var lab = cfg.UserByName("lab")!; var rec = cfg.UserByName("rec")!; var adm = cfg.UserByName("adm")!;
        Assert.True(cfg.CanAi(lab)); Assert.True(cfg.CanAi(rec)); Assert.True(cfg.CanPreview(rec));   // predvolene všetky odosielateľské roly

        var f = cfg.Features(); f.RoleAi[Roles.Reception] = false; Assert.True(cfg.SaveFeatures(f).Ok);
        Assert.False(cfg.CanAi(cfg.UserByName("rec")!)); Assert.True(cfg.CanAi(lab));
        // výnimka pri používateľovi má prednosť pred rolou
        cfg.SaveUser(rec with { AiPerm = true }, null);
        Assert.True(cfg.CanAi(cfg.UserByName("rec")!));
        cfg.SaveUser(lab with { AiPerm = false }, null);
        Assert.False(cfg.CanAi(cfg.UserByName("lab")!));
        // globálny vypínač vypne všetkým vrátane správcu
        f = cfg.Features(); f.AiEnabled = false; f.PreviewEnabled = false; cfg.SaveFeatures(f);
        Assert.False(cfg.CanAi(adm)); Assert.False(cfg.CanPreview(adm));
        Assert.False(cfg.SaveFeatures(new FeatureSettings { PreviewConcurrency = 99 }).Ok);
    }

    [Fact]
    public void AiAccess_IsSeparateFromRegularServices()
    {
        using var db = new Db(":memory:"); var cfg = new ConfigStore(db);
        cfg.SaveUser(new AppUser(0, "dr", "Dr", Roles.Doctor, "local", true, null), "dlheheslo123");
        cfg.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", 104, "PACS1", true));
        cfg.SaveInstance(new ServiceInstance(0, ServiceKind.Epacs, "ePACS", "", "127.0.0.1", 2380, AddressMode.Fixed, null, 0, true));
        cfg.SaveInstance(Ai());
        var dr = cfg.UserByName("dr")!; var p = cfg.Pacs()[0]; var ep = cfg.Instances().First(i => i.Kind == ServiceKind.Epacs); var ai = cfg.Instances().First(i => i.Kind == ServiceKind.Ai);
        cfg.SetAccess(dr.Id, [new AccessPair(p.Id, ep.Id), new AccessPair(p.Id, ai.Id)]);
        Assert.True(cfg.HasAccess(dr, p.Id, ep.Id)); Assert.False(cfg.HasAccess(dr, p.Id, ai.Id));      // AI sa neodosiela cez bežnú cestu
        Assert.True(cfg.HasAiAccess(dr, p.Id, ai.Id)); Assert.False(cfg.HasAiAccess(dr, p.Id, ep.Id));
        cfg.SaveInstance(ai with { Active = false });
        Assert.False(cfg.HasAiAccess(dr, p.Id, ai.Id));                                                  // vypnutý cieľ
    }

    [Fact]
    public async Task AiJob_FromPacs_ToAiTarget_ThroughQueue_WithAiAudit()
    {
        var pacsPort = FreePort(); var aiPort = FreePort();
        var study = DicomUID.Generate().UID;
        TestPacsScp.Objects.Clear();
        for (var i = 0; i < 3; i++) TestPacsScp.Objects.Add(Image(study, DicomUID.Generate().UID, 4, 4, 8));
        using var pacsSrv = DicomServerFactory.Create<TestPacsScp>(pacsPort);
        using var aiSrv = DicomServerFactory.Create<CacheScp>(aiPort);
        using var db = new Db(":memory:"); var cfg = new ConfigStore(db); using var pstore = ParticipantStore.Open(":memory:");
        cfg.SetSetting("general", new GeneralSettings { CacheDir = Path.Combine(_tmp, "cache"), StoreBatch = 2 });
        cfg.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", pacsPort, "PACS1", true));
        cfg.SaveInstance(Ai(host: "127.0.0.1", port: aiPort, ae: "AI1"));
        var pacs = cfg.Pacs()[0]; var inst = cfg.Instances()[0];
        var finished = new TaskCompletionSource<TransferOutcome>();
        var runner = new JobRunner(cfg, new TransferEngine(cfg, pstore), (_, o) => { finished.TrySetResult(o); return Task.CompletedTask; });
        using var stop = new CancellationTokenSource(); var loop = runner.LoopAsync(stop.Token);
        cfg.EnqueueJob("tester", pacs.Id, inst.Id, inst.TestAe, study); runner.Wake();
        var outcome = await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        stop.Cancel(); await loop;
        Assert.True(outcome.Ok, outcome.Message); Assert.Equal(3, outcome.Sent);
        Assert.Contains(cfg.AuditRows(null, null), r => r.Action == "odoslanie-ai");
        Assert.DoesNotContain(cfg.AuditRows(null, null), r => r.Action == "odoslanie");
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_tmp, "router"), "*.dcm", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task AiEcho_ReportsTarget_AndFailsForClosedPort()
    {
        var port = FreePort();
        using var srv = DicomServerFactory.Create<CacheScp>(port);
        var ok = await DicomOps.EchoAsync(new DicomPeer("127.0.0.1", port, "AI1"), "STUDYSENDER", default, TimeSpan.FromSeconds(10));
        Assert.True(ok.Ok, ok.Message); Assert.Contains("Called AE AI1", ok.Message);
        var bad = await DicomOps.EchoAsync(new DicomPeer("127.0.0.1", FreePort(), "AI1"), "STUDYSENDER", default, TimeSpan.FromSeconds(5));
        Assert.False(bad.Ok);
    }

    // ---------- náhľad ----------

    private static DicomDataset Image(string study, string series, int w, int h, int bits, bool signed = false)
    {
        var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() }, { DicomTag.StudyInstanceUID, study },
            { DicomTag.SeriesInstanceUID, series }, { DicomTag.PatientName, "TEST^PACIENT" }, { DicomTag.PatientID, "X1" }, { DicomTag.Modality, "OT" },
            { DicomTag.Rows, (ushort)h }, { DicomTag.Columns, (ushort)w }, { DicomTag.BitsAllocated, (ushort)bits }, { DicomTag.BitsStored, (ushort)bits }, { DicomTag.HighBit, (ushort)(bits - 1) },
            { DicomTag.SamplesPerPixel, (ushort)1 }, { DicomTag.PixelRepresentation, (ushort)(signed ? 1 : 0) }, { DicomTag.PhotometricInterpretation, "MONOCHROME2" } };
        var px = new byte[w * h * bits / 8];
        for (var i = 0; i < px.Length; i++) px[i] = (byte)(i * 7);
        ds.AddOrUpdate(new DicomOtherByte(DicomTag.PixelData, px));
        return ds;
    }

    private string Save(DicomDataset ds) { var f = Path.Combine(_tmp, Guid.NewGuid().ToString("N") + ".dcm"); new DicomFile(ds).Save(f); return f; }

    [Fact]
    public void Render_Mono8_And_Mono16Signed_ProduceValidPng_AndScale()
    {
        using var db = new Db(":memory:"); var svc = new PreviewService(new ConfigStore(db));
        var r8 = svc.Render(Save(Image("1.2", "1.2.3", 16, 8, 8)), 512, null, null, 0);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, r8.Png.Take(4).ToArray()); Assert.Equal(16, r8.Width); Assert.Equal(1, r8.Frames);
        var ds16 = Image("1.2", "1.2.3", 8, 8, 16, signed: true); ds16.AddOrUpdate(DicomTag.RescaleSlope, "1"); ds16.AddOrUpdate(DicomTag.RescaleIntercept, "-1024");
        var r16 = svc.Render(Save(ds16), 4, 40, 400, 0);       // zmenšenie na 4 px a ručné okno
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, r16.Png.Take(4).ToArray()); Assert.Equal(40, r16.Wc); Assert.Equal(400, r16.Ww);
    }

    [Fact]
    public void Classify_LargeImage_Over64kB_IsStillImage()   // [ZMENA 0.8.0] regresia: SkipLargeTags vyhadzoval PixelData
    {
        var f = Save(Image("1.2", "1.2.3", 256, 256, 16));
        Assert.Equal(PreviewKind.Image, PreviewService.Classify(f));
    }

    [Fact]
    public void Pdf_IsExtracted_AndInvalidOrWrongTypeRejected()
    {
        var pdf = System.Text.Encoding.ASCII.GetBytes("%PDF-1.4\n1 0 obj<<>>endobj\n%%EOF\n");   // nepárna dĺžka? doplní sa bajt 0
        var data = pdf.Length % 2 == 1 ? pdf.Append((byte)0).ToArray() : pdf;
        var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.EncapsulatedPDFStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() }, { DicomTag.StudyInstanceUID, "1.2" }, { DicomTag.SeriesInstanceUID, "1.2.9" }, { DicomTag.Modality, "DOC" } };
        ds.AddOrUpdate(new DicomOtherByte(DicomTag.EncapsulatedDocument, data));
        var f = Save(ds);
        Assert.Equal(PreviewKind.Pdf, PreviewService.Classify(f));
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(PreviewService.ReadPdf(f)));
        var bad = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.EncapsulatedPDFStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() } };
        bad.AddOrUpdate(new DicomOtherByte(DicomTag.EncapsulatedDocument, new byte[] { 1, 2, 3, 4 }));
        Assert.Throws<PreviewUnavailableException>(() => PreviewService.ReadPdf(Save(bad)));
        Assert.Throws<PreviewUnavailableException>(() => PreviewService.ReadPdf(Save(Image("1.2", "1.2.3", 4, 4, 8))));
    }

    [Fact]
    public void Sr_IsConvertedToReadableTree()
    {
        DicomDataset Code(string meaning) => new() { { DicomTag.CodeValue, "X" }, { DicomTag.CodingSchemeDesignator, "99T" }, { DicomTag.CodeMeaning, meaning } };
        var text = new DicomDataset { { DicomTag.ValueType, "TEXT" }, { DicomTag.TextValue, "Bez významného nálezu." } };
        text.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("Záver")));
        var num = new DicomDataset { { DicomTag.ValueType, "NUM" } };
        num.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("Veľkosť")));
        var mv = new DicomDataset { { DicomTag.NumericValue, "4" } }; mv.Add(new DicomSequence(DicomTag.MeasurementUnitsCodeSequence, Code("mm")));
        num.Add(new DicomSequence(DicomTag.MeasuredValueSequence, mv));
        var ds = new DicomDataset { { DicomTag.SpecificCharacterSet, "ISO_IR 192" }, { DicomTag.SOPClassUID, DicomUID.BasicTextSRStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() }, { DicomTag.Modality, "SR" } };
        ds.Add(new DicomSequence(DicomTag.ConceptNameCodeSequence, Code("Rádiologická správa")));
        ds.Add(new DicomSequence(DicomTag.ContentSequence, text, num));
        var tree = PreviewService.ReadSr(Save(ds));
        Assert.Equal("Rádiologická správa", tree.Name); Assert.Equal(2, tree.Children.Count);
        Assert.Equal("Bez významného nálezu.", tree.Children[0].Value); Assert.Equal("4 mm", tree.Children[1].Value);
    }

    [Fact]
    public async Task Preview_FindInstances_And_FetchOneObject_ThroughCache()
    {
        var port = FreePort(); var study = DicomUID.Generate().UID; var series = DicomUID.Generate().UID;
        TestPacsScp.Objects.Clear();
        for (var i = 0; i < 5; i++) TestPacsScp.Objects.Add(Image(study, series, 8, 8, 8));
        using var pacsSrv = DicomServerFactory.Create<TestPacsScp>(port);
        var peer = new DicomPeer("127.0.0.1", port, "PACS1");
        var (res, items) = await DicomOps.FindInstancesAsync(peer, "STUDYSENDER", study, series);
        Assert.True(res.Ok, res.Message); Assert.Equal(5, items.Count);

        using var db = new Db(":memory:"); var cfg = new ConfigStore(db);
        cfg.SetSetting("general", new GeneralSettings { CacheDir = Path.Combine(_tmp, "cache") });
        cfg.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", port, "PACS1", true));
        var svc = new PreviewService(cfg); var pacs = cfg.Pacs()[0];
        var file = await svc.EnsureAsync(pacs, "STUDYSENDER", study, series, items[2].SopUid, default);
        Assert.True(File.Exists(file));
        Assert.Single(Directory.GetFiles(Path.Combine(_tmp, "cache", "preview")));                 // len jeden objekt, nie celé štúdium
        Assert.Equal(PreviewKind.Image, PreviewService.Classify(file));
        Assert.Equal(file, await svc.EnsureAsync(pacs, "STUDYSENDER", study, series, items[2].SopUid, default));   // druhýkrát z cache
        svc.Purge(); Assert.False(File.Exists(file));
    }
}
