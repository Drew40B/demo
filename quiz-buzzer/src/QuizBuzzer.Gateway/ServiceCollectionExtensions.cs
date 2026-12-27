using Grpc.Net.Client;
using QuizBuzzer.Certificates;
using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds this service's certificates and its connection to the broker.</summary>
    public static IServiceCollection AddBroker(this IServiceCollection services)
    {
        services.AddSingleton(provider => ServiceCertificates.Load(GetRequired(provider, "Certificates:Path")));
        services.AddSingleton<IBrokerConnection>(provider =>
        {
            var address = new BrokerAddress(GetRequired(provider, "Broker:Host"));
            var client = new BrokerClient("device-gateway", [BuzzerTopics.AllPresses, BuzzerTopics.AllStatuses]);

            return ActivatorUtilities.CreateInstance<BrokerConnection>(provider, address, client);
        });

        return services;
    }

    /// <summary>Adds clients for the game service. Needs <see cref="AddBroker"/>, for the certificates.</summary>
    public static IServiceCollection AddGameClient(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var handler = new SocketsHttpHandler
            {
                SslOptions = provider.GetRequiredService<ServiceCertificates>().CreateClientOptions(),
                // Notices a game service that disappears without closing the connection, even if nothing is sent.
                KeepAlivePingDelay = TimeSpan.FromSeconds(10),
                KeepAlivePingTimeout = TimeSpan.FromSeconds(5),
            };

            return GrpcChannel.ForAddress(GetRequired(provider, "Game:Address"), new() { HttpHandler = handler });
        });
        services.AddSingleton(provider => new PressService.PressServiceClient(provider.GetRequiredService<GrpcChannel>()));
        services.AddSingleton(provider => new UpdateService.UpdateServiceClient(provider.GetRequiredService<GrpcChannel>()));

        return services;
    }

    /// <summary>Adds the gateway itself. Needs the other two methods.</summary>
    public static IServiceCollection AddGateway(this IServiceCollection services)
    {
        services.AddSingleton<IPressForwarder, PressForwarder>();
        services.AddSingleton<IStatePublisher, StatePublisher>();
        services.AddSingleton<IGameListener, GameListener>();
        services.AddHostedService<GatewayWorker>();

        return services;
    }

    private static string GetRequired(IServiceProvider provider, string setting)
    {
        var value = provider.GetRequiredService<IConfiguration>()[setting];
        if (string.IsNullOrEmpty(value))
        {
            throw new InvalidOperationException($"Setting '{setting}' is not set.");
        }

        return value;
    }
}
