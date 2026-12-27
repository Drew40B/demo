using QuizBuzzer.Gateway;
using QuizBuzzer.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddShortLogs();
builder.Services.AddBroker();
builder.Services.AddGameClient();
builder.Services.AddGateway();

builder.Build().Run();
