using System.Globalization;
using System.Security.Cryptography;
using StudySender.Core.Storage;

namespace StudySender.Core.Sync;

public sealed record SyncResult(bool Ok, bool Unchanged, int Total, int Added, int Modified, int Deactivated, string Message);

public sealed record CsvImportResult(int Added, int Updated, int SkippedInList, int Duplicates, IReadOnlyList<string> Errors)
{
    public string Message =>
        $"Import CSV: nových {Added}, zmenených {Updated}, preskočených (už v zozname) {SkippedInList}, chýb {Errors.Count}";
}

/// <summary>
/// Synchronizácia zoznamu účastníkov z getae.xml a ručná správa (CSV import, ručné pridanie).
/// Pravidlá preberané 1:1 z MultiToolu: poistka 80 %, SHA-256 hash, deaktivácia namiesto mazania,
/// ručne pridaní sa nikdy nedeaktivujú.
/// </summary>
public sealed class ParticipantService(ParticipantStore store, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.Now);

    /// <summary>Spracuje stiahnutý alebo načítaný zoznam. fromFile = bez kontroly hashu.</summary>
    public SyncResult ApplyList(int instance, byte[] xml, bool fromFile = false)
    {
        var now = _clock();
        ParseResult parsed;
        try { parsed = GetAeXmlParser.Parse(xml); }
        catch (ParticipantListException ex) { return Reject(instance, now, 0, ex.Message); }

        var total = parsed.Items.Count;
        var last = store.GetMetaInt(instance, "lastcount");

        if (total == 0)
            return Reject(instance, now, 0, last > 0
                ? $"Poistka: zoznam má 0 účastníkov, minule {last}. Zmeny sa neuložili."
                : "Zoznam neobsahuje žiadnych účastníkov. Zmeny sa neuložili.");

        if (last > 0 && total * 5 < last * 4)
            return Reject(instance, now, total, $"Poistka: zoznam má {total} účastníkov, minule {last} (menej ako 80 %). Zmeny sa neuložili.");

        var hash = Convert.ToHexString(SHA256.HashData(xml));
        if (!fromFile && string.Equals(store.GetMeta(instance, "hash"), hash, StringComparison.Ordinal))
        {
            return store.InTransaction(() =>
            {
                store.SetMeta(instance, "lastok", now.ToString("o", CultureInfo.InvariantCulture));
                var msg = $"Bez zmeny ({total} účastníkov)";
                store.AddRun(instance, new RunInfo(now, true, total, 0, 0, 0, msg));
                return new SyncResult(true, true, total, 0, 0, 0, msg);
            });
        }

        return store.InTransaction(() =>
        {
            var existing = store.GetAll(instance).ToDictionary(p => p.Ae, StringComparer.OrdinalIgnoreCase);
            var inList = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int added = 0, modified = 0, deactivated = 0;

            foreach (var item in parsed.Items)
            {
                inList.Add(item.Ae);
                if (!existing.TryGetValue(item.Ae, out var old))
                {
                    store.Save(instance, new Participant(item.Ae, item.Name, item.Short, item.City, item.Host, item.Port,
                        item.Accept, true, Origin.List, "", now));
                    added++;
                    continue;
                }

                var changed = old.Name != item.Name || old.Short != item.Short || old.City != item.City ||
                              old.Host != item.Host || old.Port != item.Port || old.Accept != item.Accept || !old.Active;
                if (!changed) continue;

                if (old.Name != item.Name) store.AddHistory(instance, item.Ae, "názov", old.Name, item.Name, now);
                if (old.City != item.City) store.AddHistory(instance, item.Ae, "mesto", old.City, item.City, now);
                if (!old.Active) store.AddHistory(instance, item.Ae, "aktivita", "neaktívny", "aktívny", now);

                // Ručný záznam prevezme údaje zo zoznamu, ale ostane ručný (poznámka sa zachová).
                store.Save(instance, old with
                {
                    Name = item.Name, Short = item.Short, City = item.City, Host = item.Host, Port = item.Port,
                    Accept = item.Accept, Active = true, Updated = now,
                });
                modified++;
            }

            foreach (var old in existing.Values)
            {
                if (old.IsManual || !old.Active || inList.Contains(old.Ae)) continue;
                store.Save(instance, old with { Active = false, Updated = now });
                store.AddHistory(instance, old.Ae, "aktivita", "aktívny", "neaktívny", now);
                deactivated++;
            }

            store.SetMeta(instance, "hash", hash);
            store.SetMeta(instance, "lastcount", total.ToString(CultureInfo.InvariantCulture));
            store.SetMeta(instance, "lastok", now.ToString("o", CultureInfo.InvariantCulture));

            var message = $"{total} účastníkov · nových {added}, zmenených {modified}, neaktívnych {deactivated}";
            store.AddRun(instance, new RunInfo(now, true, total, added, modified, deactivated, message));
            return new SyncResult(true, false, total, added, modified, deactivated, message);
        });
    }

    /// <summary>Zapíše zamietnutý beh (chyba HTTP, neplatné XML a pod.) bez zmeny údajov. Správa je po slovensky.</summary>
    public SyncResult RecordFailure(int instance, string message) => Reject(instance, _clock(), 0, message);

    /// <summary>CSV import: pridá nových (pôvod csv) a upraví už existujúcich ručných/CSV. Záznamy zo zoznamu preskočí. Nič nedeaktivuje.</summary>
    public CsvImportResult ImportCsv(int instance, string text)
    {
        var parsed = ParticipantCsv.Parse(text);
        var now = _clock();
        var errors = parsed.Errors.Select(e => e.Message).ToList();

        return store.InTransaction(() =>
        {
            int added = 0, updated = 0, skipped = 0;
            foreach (var i in parsed.Items)
            {
                var old = store.Get(instance, i.Ae);
                if (old is null)
                {
                    store.Save(instance, new Participant(i.Ae, i.Name, i.Name, i.City, i.Host, i.Port, true, i.Active, Origin.Csv, i.Note, now));
                    added++;
                }
                else if (!old.IsManual) skipped++;
                else
                {
                    var next = old with { Name = i.Name, City = i.City, Host = i.Host, Port = i.Port, Active = i.Active, Note = i.Note, Updated = now };
                    if (next with { Updated = old.Updated } == old) continue;
                    if (old.Name != i.Name) store.AddHistory(instance, i.Ae, "názov", old.Name, i.Name, now);
                    if (old.City != i.City) store.AddHistory(instance, i.Ae, "mesto", old.City, i.City, now);
                    store.Save(instance, next);
                    updated++;
                }
            }
            var result = new CsvImportResult(added, updated, skipped, parsed.Duplicates, errors);
            store.AddRun(instance, new RunInfo(now, errors.Count == 0, parsed.Items.Count, added, updated, 0, result.Message));
            return result;
        });
    }

    public OpResult AddManual(int instance, ParticipantInput input)
    {
        var check = Validate(input);
        if (check is not null) return check;
        if (store.Get(instance, input.Ae.Trim()) is not null)
            return OpResult.Fail("Tento AE Title už existuje (aj v zozname účastníkov).");

        var now = _clock();
        var name = input.Name.Trim().Length > 0 ? input.Name.Trim() : input.Ae.Trim();
        store.InTransaction(() =>
        {
            store.Save(instance, new Participant(input.Ae.Trim(), name, name, input.City.Trim(), Clean(input.Host), input.Port, true, input.Active, Origin.Manual, input.Note.Trim(), now));
            store.AddHistory(instance, input.Ae.Trim(), "ručne pridaný", null, name, now);
            return 0;
        });
        return OpResult.Success("Účastník pridaný.");
    }

    public OpResult UpdateManual(int instance, ParticipantInput input)
    {
        var check = Validate(input);
        if (check is not null) return check;
        var old = store.Get(instance, input.Ae.Trim());
        if (old is null) return OpResult.Fail("Účastník neexistuje.");
        if (!old.IsManual) return OpResult.Fail("Účastníka zo zoznamu nemožno upraviť ručne, zmení sa pri synchronizácii.");

        var now = _clock();
        var name = input.Name.Trim().Length > 0 ? input.Name.Trim() : old.Ae;
        store.InTransaction(() =>
        {
            if (old.Name != name) store.AddHistory(instance, old.Ae, "názov", old.Name, name, now);
            if (old.City != input.City.Trim()) store.AddHistory(instance, old.Ae, "mesto", old.City, input.City.Trim(), now);
            store.Save(instance, old with { Name = name, Short = name, City = input.City.Trim(), Host = Clean(input.Host), Port = input.Port, Active = input.Active, Note = input.Note.Trim(), Updated = now });
            return 0;
        });
        return OpResult.Success("Účastník upravený.");
    }

    public OpResult DeleteManual(int instance, string ae)
    {
        var old = store.Get(instance, ae);
        if (old is null) return OpResult.Fail("Účastník neexistuje.");
        if (!old.IsManual) return OpResult.Fail("Účastníka zo zoznamu nemožno odstrániť, označí sa ako neaktívny pri synchronizácii.");
        var now = _clock();
        store.InTransaction(() =>
        {
            store.Delete(instance, ae);
            store.AddHistory(instance, ae, "ručne odstránený", old.Name, null, now);
            return 0;
        });
        return OpResult.Success("Účastník odstránený.");
    }

    /// <summary>Vymaže databázu inštancie. Ďalšia synchronizácia načíta zoznam nanovo (poistka 80 % sa neuplatní).</summary>
    public int Clear(int instance, bool includeManual) => store.Clear(instance, includeManual);

    // ---------- pomocné ----------

    private SyncResult Reject(int instance, DateTimeOffset now, int total, string message)
    {
        store.AddRun(instance, new RunInfo(now, false, total, 0, 0, 0, message));
        return new SyncResult(false, false, total, 0, 0, 0, message);
    }

    private static OpResult? Validate(ParticipantInput i)
    {
        if (!AeRules.IsValid(i.Ae?.Trim())) return OpResult.Fail("AE Title je povinný: 1–16 znakov ASCII, bez \\.");
        if (i.Port is not null && !AeRules.IsValidPort(i.Port)) return OpResult.Fail("Port musí byť v rozsahu 1–65535.");
        return null;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
