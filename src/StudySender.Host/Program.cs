using System.Net;
using Microsoft.AspNetCore.Authentication;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using StudySender.Core.Config;
using StudySender.Core.Notify;
using StudySender.Core.Security;
using StudySender.Core.Storage;
using StudySender.Core.Sync;
using StudySender.Core.Transfer;
using StudySender.Core.Dicom;
using StudySender.Host;

// Dáta: %ProgramData%\StudySender (alebo STUDYSENDER_DATA). Konfigurácia: appsettings.json + settings.json v priečinku dát.
var dataDir = Environment.GetEnvironmentVariable("STUDYSENDER_DATA")
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StudySender");
// [ZMENA 0.5.2 SLUŽBA 1053] Služba Windows štartuje s aktuálnym priečinkom System32. Pracovný priečinok a koreň obsahu nastavíme na priečinok aplikácie
// a neošetrenú chybu pri štarte zapíšeme do <dáta>\logs\startup-error.log (inak by SCM hlásil len chybu 1053).
Directory.SetCurrentDirectory(AppContext.BaseDirectory);
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    try { Directory.CreateDirectory(Path.Combine(dataDir, "logs")); File.AppendAllText(Path.Combine(dataDir, "logs", "startup-error.log"), $"{DateTime.Now:s} {e.ExceptionObject}\n"); } catch { }
};
var paths = new AppPaths(dataDir);
Directory.CreateDirectory(paths.Data); Directory.CreateDirectory(paths.Certs); Directory.CreateDirectory(paths.Trusted);

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Host.UseWindowsService(o => o.ServiceName = "StudySender");
builder.Configuration.AddJsonFile(Path.Combine(dataDir, "settings.json"), optional: true, reloadOnChange: false);
// Log do súboru <dáta>\logs\app.log (rotácia 5 MB × 5). Nezapisujú sa údaje o pacientoch.
var fileLog = new FileLoggerProvider(Path.Combine(dataDir, "logs"));
builder.Logging.ClearProviders();
builder.Logging.AddProvider(fileLog);
if (Environment.UserInteractive) builder.Logging.AddConsole();
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning).AddFilter("System", LogLevel.Warning).AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);
builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel.Https", LogLevel.Debug); // chyby vyjednávania TLS do app.log
builder.Services.AddSingleton(fileLog);

var dp = builder.Services.AddDataProtection().SetApplicationName("StudySender").PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys")));
if (OperatingSystem.IsWindows()) dp.ProtectKeysWithDpapi(protectToLocalMachine: true);

// --- jadro ---
var db = new Db(Path.Combine(dataDir, "studysender.db"));
var config = new ConfigStore(db);
var pstore = ParticipantStore.Open(Path.Combine(dataDir, "studysender.db"));
var trust = new TrustStore(paths.Trusted);
var certHolder = new CertHolder();
var general = config.GetSetting<GeneralSettings>("general");
if (string.IsNullOrWhiteSpace(general.CacheDir)) { general.CacheDir = Path.Combine(dataDir, "cache"); config.SetSetting("general", general); }
Directory.CreateDirectory(general.CacheDir);
CacheScp.CacheRoot = general.CacheDir;

builder.Services.AddSingleton(db).AddSingleton(config).AddSingleton(pstore).AddSingleton(trust).AddSingleton(certHolder).AddSingleton(paths);
builder.Services.AddSingleton<SecretBox>();
builder.Services.AddSingleton(sp => new SetupGate(paths, config, sp.GetRequiredService<ILoggerFactory>().CreateLogger("Prvé nastavenie")));
builder.Services.AddSingleton(sp => new ParticipantService(sp.GetRequiredService<ParticipantStore>()));
builder.Services.AddSingleton(sp => new Notifier(sp.GetRequiredService<ConfigStore>(), trust, sp.GetRequiredService<SecretBox>().Unprotect));
builder.Services.AddSingleton<TransferEngine>();
builder.Services.AddSingleton<StudySender.Core.Preview.PreviewService>();   // [ZMENA 0.8.0 NÁHĽAD]
builder.Services.AddSingleton<AppCore>(sp =>
{
    var core = default(AppCore);
    var tlog = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Prenos");
    var runner = new JobRunner(config, sp.GetRequiredService<TransferEngine>(), async (job, outcome) =>
    {
        if (core is null) return;
        var inst = config.InstanceById(job.InstanceId)?.Name ?? "?";
        if (outcome.Ok) tlog.LogInformation("Úloha {Job}: odoslané ({Inst}, príjemca {Ae}, {Count} objektov, používateľ {User})", job.Id, inst, job.RecipientAe, outcome.Sent, job.User);
        else tlog.LogWarning("Úloha {Job}: zlyhala ({Inst}, príjemca {Ae}, používateľ {User}): {Msg}", job.Id, inst, job.RecipientAe, job.User, outcome.Message);
        if (outcome.Ok) await core.NotifyAsync("transfer-ok", $"Odoslané: {inst}", $"Príjemca {job.RecipientAe}, {outcome.Sent} objektov, používateľ {job.User}.");
        else await core.NotifyAsync("transfer-error", $"Chyba prenosu: {inst}", $"Príjemca {job.RecipientAe}, používateľ {job.User}.\n{outcome.Message}");
    });
    core = new AppCore(db, config, pstore, sp.GetRequiredService<ParticipantService>(), trust, sp.GetRequiredService<Notifier>(), sp.GetRequiredService<SecretBox>(), certHolder, paths, runner);
    return core;
});
builder.Services.AddHostedService<QueueWorker>().AddHostedService<Scheduler>();

// --- certifikát a port ---
var cs = config.GetSetting<CertSettings>("cert");
var secretsProbe = new SecretBox(DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(dataDir, "keys")), o => o.SetApplicationName("StudySender")));
if (!string.IsNullOrEmpty(cs.Path) && File.Exists(cs.Path)) { var (c, _) = CertTools.LoadPfx(File.ReadAllBytes(cs.Path), secretsProbe.Unprotect(cs.Password)); certHolder.Set(c); }
var cfgPath = builder.Configuration["Server:CertificatePath"];
if (certHolder.Current is null && !string.IsNullOrWhiteSpace(cfgPath) && File.Exists(cfgPath))
{ var (c, _) = CertTools.LoadPfx(File.ReadAllBytes(cfgPath), builder.Configuration["Server:CertificatePassword"]); certHolder.Set(c); }

var port = config.GetSetting<ServerSettings>("server").Port;
if (port == 0) port = builder.Configuration.GetValue("Server:Port", 8449);
builder.WebHost.ConfigureKestrel(k =>
{
    k.AddServerHeader = false;
    k.ListenAnyIP(port, o =>
    {
        if (certHolder.Current is not null)
            o.UseHttps(new HttpsConnectionAdapterOptions { ServerCertificateSelector = (_, _) => certHolder.Current });
    });
    if (general.MoveScpPort > 0) { /* SCP pre C-MOVE zálohu beží samostatne (pozri nižšie) */ }
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "ss.auth"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = certHolder.Current is not null ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    o.ExpireTimeSpan = TimeSpan.FromHours(12); o.SlidingExpiration = true;
    o.Events.OnValidatePrincipal = async ctx =>
    {
        // Pri každej požiadavke overíme, že účet existuje, je aktívny a má tú istú rolu (zmeny sa prejavia hneď).
        var c = ctx.HttpContext.RequestServices.GetRequiredService<AppCore>();
        var u = int.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? c.Config.UserById(id) : null;
        if (u is not { Active: true }) { ctx.RejectPrincipal(); await ctx.HttpContext.SignOutAsync(); return; }
        if (ctx.Principal?.FindFirstValue(ClaimTypes.Role) != u.Role)
            ctx.ReplacePrincipal(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, u.Id.ToString()), new Claim(ClaimTypes.Name, u.Username), new Claim(ClaimTypes.Role, u.Role)], CookieAuthenticationDefaults.AuthenticationScheme)));
    };
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("Admin", p => p.RequireRole(Roles.Admin));
    o.AddPolicy("Sender", p => p.RequireAssertion(c => Roles.All.Any(r => c.User.IsInRole(r) && Roles.CanSend(r))));
    o.AddPolicy("User", p => p.RequireAuthenticatedUser());
});

var app = builder.Build();
var core = app.Services.GetRequiredService<AppCore>();
var startLog = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Štart");
startLog.LogInformation("Služba sa spúšťa. Port {Port}, HTTPS: {Https}, dáta: {Data}", port, certHolder.Current is not null ? "áno" : "NIE", dataDir);
app.Services.GetRequiredService<SetupGate>().Prepare();
app.Services.GetRequiredService<StudySender.Core.Preview.PreviewService>().Purge();   // [ZMENA 0.8.0 NÁHĽAD] zvyšky náhľadov z predchádzajúceho behu

// Pravidlo firewallu vždy zodpovedá aktuálnemu portu (po zmene portu aj po aktualizácii).
var srv = config.GetSetting<ServerSettings>("server");
var manageFw = srv.ManageFirewall ?? builder.Configuration.GetValue<bool?>("Server:Firewall") ?? (OperatingSystem.IsWindows() && Firewall.Exists());
if (manageFw && OperatingSystem.IsWindows())
    _ = Task.Run(() =>
    {
        var r = Firewall.Ensure(Firewall.WebRule, port);
        if (general.MoveScpPort > 0) Firewall.Ensure(Firewall.ScpRule, general.MoveScpPort);
        startLog.LogInformation("Firewall: {Msg}", r.Message);
    });

// SCP pre C-MOVE (voliteľné)
if (general.MoveScpPort > 0)
    FellowOakDicom.Network.DicomServerFactory.Create<CacheScp>(general.MoveScpPort);

app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["X-Content-Type-Options"] = "nosniff"; h["X-Frame-Options"] = "DENY"; h["Referrer-Policy"] = "no-referrer";
    h["Content-Security-Policy"] = "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; frame-ancestors 'none'";
    if (ctx.Request.Path.StartsWithSegments("/api") && !HttpMethods.IsGet(ctx.Request.Method) && ctx.Request.Headers["X-Requested-With"] != "StudySender")
    { ctx.Response.StatusCode = 400; await ctx.Response.WriteAsJsonAsync(new { chyba = "Neplatná požiadavka." }); return; }
    await next();
});
app.UseExceptionHandler(e => e.Run(async ctx =>
{
    var ex = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError(ex, "Neošetrená chyba pri {Method} {Path}", ctx.Request.Method, ctx.Request.Path.Value);
    ctx.Response.StatusCode = 500;
    if (ctx.Request.Path.StartsWithSegments("/api")) await ctx.Response.WriteAsJsonAsync(new { chyba = "Vnútorná chyba servera. Podrobnosti sú v logu služby." });
}));
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

Api.Map(app, core);
app.Run();

public partial class Program;
