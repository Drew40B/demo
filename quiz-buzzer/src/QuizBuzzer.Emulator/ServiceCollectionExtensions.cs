using Microsoft.AspNetCore.Authentication.Cookies;
using QuizBuzzer.Hosting;

namespace QuizBuzzer.Emulator;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds the factory for emulated buzzers, with settings from the "Emulator" section.</summary>
    public static IServiceCollection AddEmulatedBuzzers(this IServiceCollection services)
    {
        services.AddOptions<EmulatorSettings>()
            .BindConfiguration("Emulator")
            .Validate(settings => settings.BrokerHost.Length > 0, "Setting 'Emulator:BrokerHost' is not set.")
            .Validate(settings => settings.CertificatesPath.Length > 0, "Setting 'Emulator:CertificatesPath' is not set.")
            .ValidateOnStart();
        services.AddSingleton<IEmulatedBuzzerFactory, EmulatedBuzzerFactory>();

        return services;
    }

    /// <summary>Adds players that press by themselves. Needs <see cref="AddEmulatedBuzzers"/>.</summary>
    public static IServiceCollection AddScriptedPlayers(this IServiceCollection services)
    {
        services.AddHostedService<ScriptedPlayers>();

        return services;
    }

    /// <summary>Adds the buzzers that are given to players. Needs <see cref="AddEmulatedBuzzers"/>.</summary>
    public static IServiceCollection AddBuzzerPool(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IBuzzerPool, BuzzerPool>();
        // Runs the same object in the background. AddHostedService<BuzzerPool>() would create a second one.
        services.AddHostedService(provider => (BuzzerPool)provider.GetRequiredService<IBuzzerPool>());

        return services;
    }

    /// <summary>Adds the encrypted cookie that remembers each player's buzzer, and the limit on asking for one.</summary>
    public static IServiceCollection AddPlayers(this IServiceCollection services)
    {
        services.AddCascadingAuthenticationState();
        services.AddAuthorization();
        services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(options =>
        {
            // The page that gives out buzzers.
            options.LoginPath = "/";
            // The __Host- prefix makes the browser refuse the cookie unless it came from this exact site over HTTPS. The
            // names differ from the web app's, because browsers share cookies between the ports of one computer.
            options.Cookie.Name = "__Host-quiz-buzzer-player";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.SlidingExpiration = false;
        });
        services.AddAntiforgery(options =>
        {
            options.Cookie.Name = "__Host-quiz-buzzer-player-form";
            options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        });
        services.AddStoredKeys("quiz-buzzer-emulator");
        // Enough for a room full of players who share one address.
        services.AddFormRateLimit(attemptsPerMinute: 30);

        return services;
    }
}
