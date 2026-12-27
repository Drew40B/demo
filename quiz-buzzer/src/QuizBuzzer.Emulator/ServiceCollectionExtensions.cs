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
}
