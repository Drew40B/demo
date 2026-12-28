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
builder.Services.AddBuzzerPool();
builder.Services.AddPlayers();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseSecurityHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapHealthChecks("/health");
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
