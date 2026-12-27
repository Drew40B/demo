using System.Threading.RateLimiting;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using QuizBuzzer.Certificates;
using QuizBuzzer.Contracts;
using QuizBuzzer.Hosting;
using QuizBuzzer.Web.Games;
using QuizBuzzer.Web.Login;

namespace QuizBuzzer.Web;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds clients for the game and auth services. Needs AddCertificates.</summary>
    public static IServiceCollection AddServiceClients(this IServiceCollection services)
    {
        services.AddSingleton(provider => new HostService.HostServiceClient(Connect(provider, "Game:Address")));
        services.AddSingleton(provider => new UpdateService.UpdateServiceClient(Connect(provider, "Game:Address")));
        services.AddSingleton(provider => new AuthService.AuthServiceClient(Connect(provider, "Auth:Address")));

        return services;
    }

    /// <summary>Adds what the pages use to show and control games.</summary>
    public static IServiceCollection AddGames(this IServiceCollection services)
    {
        services.AddSingleton<IGameFeed, GameFeed>();
        // Runs the same object in the background. AddHostedService<GameFeed>() would create a second one.
        services.AddHostedService(provider => (GameFeed)provider.GetRequiredService<IGameFeed>());
        // One for each open page, because each acts for the host who is signed in there.
        services.AddScoped<IHostActions, HostActions>();

        return services;
    }

    /// <summary>Adds the host's login, and the encrypted cookie that remembers it.</summary>
    public static IServiceCollection AddHostLogin(this IServiceCollection services)
    {
        services.AddSingleton<IHostLogin, HostLogin>();
        services.AddCascadingAuthenticationState();
        services.AddAuthorization();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            options.LoginPath = "/login";
            // The __Host- prefix makes the browser refuse the cookie unless it came from this exact site over HTTPS.
            options.Cookie.Name = "__Host-quiz-buzzer";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            // It lasts exactly as long as the token inside it.
            options.SlidingExpiration = false;
        });

        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "__Host-quiz-buzzer-form";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });

        // Kept on persistent storage, so that a restart does not sign the host out.
        services.AddDataProtection().SetApplicationName("quiz-buzzer-web");
        services.AddOptions<Microsoft.AspNetCore.DataProtection.KeyManagement.KeyManagementOptions>()
            .Configure<IConfiguration, ILoggerFactory>((options, configuration, loggers) =>
                options.XmlRepository = new Microsoft.AspNetCore.DataProtection.Repositories.FileSystemXmlRepository(
                    new DirectoryInfo(configuration.GetRequired("Keys:Path")), loggers));

        // Slows down guessing. Only attempts count, not opening the login page.
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(LoginRateLimit.Policy, LoginRateLimit.GetPartition);
            // Without a message, the "not found" page would be shown instead.
            options.OnRejected = async (context, cancellationToken) =>
                await context.HttpContext.Response.WriteAsync(
                    "Too many attempts. Wait a minute, then go back and try again.", cancellationToken);
        });

        return services;
    }

    private static GrpcChannel Connect(IServiceProvider provider, string addressSetting)
    {
        var address = provider.GetRequiredService<IConfiguration>().GetRequired(addressSetting);
        var handler = new SocketsHttpHandler
        {
            SslOptions = provider.GetRequiredService<ServiceCertificates>().CreateClientOptions(),
            // Notices a service that disappears without closing the connection, even if nothing is sent.
            KeepAlivePingDelay = TimeSpan.FromSeconds(10),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
        };

        return GrpcChannel.ForAddress(address, new() { HttpHandler = handler });
    }
}
