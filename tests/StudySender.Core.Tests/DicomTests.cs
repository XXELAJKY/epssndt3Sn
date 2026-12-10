using System.Net;
using System.Net.Sockets;
using System.Text;
using FellowOakDicom;
using FellowOakDicom.Imaging;
using FellowOakDicom.Network;
using StudySender.Core.Dicom;

namespace StudySender.Core.Tests;

/// <summary>Zdrojový PACS na skúšku: C-FIND, C-GET a C-ECHO nad vymyslenými dátami.</summary>
public sealed class TestPacsScp : DicomService, IDicomServiceProvider, IDicomCFindProvider, IDicomCGetProvider, IDicomCEchoProvider
{
    public static List<DicomDataset> Objects { get; } = [];
    public TestPacsScp(INetworkStream s, Encoding e, Microsoft.Extensions.Logging.ILogger l, DicomServiceDependencies d) : base(s, e, l, d) { }

    public Task OnReceiveAssociationRequestAsync(DicomAssociation association)
    {
        foreach (var pc in association.PresentationContexts) pc.AcceptTransferSyntaxes(pc.GetTransferSyntaxes().ToArray());
        return SendAssociationAcceptAsync(association);
    }
    public Task OnReceiveAssociationReleaseRequestAsync() => SendAssociationReleaseResponseAsync();
    public void OnReceiveAbort(DicomAbortSource source, DicomAbortReason reason) { }
    public void OnConnectionClosed(Exception? exception) { }
    public Task<DicomCEchoResponse> OnCEchoRequestAsync(DicomCEchoRequest r) => Task.FromResult(new DicomCEchoResponse(r, DicomStatus.Success));

    public async IAsyncEnumerable<DicomCFindResponse> OnCFindRequestAsync(DicomCFindRequest request)
    {
        if (request.Level == DicomQueryRetrieveLevel.Image)
        {
            var st2 = request.Dataset.GetString(DicomTag.StudyInstanceUID); var se2 = request.Dataset.GetString(DicomTag.SeriesInstanceUID);
            var n = 0;
            foreach (var o in Objects.Where(o => o.GetString(DicomTag.StudyInstanceUID) == st2 && o.GetString(DicomTag.SeriesInstanceUID) == se2))
                yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = new DicomDataset { { DicomTag.SOPInstanceUID, o.GetString(DicomTag.SOPInstanceUID) }, { DicomTag.InstanceNumber, (++n).ToString() } } };
            yield return new DicomCFindResponse(request, DicomStatus.Success);
            yield break;
        }
        if (request.Level == DicomQueryRetrieveLevel.Series)
        {
            var st = request.Dataset.GetString(DicomTag.StudyInstanceUID);
            foreach (var g in Objects.Where(o => o.GetString(DicomTag.StudyInstanceUID) == st).GroupBy(o => o.GetString(DicomTag.SeriesInstanceUID)))
            {
                var ds = new DicomDataset
                {
                    { DicomTag.SeriesInstanceUID, g.Key }, { DicomTag.SeriesNumber, g.First().GetSingleValueOrDefault(DicomTag.SeriesNumber, "1") },
                    { DicomTag.Modality, g.First().GetSingleValueOrDefault(DicomTag.Modality, "OT") }, { DicomTag.SeriesDescription, "Testovacia séria" },
                    { DicomTag.NumberOfSeriesRelatedInstances, g.Count().ToString() },
                };
                yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = ds };
            }
            yield return new DicomCFindResponse(request, DicomStatus.Success);
            yield break;
        }
        foreach (var uid in Objects.Select(o => o.GetString(DicomTag.StudyInstanceUID)).Distinct())
        {
            var first = Objects.First(o => o.GetString(DicomTag.StudyInstanceUID) == uid);
            var ds = new DicomDataset
            {
                { DicomTag.StudyInstanceUID, uid }, { DicomTag.PatientName, first.GetString(DicomTag.PatientName) }, { DicomTag.PatientID, first.GetString(DicomTag.PatientID) },
                { DicomTag.StudyDate, "20260101" }, { DicomTag.StudyDescription, "Testovacie štúdium" }, { DicomTag.ModalitiesInStudy, "CT" },
                { DicomTag.NumberOfStudyRelatedInstances, Objects.Count(o => o.GetString(DicomTag.StudyInstanceUID) == uid).ToString() },
            };
            yield return new DicomCFindResponse(request, DicomStatus.Pending) { Dataset = ds };
        }
        yield return new DicomCFindResponse(request, DicomStatus.Success);
        await Task.CompletedTask;
    }

    public async IAsyncEnumerable<DicomCGetResponse> OnCGetRequestAsync(DicomCGetRequest request)
    {
        var uid = request.Dataset.GetString(DicomTag.StudyInstanceUID);
        var seriesFilter = request.Dataset.GetSingleValueOrDefault(DicomTag.SeriesInstanceUID, "");
        var sopFilter = request.Dataset.GetSingleValueOrDefault(DicomTag.SOPInstanceUID, "");
        var items = Objects.Where(o => o.GetString(DicomTag.StudyInstanceUID) == uid && (seriesFilter.Length == 0 || o.GetString(DicomTag.SeriesInstanceUID) == seriesFilter)
            && (sopFilter.Length == 0 || o.GetString(DicomTag.SOPInstanceUID) == sopFilter)).ToList();
        var ok = 0;
        foreach (var item in items)
        {
            var store = new DicomCStoreRequest(new DicomFile(item.Clone()));
            store.OnResponseReceived = (_, r) => { if (r.Status == DicomStatus.Success) ok++; };
            await SendRequestAsync(store);
            yield return new DicomCGetResponse(request, DicomStatus.Pending) { Remaining = items.Count - ok, Completed = ok };
        }
        yield return new DicomCGetResponse(request, DicomStatus.Success) { Completed = ok };
    }
}

[Collection("dicom")]
public class DicomTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss-test-" + Guid.NewGuid().ToString("N"));
    public DicomTests() { Directory.CreateDirectory(_tmp); CacheScp.CacheRoot = Path.Combine(_tmp, "recv"); }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }

    private static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    private static DicomDataset MakeObject(string studyUid, int n)
    {
        var ds = new DicomDataset
        {
            { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() },
            { DicomTag.StudyInstanceUID, studyUid }, { DicomTag.SeriesInstanceUID, DicomUID.Generate() },
            { DicomTag.PatientName, "TEST^PACIENT" }, { DicomTag.PatientID, "ID-TEST-1" }, { DicomTag.Modality, "OT" },
            { DicomTag.Rows, (ushort)4 }, { DicomTag.Columns, (ushort)4 }, { DicomTag.BitsAllocated, (ushort)8 }, { DicomTag.BitsStored, (ushort)8 }, { DicomTag.HighBit, (ushort)7 },
            { DicomTag.SamplesPerPixel, (ushort)1 }, { DicomTag.PixelRepresentation, (ushort)0 }, { DicomTag.PhotometricInterpretation, "MONOCHROME2" },
            { DicomTag.InstanceNumber, n.ToString() },
        };
        ds.AddOrUpdate(new DicomOtherByte(DicomTag.PixelData, new byte[16]));
        return ds;
    }

    [Fact]
    public async Task Echo_Message_ContainsTargetAndAeDetails()
    {
        var port = FreePort();
        using var server = DicomServerFactory.Create<CacheScp>(port);
        var ok = await DicomOps.EchoAsync(new DicomPeer("127.0.0.1", port, "TEST1.EPWEB"), "SLUZBA1");
        Assert.True(ok.Ok, ok.Message);
        Assert.Contains($"127.0.0.1:{port}", ok.Message);
        Assert.Contains("TEST1.EPWEB", ok.Message);
        Assert.Contains("SLUZBA1", ok.Message);

        var closed = await DicomOps.EchoAsync(new DicomPeer("127.0.0.1", FreePort(), "TEST1.EPWEB"), "SLUZBA1");
        Assert.False(closed.Ok);
        Assert.Contains("Called AE TEST1.EPWEB", closed.Message);
    }

    [Fact]
    public async Task Echo_And_Store_Roundtrip_DoesNotModifyData()
    {
        var port = FreePort();
        using var server = DicomServerFactory.Create<CacheScp>(port);
        var study = DicomUID.Generate().UID;
        var files = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var path = Path.Combine(_tmp, $"o{i}.dcm");
            await new DicomFile(MakeObject(study, i)).SaveAsync(path);
            files.Add(path);
        }
        var peer = new DicomPeer("127.0.0.1", port, "TARGET");
        Assert.True((await DicomOps.EchoAsync(peer, "STUDYSENDER")).Ok);

        var before = files.Select(f => File.ReadAllBytes(f)).ToList();
        var (res, sent) = await DicomOps.StoreFilesAsync(peer, "STUDYSENDER", files, batch: 2);
        Assert.True(res.Ok, res.Message);
        Assert.Equal(5, sent);
        Assert.Equal(5, Directory.GetFiles(Path.Combine(CacheScp.CacheRoot, DicomOps.Safe(study))).Length);
        for (var i = 0; i < files.Count; i++) Assert.Equal(before[i], File.ReadAllBytes(files[i]));   // zdroj sa nemení
    }

    [Fact]
    public async Task Find_And_Get_FromTestPacs()
    {
        var port = FreePort();
        TestPacsScp.Objects.Clear();
        var study = DicomUID.Generate().UID;
        for (var i = 0; i < 3; i++) TestPacsScp.Objects.Add(MakeObject(study, i));
        using var server = DicomServerFactory.Create<TestPacsScp>(port);
        var peer = new DicomPeer("127.0.0.1", port, "PACS1");

        var (fr, studies) = await DicomOps.FindStudiesAsync(peer, "STUDYSENDER", new StudyQuery("TEST", null, null, null, null, null));
        Assert.True(fr.Ok, fr.Message);
        Assert.Single(studies);
        Assert.Equal(study, studies[0].StudyUid);

        var dir = Path.Combine(_tmp, "get");
        var (gr, count) = await DicomOps.GetStudyAsync(peer, "STUDYSENDER", study, dir);
        Assert.True(gr.Ok, gr.Message);
        Assert.Equal(3, count);
        Assert.Equal(3, Directory.GetFiles(dir, "*.dcm").Length);
    }

    [Fact]
    public async Task FindSeries_And_Get_OnlySelectedSeries()
    {
        var port = FreePort();
        TestPacsScp.Objects.Clear();
        var study = DicomUID.Generate().UID;
        var serA = DicomUID.Generate().UID; var serB = DicomUID.Generate().UID; var serC = DicomUID.Generate().UID;
        void Add(string series, int n) { var o = MakeObject(study, n); o.AddOrUpdate(DicomTag.SeriesInstanceUID, series); o.AddOrUpdate(DicomTag.SeriesNumber, "1"); TestPacsScp.Objects.Add(o); }
        for (var i = 0; i < 3; i++) Add(serA, i);
        for (var i = 0; i < 2; i++) Add(serB, 10 + i);
        Add(serC, 20);
        using var server = DicomServerFactory.Create<TestPacsScp>(port);
        var peer = new DicomPeer("127.0.0.1", port, "PACS1");

        var (fr, series) = await DicomOps.FindSeriesAsync(peer, "STUDYSENDER", study);
        Assert.True(fr.Ok, fr.Message);
        Assert.Equal(3, series.Count);
        Assert.Equal(3, series.Single(x => x.SeriesUid == serA).Instances);
        Assert.Equal(1, series.Single(x => x.SeriesUid == serC).Instances);

        var dir = Path.Combine(_tmp, "getser");
        var (gr, count) = await DicomOps.GetStudyAsync(peer, "STUDYSENDER", study, dir, [serA, serC]);
        Assert.True(gr.Ok, gr.Message);
        Assert.Equal(4, count);
        Assert.Equal(4, Directory.GetFiles(dir, "*.dcm").Length);
    }
}
