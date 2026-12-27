using QuizBuzzer.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddBroker();
builder.Services.AddGameClient();
builder.Services.AddGateway();

builder.Build().Run();
