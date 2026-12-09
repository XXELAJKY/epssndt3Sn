using System.Net;
using System.Net.Sockets;
using FellowOakDicom;
using FellowOakDicom.Network;
using StudySender.Core;
using StudySender.Core.Config;
using StudySender.Core.Dicom;
using StudySender.Core.Storage;
using StudySender.Core.Transfer;

namespace StudySender.Core.Tests;

[Collection("dicom")]
public class EndToEndTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "ss-e2e-" + Guid.NewGuid().ToString("N"));
    public EndToEndTests() { Directory.CreateDirectory(_tmp); CacheScp.CacheRoot = Path.Combine(_tmp, "router"); }
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch { } }
    private static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }

    [Fact]
    public async Task Job_FromPacs_ToRouter_ThroughQueue()
    {
        var pacsPort = FreePort(); var routerPort = FreePort();
        var study = DicomUID.Generate().UID;
        TestPacsScp.Objects.Clear();
        for (var i = 0; i < 4; i++)
        {
            var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() }, { DicomTag.StudyInstanceUID, study },
                { DicomTag.SeriesInstanceUID, DicomUID.Generate() }, { DicomTag.PatientName, "TEST^PACIENT" }, { DicomTag.PatientID, "X1" }, { DicomTag.Modality, "OT" },
                { DicomTag.Rows, (ushort)2 }, { DicomTag.Columns, (ushort)2 }, { DicomTag.BitsAllocated, (ushort)8 }, { DicomTag.BitsStored, (ushort)8 }, { DicomTag.HighBit, (ushort)7 },
                { DicomTag.SamplesPerPixel, (ushort)1 }, { DicomTag.PixelRepresentation, (ushort)0 }, { DicomTag.PhotometricInterpretation, "MONOCHROME2" } };
            ds.AddOrUpdate(new DicomOtherByte(DicomTag.PixelData, new byte[4]));
            TestPacsScp.Objects.Add(ds);
        }
        using var pacsSrv = DicomServerFactory.Create<TestPacsScp>(pacsPort);
        using var routerSrv = DicomServerFactory.Create<CacheScp>(routerPort);

        using var db = new Db(":memory:");
        var config = new ConfigStore(db);
        using var pstore = ParticipantStore.Open(":memory:");
        config.SetSetting("general", new GeneralSettings { CacheDir = Path.Combine(_tmp, "cache"), StoreBatch = 2 });
        config.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", pacsPort, "PACS1", true));
        config.SaveInstance(new ServiceInstance(0, ServiceKind.Epacs, "ePACS služba 1", "", "127.0.0.1", routerPort, AddressMode.Fixed, null, 0, true));
        var pacs = config.Pacs()[0]; var inst = config.Instances()[0];
        new Sync.ParticipantService(pstore).AddManual(inst.Id, new ParticipantInput("RECIPIENT1", "Testovacia nemocnica", "Mesto"));

        var finished = new TaskCompletionSource<TransferOutcome>();
        var runner = new JobRunner(config, new TransferEngine(config, pstore), (_, o) => { finished.TrySetResult(o); return Task.CompletedTask; });
        using var stop = new CancellationTokenSource();
        var loop = runner.LoopAsync(stop.Token);
        var id = config.EnqueueJob("tester", pacs.Id, inst.Id, "RECIPIENT1", study);
        runner.Wake();

        TransferOutcome outcome;
        try { outcome = await finished.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (TimeoutException) { var j = config.Job(id)!; throw new Exception($"Úloha: {j.Status} / {j.Message} ({j.Sent}/{j.Total})"); }
        stop.Cancel(); await loop;
        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(4, outcome.Sent);
        Assert.Equal("Hotovo", config.Job(id)!.Status);
        Assert.Equal(4, Directory.GetFiles(Path.Combine(CacheScp.CacheRoot, DicomOps.Safe(study))).Length);
        Assert.False(Directory.Exists(Path.Combine(_tmp, "cache", $"job-{id}")));     // cache zmazaná po úspechu
        Assert.DoesNotContain(config.AuditRows(null, null), a => a.Detail.Contains("PACIENT", StringComparison.OrdinalIgnoreCase)); // denník bez mien
    }

    [Fact]
    public void User_Language_IsPerUser_AndValidated()
    {
        using var db = new Db(":memory:");
        var c = new ConfigStore(db);
        c.SaveUser(new AppUser(0, "a", "A", Roles.Admin, "local", true, null), "dlhe-heslo-123");
        c.SaveUser(new AppUser(0, "b", "B", Roles.Doctor, "local", true, null), "dlhe-heslo-123");
        var a = c.UserByName("a")!; var b = c.UserByName("b")!;
        Assert.Null(c.UserLang(a.Id));
        Assert.True(c.SetUserLang(a.Id, "de").Ok);
        Assert.True(c.SetUserLang(b.Id, "hu").Ok);
        Assert.Equal("de", c.UserLang(a.Id)); Assert.Equal("hu", c.UserLang(b.Id));
        Assert.False(c.SetUserLang(a.Id, "xx").Ok);
        Assert.Equal("de", c.UserLang(a.Id));
        Assert.True(c.SetUserLang(a.Id, null).Ok); Assert.Null(c.UserLang(a.Id));
    }

    [Fact]
    public void ConfigStore_Users_Access_Passwords()
    {
        using var db = new Db(":memory:");
        var c = new ConfigStore(db);
        Assert.False(c.SaveUser(new AppUser(0, "recepcia1", "Recepcia", Roles.Reception, "local", true, null), "krátke").Ok);
        Assert.True(c.SaveUser(new AppUser(0, "admin", "Správca", Roles.Admin, "local", true, null), "dlhe-heslo-123").Ok);
        Assert.NotNull(c.VerifyLocal("admin", "dlhe-heslo-123"));
        Assert.Null(c.VerifyLocal("admin", "zle-heslo-123"));
        Assert.Null(c.VerifyLocal("neexistuje", "dlhe-heslo-123"));
        var admin = c.UserByName("admin")!;
        Assert.False(c.DeleteUser(admin.Id).Ok);          // posledný admin
        c.SavePacs(new PacsSource(0, "PACS1", "h", 104, "A", true));
        c.SaveInstance(new ServiceInstance(0, ServiceKind.Mdex, "mDEX 1", "", null, null, AddressMode.FromList, null, 0, true));
        Assert.True(c.HasAccess(admin, c.Pacs()[0].Id, c.Instances()[0].Id));   // správca má automaticky všetko
        Assert.True(c.SaveUser(new AppUser(0, "lekar1", "Lekár", Roles.Doctor, "local", true, null), "dlhe-heslo-456").Ok);
        var u = c.UserByName("lekar1")!;
        Assert.False(c.HasAccess(u, c.Pacs()[0].Id, c.Instances()[0].Id));
        c.SetAccess(u.Id, [new AccessPair(c.Pacs()[0].Id, c.Instances()[0].Id)]);
        Assert.True(c.HasAccess(u, c.Pacs()[0].Id, c.Instances()[0].Id));
    }

    [Fact]
    public async Task Job_WithSelectedSeries_SendsOnlyThoseSeries()
    {
        var pacsPort = FreePort(); var routerPort = FreePort();
        var study = DicomUID.Generate().UID;
        var uids = new List<string>();
        TestPacsScp.Objects.Clear();
        for (var i = 0; i < 4; i++)
        {
            var ser = DicomUID.Generate().UID; uids.Add(ser);
            var ds = new DicomDataset { { DicomTag.SOPClassUID, DicomUID.SecondaryCaptureImageStorage }, { DicomTag.SOPInstanceUID, DicomUID.Generate() }, { DicomTag.StudyInstanceUID, study },
                { DicomTag.SeriesInstanceUID, ser }, { DicomTag.PatientName, "TEST^PACIENT" }, { DicomTag.PatientID, "X1" }, { DicomTag.Modality, "OT" },
                { DicomTag.Rows, (ushort)2 }, { DicomTag.Columns, (ushort)2 }, { DicomTag.BitsAllocated, (ushort)8 }, { DicomTag.BitsStored, (ushort)8 }, { DicomTag.HighBit, (ushort)7 },
                { DicomTag.SamplesPerPixel, (ushort)1 }, { DicomTag.PixelRepresentation, (ushort)0 }, { DicomTag.PhotometricInterpretation, "MONOCHROME2" } };
            ds.AddOrUpdate(new DicomOtherByte(DicomTag.PixelData, new byte[4]));
            TestPacsScp.Objects.Add(ds);
        }
        using var pacsSrv = DicomServerFactory.Create<TestPacsScp>(pacsPort);
        using var routerSrv = DicomServerFactory.Create<CacheScp>(routerPort);

        using var db = new Db(":memory:");
        var config = new ConfigStore(db);
        using var pstore = ParticipantStore.Open(":memory:");
        config.SetSetting("general", new GeneralSettings { CacheDir = Path.Combine(_tmp, "cache2"), StoreBatch = 2 });
        config.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", pacsPort, "PACS1", true));
        config.SaveInstance(new ServiceInstance(0, ServiceKind.Epacs, "ePACS služba 1", "", "127.0.0.1", routerPort, AddressMode.Fixed, null, 0, true));
        var pacs = config.Pacs()[0]; var inst = config.Instances()[0];
        new Sync.ParticipantService(pstore).AddManual(inst.Id, new ParticipantInput("RECIPIENT1", "Testovacia nemocnica", "Mesto"));

        var finished = new TaskCompletionSource<TransferOutcome>();
        var runner = new JobRunner(config, new TransferEngine(config, pstore), (_, o) => { finished.TrySetResult(o); return Task.CompletedTask; });
        using var stop = new CancellationTokenSource();
        var loop = runner.LoopAsync(stop.Token);
        var id = config.EnqueueJob("tester", pacs.Id, inst.Id, "RECIPIENT1", study, [uids[1], uids[3]]);
        Assert.Equal(new[] { uids[1], uids[3] }, config.Job(id)!.Series);
        runner.Wake();

        TransferOutcome outcome;
        try { outcome = await finished.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
        catch (TimeoutException) { var j = config.Job(id)!; throw new Exception($"Úloha: {j.Status} / {j.Message} ({j.Sent}/{j.Total})"); }
        stop.Cancel(); await loop;
        Assert.True(outcome.Ok, outcome.Message);
        Assert.Equal(2, outcome.Sent);
        Assert.Contains("2 série", outcome.Message);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(CacheScp.CacheRoot, DicomOps.Safe(study))).Length);
    }

    [Fact]
    public void Jobs_WithoutSeries_AndOldDatabase_Work()
    {
        var path = Path.Combine(_tmp, "old.db");
        using (var raw = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "CREATE TABLE jobs(id INTEGER PRIMARY KEY AUTOINCREMENT, created TEXT NOT NULL, user_name TEXT NOT NULL, pacs_id INTEGER NOT NULL, instance_id INTEGER NOT NULL, recipient_ae TEXT NOT NULL, study_uid TEXT NOT NULL, status TEXT NOT NULL, total INTEGER NOT NULL DEFAULT 0, sent INTEGER NOT NULL DEFAULT 0, msg TEXT NOT NULL DEFAULT '', finished TEXT);";
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var db = new Db(path);
        var config = new ConfigStore(db);   // doplní stĺpec series_uids
        var id = config.EnqueueJob("tester", 1, 1, "AE1", "1.2.3");
        Assert.Null(config.Job(id)!.Series);
    }

    [Fact]
    public void Admin_HasAutomaticAccessToAllActiveServices_OthersOnlyAssigned()
    {
        using var db = new Db(":memory:");
        var c = new ConfigStore(db);
        c.SavePacs(new PacsSource(0, "PACS1", "127.0.0.1", 104, "PACS1", true));
        c.SaveInstance(new ServiceInstance(0, ServiceKind.Epacs, "(MLN)", "", "127.0.0.1", 2380, AddressMode.Fixed, null, 0, true));
        c.SaveInstance(new ServiceInstance(0, ServiceKind.Mdex, "(Brno)", "", "127.0.0.1", 2381, AddressMode.Fixed, null, 0, true));
        c.SaveInstance(new ServiceInstance(0, ServiceKind.T3c, "vypnutá", "", "127.0.0.1", 2382, AddressMode.Fixed, null, 0, false));
        Assert.True(c.SaveUser(new AppUser(0, "admin", "Správca", Roles.Admin, "local", true, null), "dlhe-heslo-123").Ok);
        Assert.True(c.SaveUser(new AppUser(0, "recepcia1", "Recepcia", Roles.Reception, "local", true, null), "dlhe-heslo-456").Ok);
        var admin = c.UserByName("admin")!; var rec = c.UserByName("recepcia1")!;
        Assert.Equal(2, c.EffectiveAccess(admin).Count);                 // len aktívne služby
        Assert.Empty(c.EffectiveAccess(rec));
        var first = c.EffectiveAccess(admin)[0];
        Assert.True(c.HasAccess(admin, first.PacsId, first.InstanceId));
        Assert.False(c.HasAccess(rec, first.PacsId, first.InstanceId));
        Assert.False(c.HasAccess(admin, first.PacsId, 999));
        c.SetAccess(rec.Id, [first]);
        Assert.Single(c.EffectiveAccess(rec));
    }
}
