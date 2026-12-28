using QuizBuzzer.Emulator;
using QuizBuzzer.Emulator.Components;
using QuizBuzzer.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddShortLogs();
builder.Services.AddHealthChecks();
builder.Services.AddCertificates();
builder.Services.AddBrowserAndCallerPorts(browserPort: 5001, callerPort: 5002);
builder.Services.AddStoredKeys("quiz-buzzer-emulator");
builder.Services.AddEmulatedPlayers();
builder.Services.AddEmulatorApi();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseSecurityHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapHealthChecks("/health");
app.MapGrpcService<EmulatorApi>().RequireAuthorization(EmulatorApi.AccessPolicy);
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
