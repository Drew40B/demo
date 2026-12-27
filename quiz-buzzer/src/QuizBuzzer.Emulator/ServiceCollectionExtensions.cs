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

    /// <summary>Adds the buzzers on the web page. Needs <see cref="AddEmulatedBuzzers"/>.</summary>
    public static IServiceCollection AddManualBuzzers(this IServiceCollection services)
    {
        services.AddSingleton<IManualBuzzers, ManualBuzzers>();
        // Runs the same object in the background. AddHostedService<ManualBuzzers>() would create a second one.
        services.AddHostedService(provider => (ManualBuzzers)provider.GetRequiredService<IManualBuzzers>());

        return services;
    }
}
