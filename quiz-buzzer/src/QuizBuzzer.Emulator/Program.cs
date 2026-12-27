using QuizBuzzer.Emulator;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddEmulatedBuzzers();
builder.Services.AddScriptedPlayers();

builder.Build().Run();
