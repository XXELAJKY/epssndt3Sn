using System.Text;
using StudySender.Core;
using StudySender.Core.Storage;
using StudySender.Core.Sync;

namespace StudySender.Core.Tests;

public class CoreTests
{
    // Vymyslené dáta, žiadne reálne názvy.
    private static byte[] Xml(int n, int skip = 0)
    {
        var sb = new StringBuilder("<main><application-entities>");
        for (var i = skip; i < n; i++)
            sb.Append($"<entity ae=\"TEST{i:000}\" accept-assoc=\"yes\"><hcu name=\"Testovacie pracovisko {i}\" accept=\"yes\"><address city=\"Mesto{i % 5}\" host=\"10.0.0.{i % 250 + 1}\" port=\"2380\"/></hcu></entity>");
        sb.Append("</application-entities></main>");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static (ParticipantStore, ParticipantService) Make()
    {
        var s = ParticipantStore.Open(":memory:");
        return (s, new ParticipantService(s));
    }

    [Fact]
    public void Parser_ReadsEntities()
    {
        var r = GetAeXmlParser.Parse(Xml(10));
        Assert.Equal(10, r.Items.Count);
    }

    [Fact]
    public void Sync_AddsThenReportsNoChange()
    {
        var (_, svc) = Make();
        var first = svc.ApplyList(1, Xml(100));
        Assert.True(first.Ok);
        Assert.Equal(100, first.Added);
        var second = svc.ApplyList(1, Xml(100));
        Assert.True(second.Unchanged);
        Assert.Contains("Bez zmeny", second.Message);
    }

    [Fact]
    public void Sync_Safeguard_RejectsBigDrop()
    {
        var (store, svc) = Make();
        svc.ApplyList(1, Xml(100));
        var r = svc.ApplyList(1, Xml(50));
        Assert.False(r.Ok);
        Assert.Contains("Poistka", r.Message);
        Assert.Equal(100, store.CountActive(1));
    }

    [Fact]
    public void Sync_MissingAe_IsDeactivatedNotDeleted()
    {
        var (store, svc) = Make();
        svc.ApplyList(1, Xml(100));
        var r = svc.ApplyList(1, Xml(100, skip: 5));
        Assert.True(r.Ok);
        Assert.Equal(5, r.Deactivated);
        Assert.Equal(100, store.GetAll(1).Count);
        Assert.False(store.Get(1, "TEST000")!.Active);
    }

    [Fact]
    public void Manual_IsNotDeactivated_AndSearchWorks()
    {
        var (store, svc) = Make();
        svc.ApplyList(1, Xml(100));
        Assert.True(svc.AddManual(1, new ParticipantInput("MANUAL1", "Ručné Pracovisko", "Žilina", "10.1.1.1", 104)).Ok);
        svc.ApplyList(1, Xml(100, skip: 1));
        Assert.True(store.Get(1, "MANUAL1")!.Active);
        var found = store.Search(1, "u1", "rucne prac", RecipientFilter.All);
        Assert.Single(found.Rows);
        Assert.Empty(store.Search(1, "u1", "r", RecipientFilter.All).Rows);
    }

    [Fact]
    public void Recent_KeepsTen()
    {
        var (store, svc) = Make();
        svc.ApplyList(1, Xml(100));
        for (var i = 0; i < 15; i++) store.TouchRecent("u1", 1, $"TEST{i:000}", DateTimeOffset.Now.AddSeconds(i));
        Assert.Equal(10, store.Search(1, "u1", null, RecipientFilter.Recent).Rows.Count);
    }
}
