using QuizBuzzer.Hosting;

namespace QuizBuzzer.Emulator;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds the emulated players, with settings from the "Emulator" section.</summary>
    public static IServiceCollection AddEmulatedPlayers(this IServiceCollection services)
    {
        services.AddOptions<EmulatorSettings>()
            .BindConfiguration("Emulator")
            .Validate(settings => settings.BrokerHost.Length > 0, "Setting 'Emulator:BrokerHost' is not set.")
            .Validate(settings => settings.CertificatesPath.Length > 0, "Setting 'Emulator:CertificatesPath' is not set.")
            .Validate(settings => settings.BuzzersFile.Length > 0, "Setting 'Emulator:BuzzersFile' is not set.")
            .ValidateOnStart();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IEmulatedBuzzerFactory, EmulatedBuzzerFactory>();
        services.AddSingleton<IEmulatedPlayers, EmulatedPlayers>();
        // Runs the same object in the background. AddHostedService<EmulatedPlayers>() would create a second one.
        services.AddHostedService(provider => (EmulatedPlayers)provider.GetRequiredService<IEmulatedPlayers>());

        return services;
    }

    /// <summary>Adds the API that only the web app may call.</summary>
    public static IServiceCollection AddEmulatorApi(this IServiceCollection services)
    {
        services.AddGrpc();
        services.AddAuthorizationBuilder()
            .AddPolicy(EmulatorApi.AccessPolicy, policy => policy.RequireCaller(ServiceNames.WebApp));

        return services;
    }
}
