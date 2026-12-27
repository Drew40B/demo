using QuizBuzzer.Game;

var builder = WebApplication.CreateBuilder(args);

// Deliberately does not check Redis: restarting this service would not fix a Redis outage.
builder.Services.AddHealthChecks();
builder.Services.AddRedis();
builder.Services.AddGame();
builder.Services.AddGameApi();

var app = builder.Build();
app.MapHealthChecks("/health");
app.MapGameApi();

app.Run();
