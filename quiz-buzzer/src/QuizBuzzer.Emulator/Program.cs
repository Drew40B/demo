using QuizBuzzer.Emulator;
using QuizBuzzer.Emulator.Components;
using QuizBuzzer.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddShortLogs();
builder.Services.AddHealthChecks();
builder.Services.AddCertificates();
builder.Services.AddEncryptedPort();
builder.Services.AddEmulatedBuzzers();
builder.Services.AddScriptedPlayers();
builder.Services.AddManualBuzzers();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapHealthChecks("/health");
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
