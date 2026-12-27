using QuizBuzzer.Hosting;

namespace QuizBuzzer.Auth;

/// <summary>Registers and maps the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds the host's account, which is stored in the file in the setting "Host:PasswordFile".</summary>
    public static IServiceCollection AddHostAccount(this IServiceCollection services) =>
        services.AddSingleton<IHostAccount, HostAccount>();

    /// <summary>Adds the gRPC login. See <see cref="TokenSettings"/> for its settings.</summary>
    public static IServiceCollection AddAuthApi(this IServiceCollection services)
    {
        services.AddGrpc();
        services.AddOptions<TokenSettings>()
            .BindConfiguration("Tokens")
            .Validate(settings => settings.SigningPath.Length > 0, "Setting 'Tokens:SigningPath' is not set.")
            // Also catches "4", which means four days.
            .Validate(
                settings => settings.Lifetime > TimeSpan.Zero && settings.Lifetime <= TokenSettings.MaximumLifetime,
                "Setting 'Tokens:Lifetime' must be at most a day, written like 04:00:00.")
            .ValidateOnStart();
        services.AddSingleton<ITokenIssuer, TokenIssuer>();

        return services;
    }

    public static void MapAuthApi(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGrpcService<AuthApi>().RequireAuthorization(policy => policy.RequireCaller(ServiceNames.WebApp));
}
