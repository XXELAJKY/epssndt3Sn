using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using StudySender.Core;
using StudySender.Core.Config;
using StudySender.Core.Dicom;
using StudySender.Core.Notify;
using StudySender.Core.Security;
using StudySender.Core.Storage;
using StudySender.Core.Sync;
using StudySender.Core.Transfer;

namespace StudySender.Host;

public static partial class Api
{
    private static readonly ConcurrentDictionary<string, List<DateTimeOffset>> Failures = new();

    [GeneratedRegex(@"^[0-9.]{1,64}$")] private static partial Regex UidRx();

    private static IResult Err(string m, int code = 400) => Results.Json(new { chyba = m }, statusCode: code);
    private static IResult Ok(string m, object? data = null) => Results.Json(new { ok = true, sprava = m, data });
    private static IResult Op(OpResult r, object? data = null) => r.Ok ? Ok(r.Message, data) : Err(r.Message);

    private static AppUser? Current(HttpContext c, AppCore core)
    {
        if (!int.TryParse(c.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) return null;
        var u = core.Config.UserById(id);
        return u is { Active: true } ? u : null;
    }

    /// <summary>[ZMENA 0.8.0 AI] Dvojice PACS × služba, ktoré môže používateľ reálne použiť: bežné služby podľa roly odosielateľa, ciele AI podľa oprávnenia AI.</summary>
    private static List<AccessPair> Allowed(AppUser u, AppCore core)
    {
        var inst = core.Config.Instances().ToDictionary(i => i.Id);
        var ai = core.Config.CanAi(u); var send = Roles.CanSend(u.Role);
        return core.Config.EffectiveAccess(u).Where(a => inst.TryGetValue(a.InstanceId, out var i) && (i.Kind == ServiceKind.Ai ? ai : send)).ToList();
    }

    private static ClaimsPrincipal Principal(AppUser u) => new(new ClaimsIdentity(
        [new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim(ClaimTypes.Name, u.Username), new Claim(ClaimTypes.Role, u.Role)],
        CookieAuthenticationDefaults.AuthenticationScheme));

    public static void Map(WebApplication app, AppCore core)
    {
        var api = app.MapGroup("/api");
        var cfg = core.Config;
        var gate = app.Services.GetRequiredService<SetupGate>();
        var flog = app.Services.GetRequiredService<FileLoggerProvider>();
        var log = app.Logger;

        // ---------- prihlásenie ----------
        api.MapGet("/state", (HttpContext c, IConfiguration conf) =>
        {
            var u = Current(c, core);
            var support = conf["About:SupportUrl"]; if (support is not null && !(Uri.TryCreate(support, UriKind.Absolute, out var su) && su.Scheme == "https")) support = null; var supportText = conf["About:SupportText"]; if (supportText is { Length: > 120 }) supportText = supportText[..120];
            return Results.Json(new { host = Environment.MachineName, supportUrl = support, supportText, version = (typeof(Api).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : ""), setup = !cfg.AnyAdmin(), https = core.Cert.Current is not null, port = (cfg.GetSetting<ServerSettings>("server").Port is var pp && pp > 0 ? pp : conf.GetValue("Server:Port", 8449)), ldap = cfg.GetSetting<LdapSettings>("ldap").Enabled, user = u is null ? null : new { u.Id, u.Username, u.Display, u.Role, lang = cfg.UserLang(u.Id), ai = cfg.CanAi(u), preview = cfg.CanPreview(u), previewAuto = cfg.Features().PreviewAutoThumbs } });
        });

        api.MapPost("/setup", (HttpContext c, SetupDto d) =>
        {
            if (cfg.AnyAdmin()) return Err("Správca už existuje.", 409);
            var key = "setup|" + c.Connection.RemoteIpAddress;
            var list = Failures.GetOrAdd(key, _ => []);
            lock (list) { list.RemoveAll(t => DateTimeOffset.Now - t > TimeSpan.FromMinutes(10)); if (list.Count >= 5) return Err("Príliš veľa neúspešných pokusov. Skúste to o niekoľko minút.", 429); }
            if (!gate.Verify(d.Code))
            {
                lock (list) list.Add(DateTimeOffset.Now);
                log.LogWarning("Prvé nastavenie: nesprávny kód z adresy {Ip}", c.Connection.RemoteIpAddress);
                return Err("Nesprávny kód. Kód nájdete v súbore setup-code.txt v priečinku s údajmi služby na serveri.", 403);
            }
            var r = cfg.SaveUser(new AppUser(0, d.Username ?? "", d.Display ?? "Správca", Roles.Admin, "local", true, null), d.Password);
            if (r.Ok) { gate.Done(); cfg.Audit(d.Username ?? "", "prvé-nastavenie", null, "Vytvorený prvý správca."); log.LogInformation("Prvý správca bol vytvorený."); }
            return Op(r);
        });

        api.MapPost("/login", async (HttpContext c, LoginDto d) =>
        {
            var key = (d.Username ?? "").ToLowerInvariant() + "|" + c.Connection.RemoteIpAddress;
            var list = Failures.GetOrAdd(key, _ => []);
            lock (list) { list.RemoveAll(t => DateTimeOffset.Now - t > TimeSpan.FromMinutes(10)); if (list.Count >= 5) return Err("Príliš veľa neúspešných pokusov. Skúste to o niekoľko minút.", 429); }

            var user = cfg.VerifyLocal(d.Username ?? "", d.Password ?? "");
            string? ldapError = null;
            if (user is null) log.LogInformation("Prihlásenie: neúspešný pokus používateľa {User} z adresy {Ip}", Regex.Replace(d.Username ?? "", "[^\\p{L}\\p{N}._@\\\\-]", "?"), c.Connection.RemoteIpAddress);
            if (user is null)
            {
                var ldap = cfg.GetSetting<LdapSettings>("ldap");
                if (ldap.Enabled)
                {
                    var (lu, error) = LdapAuth.Authenticate(ldap, d.Username ?? "", d.Password ?? "", core.Trust, core.Secrets.Unprotect);
                    ldapError = error;
                    if (lu is not null)
                    {
                        var existing = cfg.UserByName(lu.Username);
                        if (existing is null || existing.Source == "ldap") user = cfg.UpsertDirectoryUser(lu.Username, lu.Display, lu.Role);
                        if (user is { Active: false }) user = null;
                    }
                }
            }
            if (user is null)
            {
                lock (list) list.Add(DateTimeOffset.Now);
                cfg.Audit(d.Username ?? "?", "prihlásenie-zlyhalo", null, "Neplatné meno alebo heslo.");
                return Err(ldapError ?? "Nesprávne meno alebo heslo.", 401);
            }
            Failures.TryRemove(key, out _);
            await c.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(user));
            cfg.Audit(user.Username, "prihlásenie", null, "");
            return Results.Json(new { user = new { user.Id, user.Username, user.Display, user.Role } });
        });

        api.MapPost("/logout", async (HttpContext c) => { var u = Current(c, core); await c.SignOutAsync(); if (u is not null) cfg.Audit(u.Username, "odhlásenie", null, ""); return Ok("Odhlásený."); });

        var user = api.MapGroup("").RequireAuthorization("User");
        // QR kód podpory vývoja: generuje sa z nastavenej https adresy (About:SupportUrl); bez adresy nie je dostupný.
        user.MapGet("/about/qr.svg", (IConfiguration conf) =>
        {
            var url = conf["About:SupportUrl"];
            if (url is null || !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https")) return Results.NotFound();
            using var gen = new QRCoder.QRCodeGenerator();
            using var data = gen.CreateQrCode(url, QRCoder.QRCodeGenerator.ECCLevel.M);
            return Results.Text(new QRCoder.SvgQRCode(data).GetGraphic(5), "image/svg+xml");
        });

        var sender = api.MapGroup("").RequireAuthorization("Sender");
        var admin = api.MapGroup("/admin").RequireAuthorization("Admin");

        user.MapPost("/password", (HttpContext c, PasswordDto d) =>
        {
            var u = Current(c, core)!;
            if (u.Source != "local") return Err("Heslo účtu z adresára sa mení v adresári.");
            if (cfg.VerifyLocal(u.Username, d.Old ?? "") is null) return Err("Súčasné heslo nie je správne.");
            var r = cfg.SaveUser(u, d.New);
            if (r.Ok) cfg.Audit(u.Username, "zmena-hesla", null, "");
            return Op(r);
        });

        // [ZMENA 0.6.0 JAZYKY] Používateľ si môže zmeniť vlastný jazyk rozhrania.
        user.MapPost("/me/lang", (HttpContext c, LangDto d) => Op(cfg.SetUserLang(Current(c, core)!.Id, d.Lang)));

        // ---------- prístup a odosielanie ----------
        user.MapGet("/me/access", (HttpContext c) =>
        {
            var u = Current(c, core)!;
            var pacs = cfg.Pacs().Where(p => p.Active).ToDictionary(p => p.Id);
            var inst = cfg.Instances().Where(i => i.Active).ToDictionary(i => i.Id);
            var pairs = Allowed(u, core).Where(a => pacs.ContainsKey(a.PacsId) && inst.ContainsKey(a.InstanceId)).Select(a => new
            {
                pacsId = a.PacsId, pacs = pacs[a.PacsId].Name, instanceId = a.InstanceId, instance = inst[a.InstanceId].Name, kind = inst[a.InstanceId].Kind.ToString(),
                // cieľ AI: údaje na zobrazenie pred odoslaním (adresa, AE title) a či treba potvrdenie
                address = inst[a.InstanceId].Kind == ServiceKind.Ai ? $"{inst[a.InstanceId].RouterHost}:{inst[a.InstanceId].RouterPort}" : null,
                calledAe = inst[a.InstanceId].Kind == ServiceKind.Ai ? inst[a.InstanceId].TestAe : null,
                callingAe = inst[a.InstanceId].Kind == ServiceKind.Ai ? (string.IsNullOrWhiteSpace(inst[a.InstanceId].CallingAe) ? cfg.GetSetting<GeneralSettings>("general").EffectiveAe : inst[a.InstanceId].CallingAe) : null,
                confirm = inst[a.InstanceId].Kind == ServiceKind.Ai ? inst[a.InstanceId].Confirm : true,
            });
            return Results.Json(pairs);
        });

        user.MapPost("/studies/search", async (HttpContext c, StudySearchDto d, CancellationToken ct) =>
        {
            var u = Current(c, core)!;
            if (!Allowed(u, core).Any(a => a.PacsId == d.PacsId)) return Err("K tomuto zdroju nemáte prístup.", 403);
            var pacs = cfg.PacsById(d.PacsId);
            if (pacs is not { Active: true }) return Err("Zdroj nie je dostupný.");
            var ae = cfg.GetSetting<GeneralSettings>("general").EffectiveAe;
            var (res, studies) = await DicomOps.FindStudiesAsync(new DicomPeer(pacs.Host, pacs.Port, pacs.Ae), ae, new StudyQuery(d.PatientName, d.PatientId, d.DateFrom, d.DateTo, d.Modality, d.Accession), ct);
            cfg.Audit(u.Username, "hľadanie-štúdií", null, $"Zdroj {pacs.Name} · nájdených {studies.Count}");   // bez kritérií a bez mien
            return res.Ok ? Results.Json(studies) : Err(res.Message, 502);
        });

        // [ZMENA 0.5.0 SÉRIE] Zoznam sérií jedného štúdia (načíta sa až po rozbalení riadku).
        user.MapGet("/studies/series", async (HttpContext c, int pacsId, string studyUid, CancellationToken ct) =>
        {
            var u = Current(c, core)!;
            if (!UidRx().IsMatch(studyUid ?? "")) return Err("Neplatný identifikátor štúdie.");
            if (!Allowed(u, core).Any(a => a.PacsId == pacsId)) return Err("K tomuto zdroju nemáte prístup.", 403);
            var pacs = cfg.PacsById(pacsId);
            if (pacs is not { Active: true }) return Err("Zdroj nie je dostupný.");
            var ae = cfg.GetSetting<GeneralSettings>("general").EffectiveAe;
            var (res, series) = await DicomOps.FindSeriesAsync(new DicomPeer(pacs.Host, pacs.Port, pacs.Ae), ae, studyUid!, ct);
            return res.Ok ? Results.Json(series) : Err(res.Message, 502);
        });

        sender.MapGet("/recipients", (HttpContext c, int instance, string? q, string? filter) =>
        {
            var u = Current(c, core)!;
            if (!cfg.EffectiveAccess(u).Any(a => a.InstanceId == instance)) return Err("K tejto službe nemáte prístup.", 403);
            var f = filter switch { "fav" => RecipientFilter.Favorites, "recent" => RecipientFilter.Recent, _ => RecipientFilter.All };
            var res = core.Participants.Search(instance, u.Username, q, f);
            return Results.Json(new
            {
                total = res.TotalMatches, truncated = res.Truncated,
                rows = res.Rows.Select(r => new { ae = r.Participant.Ae, name = r.Participant.Name, city = r.Participant.City, host = r.Participant.Host, port = r.Participant.Port, favorite = r.Favorite, recent = r.Recent }),
            });
        });

        sender.MapPost("/recipients/favorite", (HttpContext c, FavDto d) =>
        {
            var u = Current(c, core)!;
            if (!cfg.EffectiveAccess(u).Any(a => a.InstanceId == d.Instance)) return Err("K tejto službe nemáte prístup.", 403);
            return Results.Json(new { favorite = core.Participants.ToggleFavorite(u.Username, d.Instance, d.Ae ?? "") });
        });

        sender.MapPost("/send", (HttpContext c, SendDto d) =>
        {
            var u = Current(c, core)!;
            if (d.Confirmed != true) return Err("Odoslanie nebolo potvrdené. Potvrďte, že ste overili príjemcu.");
            if (d.StudyUids is not { Count: > 0 and <= 200 }) return Err("Vyberte 1 až 200 štúdií.");
            if (d.StudyUids.Any(s => !UidRx().IsMatch(s))) return Err("Neplatný identifikátor štúdie.");
            if (!cfg.HasAccess(u, d.PacsId, d.InstanceId)) return Err("Táto kombinácia zdroja a služby vám nie je pridelená.", 403);
            var inst = cfg.InstanceById(d.InstanceId)!;
            var rcp = core.Participants.Get(d.InstanceId, d.RecipientAe ?? "");
            if (rcp is null || !rcp.Active || !rcp.Accept) return Err("Príjemca nie je dostupný alebo neprijíma štúdie.");
            var addr = AddressResolver.Resolve(rcp, new InstanceNetwork(inst.Mode, inst.RouterHost, inst.RouterPort));
            if (!addr.Ok) return Err(addr.Error!);
            var studies = d.StudyUids.Distinct().ToList();
            var seriesBy = d.Series ?? [];
            foreach (var (st, list) in seriesBy)
            {
                if (!studies.Contains(st)) return Err("Výber sérií sa týka štúdie, ktorá nie je vybraná.");
                if (list is not { Count: > 0 and <= 1000 } || list.Any(x => !UidRx().IsMatch(x))) return Err("Neplatný výber sérií.");
            }
            var ids = studies.Select(s => cfg.EnqueueJob(u.Username, d.PacsId, d.InstanceId, rcp.Ae, s, seriesBy.TryGetValue(s, out var sl) ? sl.Distinct().ToList() : null)).ToList();
            core.Participants.TouchRecent(u.Username, d.InstanceId, rcp.Ae, DateTimeOffset.Now);
            var partial = seriesBy.Count; var seriesTotal = seriesBy.Values.Sum(l => l.Distinct().Count());
            cfg.Audit(u.Username, "odoslanie-zaradené", d.InstanceId, $"AE {rcp.Ae} · {ids.Count} štúdií" + (partial > 0 ? $", z toho {partial} s výberom sérií (spolu {seriesTotal} sérií)" : ""));
            core.Runner.Wake();
            return Results.Json(new { ok = true, sprava = $"Zaradených štúdií: {ids.Count}", ids });
        });

        // ---------- [ZMENA 0.8.0 AI] odoslanie do AI ----------
        user.MapPost("/ai/send", (HttpContext c, AiSendDto d) =>
        {
            var u = Current(c, core)!;
            if (!cfg.CanAi(u)) return Err("Odoslanie do AI nemáte povolené.", 403);
            if (d.StudyUids is not { Count: > 0 and <= 200 }) return Err("Vyberte 1 až 200 štúdií.");
            if (d.StudyUids.Any(s => !UidRx().IsMatch(s))) return Err("Neplatný identifikátor štúdie.");
            if (!cfg.HasAiAccess(u, d.PacsId, d.InstanceId)) return Err("Táto kombinácia zdroja a cieľa AI vám nie je pridelená.", 403);
            var inst = cfg.InstanceById(d.InstanceId)!;
            if (inst.Confirm && d.Confirmed != true) return Err("Odoslanie nebolo potvrdené. Potvrďte, že ste overili cieľ AI.");
            var studies = d.StudyUids.Distinct().ToList();
            var seriesBy = d.Series ?? [];
            foreach (var (st, list) in seriesBy)
            {
                if (!studies.Contains(st)) return Err("Výber sérií sa týka štúdie, ktorá nie je vybraná.");
                if (list is not { Count: > 0 and <= 1000 } || list.Any(x => !UidRx().IsMatch(x))) return Err("Neplatný výber sérií.");
            }
            var ids = studies.Select(s => cfg.EnqueueJob(u.Username, d.PacsId, d.InstanceId, inst.TestAe, s, seriesBy.TryGetValue(s, out var sl) ? sl.Distinct().ToList() : null)).ToList();
            var partial = seriesBy.Count; var seriesTotal = seriesBy.Values.Sum(l => l.Distinct().Count());
            cfg.Audit(u.Username, "odoslanie-ai-zaradené", d.InstanceId, $"AE {inst.TestAe} · {ids.Count} štúdií" + (partial > 0 ? $", z toho {partial} s výberom sérií (spolu {seriesTotal} sérií)" : ""));
            core.Runner.Wake();
            return Results.Json(new { ok = true, sprava = $"Zaradených štúdií: {ids.Count}", ids });
        });

        // Test cieľa AI pre používateľa s pridelením (C-ECHO na uloženú adresu).
        user.MapPost("/ai/echo", async (HttpContext c, AiEchoDto d, CancellationToken ct) =>
        {
            var u = Current(c, core)!;
            if (!cfg.HasAiAccess(u, d.PacsId, d.InstanceId)) return Err("Tento cieľ AI vám nie je pridelený.", 403);
            var inst = cfg.InstanceById(d.InstanceId)!;
            var ae = string.IsNullOrWhiteSpace(inst.CallingAe) ? cfg.GetSetting<GeneralSettings>("general").EffectiveAe : inst.CallingAe.Trim();
            return Op(await DicomOps.EchoAsync(new DicomPeer(inst.RouterHost!.Trim(), inst.RouterPort!.Value, inst.TestAe.Trim()), ae, ct, TimeSpan.FromSeconds(inst.TimeoutSec)));
        });

        // ---------- [ZMENA 0.8.0 NÁHĽAD] náhľad štúdií ----------
        var previews = app.Services.GetRequiredService<StudySender.Core.Preview.PreviewService>();

        (PacsSource? Pacs, IResult? Error) PreviewGate(HttpContext c, int pacsId, string? study, string? series = null, string? sop = null, bool needSeries = false, bool needSop = false)
        {
            var u = Current(c, core)!;
            if (!cfg.CanPreview(u)) return (null, Err("Náhľad štúdií nemáte povolený.", 403));
            if (!UidRx().IsMatch(study ?? "")) return (null, Err("Neplatný identifikátor štúdie."));
            if (needSeries && !UidRx().IsMatch(series ?? "")) return (null, Err("Neplatný identifikátor série."));
            if (needSop && !UidRx().IsMatch(sop ?? "")) return (null, Err("Neplatný identifikátor objektu."));
            if (!Allowed(u, core).Any(a => a.PacsId == pacsId)) return (null, Err("K tomuto zdroju nemáte prístup.", 403));
            var pacs = cfg.PacsById(pacsId);
            return pacs is { Active: true } ? (pacs, null) : (null, Err("Zdroj nie je dostupný."));
        }

        // Otvorenie náhľadu: zoznam sérií + záznam do denníka (len UID štúdie, nie meno).
        user.MapGet("/preview/open", async (HttpContext c, int pacsId, string studyUid, CancellationToken ct) =>
        {
            var (pacs, err) = PreviewGate(c, pacsId, studyUid); if (err is not null) return err;
            var u = Current(c, core)!;
            var (res, series) = await DicomOps.FindSeriesAsync(new DicomPeer(pacs!.Host, pacs.Port, pacs.Ae), cfg.GetSetting<GeneralSettings>("general").EffectiveAe, studyUid, ct);
            cfg.Audit(u.Username, "náhľad-štúdie", null, $"Zdroj {pacs.Name} · štúdia {studyUid}");
            var f = cfg.Features();
            return res.Ok ? Results.Json(new { series, auto = f.PreviewAutoThumbs, max = f.PreviewMaxImages }) : Err(res.Message, 502);
        });

        user.MapGet("/preview/instances", async (HttpContext c, int pacsId, string studyUid, string seriesUid, CancellationToken ct) =>
        {
            var (pacs, err) = PreviewGate(c, pacsId, studyUid, seriesUid, needSeries: true); if (err is not null) return err;
            var (res, items) = await DicomOps.FindInstancesAsync(new DicomPeer(pacs!.Host, pacs.Port, pacs.Ae), cfg.GetSetting<GeneralSettings>("general").EffectiveAe, studyUid, seriesUid, ct);
            if (!res.Ok) return Err(res.Message, 502);
            var max = cfg.Features().PreviewMaxImages;
            return Results.Json(new { items = items.Take(max).Select(i => i.SopUid), total = items.Count, truncated = items.Count > max });
        });

        async Task<(string? File, IResult? Error)> PreviewFile(HttpContext c, int pacsId, string studyUid, string seriesUid, string sop, CancellationToken ct)
        {
            var (pacs, err) = PreviewGate(c, pacsId, studyUid, seriesUid, sop, true, true); if (err is not null) return (null, err);
            try { return (await previews.EnsureAsync(pacs!, cfg.GetSetting<GeneralSettings>("general").EffectiveAe, studyUid, seriesUid, sop, ct), null); }
            catch (StudySender.Core.Preview.PreviewUnavailableException ex) { return (null, Err(ex.Message, 502)); }
        }
        IResult Unavailable(string m, string? typ = null) => Results.Json(new { chyba = m, typ }, statusCode: 415);

        user.MapGet("/preview/image", async (HttpContext c, int pacsId, string studyUid, string seriesUid, string sop, int? max, double? wc, double? ww, int? frame, CancellationToken ct) =>
        {
            var (file, err) = await PreviewFile(c, pacsId, studyUid, seriesUid, sop, ct); if (err is not null) return err;
            try
            {
                var kind = StudySender.Core.Preview.PreviewService.Classify(file!);
                if (kind != StudySender.Core.Preview.PreviewKind.Image) return Unavailable("Objekt nie je obraz.", kind.ToString().ToLowerInvariant());
                var img = previews.Render(file!, max ?? 512, wc, ww, frame ?? 0);
                c.Response.Headers["Cache-Control"] = "private, max-age=300";
                c.Response.Headers["X-Frames"] = img.Frames.ToString();
                c.Response.Headers["X-Window"] = $"{img.Wc:0.#};{img.Ww:0.#}";
                c.Response.Headers["X-Size"] = $"{img.Width}x{img.Height}";
                return Results.File(img.Png, "image/png");
            }
            catch (StudySender.Core.Preview.PreviewUnavailableException ex) { return Unavailable(ex.Message, "image"); }
        });

        user.MapGet("/preview/pdf", async (HttpContext c, int pacsId, string studyUid, string seriesUid, string sop, CancellationToken ct) =>
        {
            var (file, err) = await PreviewFile(c, pacsId, studyUid, seriesUid, sop, ct); if (err is not null) return err;
            try
            {
                var bytes = StudySender.Core.Preview.PreviewService.ReadPdf(file!);
                c.Response.Headers["X-Content-Type-Options"] = "nosniff";
                c.Response.Headers["Content-Disposition"] = "inline; filename=\"dokument.pdf\"";
                c.Response.Headers["Cache-Control"] = "private, max-age=300";
                return Results.File(bytes, "application/pdf");
            }
            catch (StudySender.Core.Preview.PreviewUnavailableException ex) { return Unavailable(ex.Message, "pdf"); }
        });

        user.MapGet("/preview/sr", async (HttpContext c, int pacsId, string studyUid, string seriesUid, string sop, CancellationToken ct) =>
        {
            var (file, err) = await PreviewFile(c, pacsId, studyUid, seriesUid, sop, ct); if (err is not null) return err;
            try { return Results.Json(StudySender.Core.Preview.PreviewService.ReadSr(file!)); }
            catch (StudySender.Core.Preview.PreviewUnavailableException ex) { return Unavailable(ex.Message, "sr"); }
        });

        user.MapGet("/jobs", (HttpContext c) =>
        {
            var u = Current(c, core)!;
            var rows = cfg.Jobs(u.Role == Roles.Admin ? null : u.Username);
            var instAll = cfg.Instances().ToDictionary(i => i.Id);
            var inst = instAll.ToDictionary(i => i.Key, i => i.Value.Name);
            var pacs = cfg.Pacs().ToDictionary(p => p.Id, p => p.Name);
            return Results.Json(rows.Select(j => new
            {
                j.Id, j.Created, j.User, pacs = pacs.GetValueOrDefault(j.PacsId, "?"), instance = inst.GetValueOrDefault(j.InstanceId, "?"), kind = instAll.TryGetValue(j.InstanceId, out var ik) ? ik.Kind.ToString() : "", j.RecipientAe,
                j.Status, j.Total, j.Sent, j.Message, j.Finished,
            }));
        });

        user.MapPost("/jobs/{id:long}/cancel", (HttpContext c, long id) =>
        {
            var u = Current(c, core)!;
            var j = cfg.Job(id);
            if (j is null) return Err("Úloha neexistuje.", 404);
            if (j.User != u.Username && u.Role != Roles.Admin) return Err("Cudzie úlohy nemožno rušiť.", 403);
            var ok = cfg.CancelWaiting(id, u.Username, u.Role == Roles.Admin) || (j.Status == "Prebieha" && core.Runner.Cancel(id));
            if (ok) cfg.Audit(u.Username, "zrušenie-prenosu", j.InstanceId, $"Úloha {id}");
            return ok ? Ok("Úloha zrušená.") : Err("Úlohu už nemožno zrušiť.");
        });

        // ---------- denník ----------
        user.MapGet("/journal", (HttpContext c, string? action, string? who) =>
        {
            var u = Current(c, core)!;
            var full = Roles.SeesFullJournal(u.Role);
            var rows = cfg.AuditRows(full ? (string.IsNullOrWhiteSpace(who) ? null : who) : u.Username, string.IsNullOrWhiteSpace(action) ? null : action);
            var inst = cfg.Instances().ToDictionary(i => i.Id, i => i.Name);
            return Results.Json(rows.Select(r => new { r.Time, r.User, r.Action, instance = r.InstanceId is { } i ? inst.GetValueOrDefault(i, "?") : "", r.Detail }));
        });

        user.MapGet("/journal.csv", (HttpContext c) =>
        {
            var u = Current(c, core)!;
            if (!Roles.SeesFullJournal(u.Role)) return Err("Export denníka nemáte povolený.", 403);
            var sb = new StringBuilder("﻿Čas;Používateľ;Akcia;Služba;Detail\r\n");
            var inst = cfg.Instances().ToDictionary(i => i.Id, i => i.Name);
            foreach (var r in cfg.AuditRows(null, null, 100_000))
                sb.Append($"{r.Time:yyyy-MM-dd HH:mm:ss};{Csv(r.User)};{Csv(r.Action)};{Csv(r.InstanceId is { } i ? inst.GetValueOrDefault(i, "?") : "")};{Csv(r.Detail)}\r\n");
            cfg.Audit(u.Username, "export-denníka", null, "");
            return Results.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", "dennik.csv");
        });

        MapAdmin(admin, core, flog, log);
    }

    private static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    private static void MapAdmin(RouteGroupBuilder admin, AppCore core, FileLoggerProvider flog, ILogger log)
    {
        var cfg = core.Config;
        string Who(HttpContext c) => c.User.Identity?.Name ?? "?";

        // --- PACS zdroje ---
        admin.MapGet("/pacs", () => Results.Json(cfg.Pacs()));
        admin.MapPost("/pacs", (HttpContext c, PacsSource p) => { var r = cfg.SavePacs(p); if (r.Ok) cfg.Audit(Who(c), "pacs-uložený", null, p.Name); return Op(r); });
        admin.MapDelete("/pacs/{id:int}", (HttpContext c, int id) => { cfg.DeletePacs(id); cfg.Audit(Who(c), "pacs-zmazaný", null, $"#{id}"); return Ok("PACS zmazaný."); });
        admin.MapPost("/pacs/{id:int}/echo", async (int id, CancellationToken ct) =>
        {
            var p = cfg.PacsById(id); if (p is null) return Err("PACS neexistuje.", 404);
            return Op(await DicomOps.EchoAsync(new DicomPeer(p.Host, p.Port, p.Ae), cfg.GetSetting<GeneralSettings>("general").EffectiveAe, ct));
        });

        // --- [ZMENA 0.8.0 AI] vypínače a oprávnenia (AI, náhľad) ---
        admin.MapGet("/features", () => Results.Json(cfg.Features()));
        admin.MapPut("/features", (HttpContext c, FeatureSettings f) =>
        {
            var old = cfg.Features();
            var r = cfg.SaveFeatures(f);
            if (r.Ok) cfg.Audit(Who(c), "nastavenia-uložené", null, $"AI {(f.AiEnabled ? "zapnuté" : "vypnuté")}, náhľad {(f.PreviewEnabled ? "zapnutý" : "vypnutý")}" + (old.AiEnabled != f.AiEnabled || old.PreviewEnabled != f.PreviewEnabled ? " (zmena vypínača)" : ""));
            return Op(r);
        });

        // Test cieľa AI podľa hodnôt vo formulári (bez uloženia).
        admin.MapPost("/ai/echo", async (AiEchoTestDto d, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(d.Host) || d.Port is not > 0 and <= 65535 || string.IsNullOrWhiteSpace(d.CalledAe) || !AeRules.IsValid(d.CalledAe.Trim())) return Err("Vyplňte adresu, port a AE title cieľa.");
            var ae = string.IsNullOrWhiteSpace(d.CallingAe) ? cfg.GetSetting<GeneralSettings>("general").EffectiveAe : d.CallingAe.Trim();
            return Op(await DicomOps.EchoAsync(new DicomPeer(d.Host.Trim(), d.Port.Value, d.CalledAe.Trim()), ae, ct, TimeSpan.FromSeconds(Math.Clamp(d.TimeoutSec ?? 60, 5, 600))));
        });

        // --- inštancie ---
        admin.MapGet("/instances", () => Results.Json(cfg.Instances().Select(i => new { inst = i, active = core.Participants.CountActive(i.Id), last = core.Participants.GetRuns(i.Id, 1).FirstOrDefault() })));
        admin.MapPost("/instances", (HttpContext c, ServiceInstance s) => { var r = cfg.SaveInstance(s); if (r.Ok) cfg.Audit(Who(c), "služba-uložená", null, s.Name); return Op(r); });
        admin.MapDelete("/instances/{id:int}", (HttpContext c, int id) => { cfg.DeleteInstance(id); core.ParticipantService.Clear(id, true); cfg.Audit(Who(c), "služba-zmazaná", null, $"#{id}"); return Ok("Služba zmazaná."); });
        admin.MapPost("/instances/{id:int}/echo", async (int id, CancellationToken ct) =>
        {
            var inst = cfg.InstanceById(id); if (inst is null) return Err("Služba neexistuje.", 404);
            if (inst.Kind == ServiceKind.Ai)
            {
                // [ZMENA 0.8.0 AI] Cieľ AI: C-ECHO priamo na uloženú adresu, port a AE title cieľa.
                if (string.IsNullOrWhiteSpace(inst.RouterHost) || inst.RouterPort is null || string.IsNullOrWhiteSpace(inst.TestAe)) return Err("Vyplňte adresu, port a AE title cieľa a uložte ho.");
                var aeAi = string.IsNullOrWhiteSpace(inst.CallingAe) ? cfg.GetSetting<GeneralSettings>("general").EffectiveAe : inst.CallingAe.Trim();
                return Op(await DicomOps.EchoAsync(new DicomPeer(inst.RouterHost!.Trim(), inst.RouterPort.Value, inst.TestAe.Trim()), aeAi, ct, TimeSpan.FromSeconds(inst.TimeoutSec)));
            }
            if (string.IsNullOrWhiteSpace(inst.TestAe)) return Err("Nastavte testovací AE (napr. test1.epweb) a uložte službu.");
            var rcp = core.Participants.Get(id, inst.TestAe) ?? new Participant(inst.TestAe, inst.TestAe, inst.TestAe, "", null, null, true, true, Origin.Manual, "", DateTimeOffset.Now);
            var addr = AddressResolver.Resolve(rcp, new InstanceNetwork(inst.Mode, inst.RouterHost, inst.RouterPort));
            if (!addr.Ok) return Err(addr.Error!);
            var ae = string.IsNullOrWhiteSpace(inst.CallingAe) ? cfg.GetSetting<GeneralSettings>("general").EffectiveAe : inst.CallingAe;
            var res = await DicomOps.EchoAsync(new DicomPeer(addr.Endpoint!.Host, addr.Endpoint.Port, inst.TestAe), ae, ct);
            var src = inst.Mode == AddressMode.Fixed ? "pevná adresa služby" : (string.IsNullOrWhiteSpace(rcp.Host) ? "záložná adresa služby (testovací AE nie je v zozname účastníkov s adresou)" : "adresa zo zoznamu účastníkov");
            return Op(res.Ok ? OpResult.Success($"{res.Message} · {src}") : OpResult.Fail($"{res.Message} · {src}"));
        });

        // --- účastníci ---
        admin.MapGet("/instances/{id:int}/participants", (int id, string? q, string? origin, string? state, int? page) =>
        {
            var nq = Text.Normalize(q?.Trim());
            IEnumerable<Participant> rows = core.Participants.GetAll(id);
            if (nq.Length > 0) rows = rows.Where(p => Text.Normalize($"{p.Name} {p.Short} {p.City} {p.Ae}").Contains(nq));
            if (origin == "manual") rows = rows.Where(p => p.IsManual);
            if (origin == "list") rows = rows.Where(p => !p.IsManual);
            if (state == "active") rows = rows.Where(p => p.Active);
            if (state == "inactive") rows = rows.Where(p => !p.Active);
            var all = rows.OrderBy(p => Text.Normalize(p.Name), StringComparer.Ordinal).ToList();
            var skip = Math.Max(0, (page ?? 0)) * 100;
            return Results.Json(new { total = all.Count, rows = all.Skip(skip).Take(100).Select(p => new { p.Ae, p.Name, p.City, p.Host, p.Port, p.Active, p.Accept, origin = p.Origin.ToString(), p.Note, p.Updated }) });
        });
        admin.MapGet("/instances/{id:int}/runs", (int id) => Results.Json(core.Participants.GetRuns(id)));
        admin.MapGet("/instances/{id:int}/history", (int id) => Results.Json(core.Participants.GetHistory(id)));

        admin.MapPost("/instances/{id:int}/sync", async (HttpContext c, int id, CancellationToken ct) =>
        {
            var inst = cfg.InstanceById(id); if (inst is null) return Err("Služba neexistuje.", 404);
            var r = await core.SyncFromUrlAsync(inst, ct);
            cfg.Audit(Who(c), "synchronizácia", id, r.Message);
            if (!r.Ok) await core.NotifyAsync("sync", $"Synchronizácia zlyhala: {inst.Name}", r.Message);
            return r.Ok ? Ok(r.Message, r) : Err(r.Message);
        });
        admin.MapPost("/instances/{id:int}/upload", async (HttpContext c, int id) =>
        {
            using var ms = new MemoryStream(); await c.Request.Body.CopyToAsync(ms);
            var r = core.ParticipantService.ApplyList(id, ms.ToArray(), fromFile: true);
            cfg.Audit(Who(c), "načítanie-xml", id, r.Message);
            return r.Ok ? Ok(r.Message, r) : Err(r.Message);
        });
        admin.MapPost("/instances/{id:int}/csv", (HttpContext c, int id, CsvDto d) =>
        {
            var r = core.ParticipantService.ImportCsv(id, d.Text ?? "");
            cfg.Audit(Who(c), "import-csv", id, r.Message);
            return Results.Json(new { ok = r.Errors.Count == 0, sprava = r.Message, chyby = r.Errors });
        });
        admin.MapGet("/instances/{id:int}/csv", (int id) =>
            Results.File(Encoding.UTF8.GetBytes(ParticipantCsv.Export(core.Participants.GetAll(id))), "text/csv; charset=utf-8", "ucastnici.csv"));
        admin.MapPost("/instances/{id:int}/manual", (HttpContext c, int id, ParticipantInput p) => { var r = core.ParticipantService.AddManual(id, p); if (r.Ok) cfg.Audit(Who(c), "účastník-pridaný", id, $"AE {p.Ae}"); return Op(r); });
        admin.MapPut("/instances/{id:int}/manual", (HttpContext c, int id, ParticipantInput p) => { var r = core.ParticipantService.UpdateManual(id, p); if (r.Ok) cfg.Audit(Who(c), "účastník-upravený", id, $"AE {p.Ae}"); return Op(r); });
        admin.MapDelete("/instances/{id:int}/manual/{ae}", (HttpContext c, int id, string ae) => { var r = core.ParticipantService.DeleteManual(id, ae); if (r.Ok) cfg.Audit(Who(c), "účastník-odstránený", id, $"AE {ae}"); return Op(r); });
        admin.MapPost("/instances/{id:int}/clear", (HttpContext c, int id, ClearDto d) =>
        {
            if (d.Confirm != "VYMAZAŤ") return Err("Na potvrdenie napíšte VYMAZAŤ.");
            var n = core.ParticipantService.Clear(id, d.IncludeManual);
            cfg.Audit(Who(c), "vymazanie-databázy", id, $"Odstránených {n} záznamov" + (d.IncludeManual ? " (vrátane ručných)" : ""));
            return Ok($"Odstránených záznamov: {n}");
        });

        // --- používatelia ---
        admin.MapGet("/users", () => Results.Json(cfg.Users().Select(u => new { user = u, access = cfg.AccessOf(u.Id), lang = cfg.UserLang(u.Id) })));
        admin.MapPost("/users", (HttpContext c, UserDto d) =>
        {
            var r = cfg.SaveUser(new AppUser(d.Id, d.Username ?? "", d.Display ?? "", d.Role ?? "", d.Id == 0 ? "local" : (cfg.UserById(d.Id)?.Source ?? "local"), d.Active, null, d.AiPerm, d.PreviewPerm), d.Password);
            if (r.Ok) { var id = d.Id != 0 ? d.Id : cfg.UserByName(d.Username ?? "")!.Id; if (d.Access is not null) cfg.SetAccess(id, d.Access); if (d.Lang is not null) cfg.SetUserLang(id, d.Lang); cfg.Audit(Who(c), "používateľ-uložený", null, d.Username ?? ""); }
            return Op(r);
        });
        admin.MapDelete("/users/{id:int}", (HttpContext c, int id) => { var r = cfg.DeleteUser(id); if (r.Ok) cfg.Audit(Who(c), "používateľ-zmazaný", null, $"#{id}"); return Op(r); });

        // --- všeobecné, SMTP, LDAP ---
        admin.MapGet("/general", () => Results.Json(cfg.GetSetting<GeneralSettings>("general")));
        admin.MapPut("/general", (HttpContext c, GeneralSettings g) =>
        {
            if (!AeRules.IsValid(g.LocalAe)) return Err("AE Title služby je neplatný (1–16 znakov ASCII).");
            if (g.StoreBatch is < 1 or > 5000) return Err("Dávka C-STORE musí byť 1–5000.");
            if (g.MoveScpPort is < 0 or > 65535) return Err("Port SCP musí byť 0–65535.");
            if (string.IsNullOrWhiteSpace(g.CacheDir)) g.CacheDir = Path.Combine(core.Paths.Data, "cache");
            Directory.CreateDirectory(g.CacheDir);
            cfg.SetSetting("general", g); cfg.Audit(Who(c), "nastavenia-uložené", null, "všeobecné");
            return Ok("Uložené. Zmena portu SCP sa prejaví po reštarte služby.");
        });

        admin.MapGet("/smtp", () => { var s = cfg.GetSetting<SmtpSettings>("smtp"); var hasPw = !string.IsNullOrEmpty(s.Password); s.Password = ""; return Results.Json(new { s, hasPassword = hasPw }); });
        admin.MapPut("/smtp", (HttpContext c, SmtpSettings s) =>
        {
            var old = cfg.GetSetting<SmtpSettings>("smtp");
            s.Password = string.IsNullOrEmpty(s.Password) ? old.Password : core.Secrets.Protect(s.Password);
            cfg.SetSetting("smtp", s); cfg.Audit(Who(c), "nastavenia-uložené", null, "SMTP");
            return Ok("Nastavenia notifikácií uložené.");
        });
        admin.MapPost("/smtp/test", async (HttpContext c, SmtpTestDto d, CancellationToken ct) =>
        {
            var saved = cfg.GetSetting<SmtpSettings>("smtp");
            var s = d.Settings ?? saved;
            s.Password = d.Settings is not null && !string.IsNullOrEmpty(d.Settings.Password) ? core.Secrets.Protect(d.Settings.Password) : saved.Password;
            var to = string.IsNullOrWhiteSpace(d.To) ? s.Recipients : [d.To.Trim()];
            var r = await core.Notifier.SendAsync("[Via.Imagia Teleradiology Gateway] Skúšobná správa", "Skúšobná správa z administrácie služby Via.Imagia Teleradiology Gateway.", to, s, ct);
            cfg.Audit(Who(c), "test-smtp", null, r.Message);
            return Op(r);
        });

        admin.MapGet("/ldap", () => { var s = cfg.GetSetting<LdapSettings>("ldap"); var hasPw = !string.IsNullOrEmpty(s.BindPassword); s.BindPassword = ""; return Results.Json(new { s, hasPassword = hasPw }); });
        admin.MapPut("/ldap", (HttpContext c, LdapSettings s) =>
        {
            var old = cfg.GetSetting<LdapSettings>("ldap");
            s.BindPassword = string.IsNullOrEmpty(s.BindPassword) ? old.BindPassword : core.Secrets.Protect(s.BindPassword);
            cfg.SetSetting("ldap", s); cfg.Audit(Who(c), "nastavenia-uložené", null, "AD/LDAP");
            return Ok("Nastavenia AD/LDAP uložené.");
        });
        admin.MapPost("/ldap/test", (LoginDto d) =>
        {
            var s = cfg.GetSetting<LdapSettings>("ldap"); s.Enabled = true;
            var (u, err) = LdapAuth.Authenticate(s, d.Username ?? "", d.Password ?? "", core.Trust, core.Secrets.Unprotect);
            return u is not null ? Ok($"Prihlásenie funguje. Rola: {u.Role}.") : Err(err ?? "Nesprávne meno alebo heslo.");
        });

        // --- server: port, certifikáty ---
        admin.MapGet("/server", (IConfiguration conf) =>
        {
            var cur = core.Cert.Current;
            return Results.Json(new
            {
                port = cfg.GetSetting<ServerSettings>("server").Port is var p and > 0 ? p : conf.GetValue("Server:Port", 8449),
                firewall = cfg.GetSetting<ServerSettings>("server").ManageFirewall ?? conf.GetValue<bool?>("Server:Firewall") ?? (OperatingSystem.IsWindows() && Firewall.Exists()), https = cur is not null, cert = cur is null ? null : CertTools.Info(cur),
                pendingCsr = File.Exists(core.Paths.PendingKey), trusted = core.Trust.List(), os = OperatingSystem.IsWindows() ? "windows" : "iné",
            });
        });
        admin.MapPut("/server/port", (HttpContext c, ServerSettings s) =>
        {
            if (!AeRules.IsValidPort(s.Port)) return Err("Port musí byť v rozsahu 1–65535.");
            var general = cfg.GetSetting<GeneralSettings>("general");
            if (s.Port == general.MoveScpPort) return Err("Port webu nesmie byť rovnaký ako port SCP pre C-MOVE.");
            cfg.SetSetting("server", s); cfg.Audit(Who(c), "port-zmenený", null, s.Port.ToString());
            log.LogInformation("Port webu zmenený na {Port} (používateľ {User})", s.Port, Who(c));
            // Pravidlo firewallu sa prepíše hneď, aby bolo nový port dostupný po reštarte.
            var msg = "Port uložený. Prejaví sa po reštarte služby.";
            if (s.ManageFirewall == true && OperatingSystem.IsWindows())
            {
                var fw = Firewall.Ensure(Firewall.WebRule, s.Port);
                if (general.MoveScpPort > 0) Firewall.Ensure(Firewall.ScpRule, general.MoveScpPort);
                log.LogInformation("Firewall: {Msg}", fw.Message);
                msg += fw.Ok ? " Pravidlo firewallu bolo prepísané na nový port." : " " + fw.Message;
            }
            else if (s.ManageFirewall == false && OperatingSystem.IsWindows()) { Firewall.Ensure(Firewall.WebRule, 0); Firewall.Ensure(Firewall.ScpRule, 0); msg += " Pravidlo firewallu bolo odstránené."; }
            return Ok(msg);
        });
        admin.MapGet("/log", (int? lines) => Results.Json(new { text = flog.Tail(Math.Clamp(lines ?? 300, 10, 2000)) }));
        admin.MapGet("/log/download", () => System.IO.File.Exists(flog.File_)
            ? Results.File(new FileStream(flog.File_, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite), "text/plain; charset=utf-8", "studysender-app.log")
            : Err("Log zatiaľ neexistuje.", 404));
        admin.MapPost("/server/cert/pfx", (HttpContext c, PfxDto d) =>
        {
            byte[] data; try { data = Convert.FromBase64String(d.DataBase64 ?? ""); } catch (FormatException) { return Err("Súbor sa nepodarilo načítať."); }
            var (cert, error) = CertTools.LoadPfx(data, d.Password);
            if (cert is null) return Err(error!);
            return InstallCert(core, cert, Who(c), "nahratý súbor PFX");
        });
        admin.MapPost("/server/cert/selfsigned", (HttpContext c, HostDto d) =>
        {
            if (string.IsNullOrWhiteSpace(d.Hostname)) return Err("Zadajte názov servera.");
            return InstallCert(core, CertTools.CreateSelfSigned(d.Hostname.Trim()), Who(c), "self-signed");
        });
        admin.MapPost("/server/cert/csr", (HttpContext c, HostDto d) =>
        {
            if (string.IsNullOrWhiteSpace(d.Hostname)) return Err("Zadajte názov servera.");
            var pem = CertTools.CreateCsr(d.Hostname.Trim(), d.Dns ?? [], core.Paths.PendingKey);
            cfg.Audit(Who(c), "certifikát-csr", null, d.Hostname.Trim());
            return Ok("Žiadosť (CSR) vytvorená.", new { csr = pem });
        });
        admin.MapPost("/server/cert/import", (HttpContext c, PemDto d) =>
        {
            var (cert, error) = CertTools.ImportSigned(d.Pem ?? "", core.Paths.PendingKey);
            if (cert is null) return Err(error!);
            var r = InstallCert(core, cert, Who(c), "podpísaný certifikát z CSR");
            try { File.Delete(core.Paths.PendingKey); } catch { }
            return r;
        });
        admin.MapPost("/server/trust", (HttpContext c, PfxDto d) =>
        {
            byte[] data; try { data = Convert.FromBase64String(d.DataBase64 ?? ""); } catch (FormatException) { return Err("Súbor sa nepodarilo načítať."); }
            var (ok, msg) = core.Trust.Add(data, d.FileName ?? "x.crt");
            if (ok) cfg.Audit(Who(c), "dôveryhodná-ca-pridaná", null, msg);
            return ok ? Ok(msg) : Err(msg);
        });
        admin.MapDelete("/server/trust/{thumb}", (HttpContext c, string thumb) => core.Trust.Remove(thumb) ? Ok("Odstránené.") : Err("Nenájdené.", 404));
        admin.MapPost("/server/restart", (HttpContext c) =>
        {
            cfg.Audit(Who(c), "reštart-služby", null, "");
            _ = Task.Run(async () =>
            {
                await Task.Delay(800);
                if (OperatingSystem.IsWindows())
                    Process.Start(new ProcessStartInfo("cmd.exe", "/c timeout /t 2 /nobreak >nul & net stop StudySender & net start StudySender") { CreateNoWindow = true, UseShellExecute = false });
                else Environment.Exit(0);
            });
            return Ok("Služba sa reštartuje. Obnovte stránku o niekoľko sekúnd.");
        });
    }

    private static IResult InstallCert(AppCore core, System.Security.Cryptography.X509Certificates.X509Certificate2 cert, string who, string source)
    {
        // Uložíme PFX s náhodným heslom, ktoré je v nastaveniach šifrované.
        var pwd = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(core.Paths.UiPfx, cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx, pwd));
        var cs = new CertSettings { Path = core.Paths.UiPfx, Password = core.Secrets.Protect(pwd) };
        core.Config.SetSetting("cert", cs);
        core.Cert.Set(cert);
        core.Config.Audit(who, "certifikát-vymenený", null, $"{source} · platí do {cert.NotAfter:d.M.yyyy}");
        return Ok("Certifikát bol nainštalovaný a používa sa ihneď. Ak bola služba dosiaľ bez HTTPS, reštartujte ju.", CertTools.Info(cert));
    }
}

public sealed record SetupDto(string? Username, string? Display, string? Password, string? Code);
public sealed record LoginDto(string? Username, string? Password);
public sealed record PasswordDto(string? Old, string? New);
public sealed record StudySearchDto(int PacsId, string? PatientName, string? PatientId, string? DateFrom, string? DateTo, string? Modality, string? Accession);
public sealed record FavDto(int Instance, string? Ae);
public sealed record SendDto(int PacsId, int InstanceId, string? RecipientAe, List<string>? StudyUids, bool? Confirmed, Dictionary<string, List<string>>? Series = null);
public sealed record AiSendDto(int PacsId, int InstanceId, List<string>? StudyUids, bool? Confirmed, Dictionary<string, List<string>>? Series = null);
public sealed record AiEchoDto(int PacsId, int InstanceId);
public sealed record AiEchoTestDto(string? Host, int? Port, string? CalledAe, string? CallingAe, int? TimeoutSec);
public sealed record CsvDto(string? Text);
public sealed record ClearDto(bool IncludeManual, string? Confirm);
public sealed record UserDto(int Id, string? Username, string? Display, string? Role, bool Active, string? Password, List<AccessPair>? Access, string? Lang = null, bool? AiPerm = null, bool? PreviewPerm = null);
public sealed record LangDto(string? Lang);
public sealed record SmtpTestDto(SmtpSettings? Settings, string? To);
public sealed record PfxDto(string? FileName, string? DataBase64, string? Password);
public sealed record HostDto(string? Hostname, List<string>? Dns);
public sealed record PemDto(string? Pem);
