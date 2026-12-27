using Microsoft.Extensions.Logging.Abstractions;
using QuizBuzzer.Auth;
using QuizBuzzer.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddShortLogs();

// Run by hand to set the host's password: docker compose run --rm set-host-password
// It ends here, because the rest needs certificates that this command does not have.
if (args is ["set-password"])
{
    return SetPasswordCommand.Run(new HostAccount(builder.Configuration, NullLogger<HostAccount>.Instance));
}

builder.Services.AddHealthChecks();
builder.Services.AddCertificates();
builder.Services.AddCallerCertificates();
builder.Services.AddHostAccount();
builder.Services.AddAuthApi();

var app = builder.Build();
app.MapHealthChecks("/health").AllowAnonymous();
app.MapAuthApi();
app.Run();

return 0;
