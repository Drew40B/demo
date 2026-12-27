using QuizBuzzer.Game;
using QuizBuzzer.Game.Access;
using QuizBuzzer.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddShortLogs();

// Deliberately does not check Redis: restarting this service would not fix a Redis outage.
builder.Services.AddHealthChecks();
builder.Services.AddCertificates();
builder.Services.AddCallerCertificates();
builder.Services.AddCallerAccess();
builder.Services.AddRedis();
builder.Services.AddGame();
builder.Services.AddGameApi();

var app = builder.Build();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapGameApi();

app.Run();
