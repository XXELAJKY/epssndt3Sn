using System.Security.Cryptography.X509Certificates;
using StudySender.Core.Storage;

// Konfigurácia: appsettings.json (predvolené) + %ProgramData%\StudySender\settings.json (zapisuje inštalátor a admin rozhranie).
var dataDir = Environment.GetEnvironmentVariable("STUDYSENDER_DATA")
              ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "StudySender");
Directory.CreateDirectory(dataDir);

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseWindowsService(o => o.ServiceName = "StudySender");
builder.Configuration.AddJsonFile(Path.Combine(dataDir, "settings.json"), optional: true, reloadOnChange: false);

var port = builder.Configuration.GetValue("Server:Port", 8449);
var certPath = builder.Configuration["Server:CertificatePath"];
var certPassword = builder.Configuration["Server:CertificatePassword"];

builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(port, listen =>
    {
        if (!string.IsNullOrWhiteSpace(certPath) && File.Exists(certPath))
            listen.UseHttps(X509CertificateLoader.LoadPkcs12FromFile(certPath, certPassword));
    });
});

builder.Services.AddSingleton(_ => ParticipantStore.Open(Path.Combine(dataDir, "studysender.db")));

var app = builder.Build();

app.MapGet("/api/health", () => Results.Ok(new { stav = "ok", verzia = "0.1.0" }));
app.MapGet("/", () => Results.Content(
    "<!doctype html><meta charset=utf-8><title>Odosielanie štúdií</title><h1>Odosielanie štúdií</h1><p>Služba beží.</p>",
    "text/html; charset=utf-8"));

app.Run();
