using QuizBuzzer.Hosting;
using QuizBuzzer.Web;
using QuizBuzzer.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddShortLogs();
builder.Services.AddHealthChecks();
builder.Services.AddCertificates();
builder.Services.AddEncryptedPort();
builder.Services.AddServiceClients();
builder.Services.AddGames();
builder.Services.AddHostLogin();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var app = builder.Build();
app.UseSecurityHeaders();
app.UseStatusCodePagesWithReExecute("/not-found");
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapHealthChecks("/health");
app.MapAuthority();
app.MapLogout();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
