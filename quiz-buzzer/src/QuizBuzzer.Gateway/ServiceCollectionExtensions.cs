using Grpc.Net.Client;
using QuizBuzzer.Certificates;
using QuizBuzzer.Contracts;
using QuizBuzzer.Hosting;
using QuizBuzzer.Mqtt;

namespace QuizBuzzer.Gateway;

/// <summary>Registers the services that Program.cs needs.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds this service's certificates and its connection to the broker.</summary>
    public static IServiceCollection AddBroker(this IServiceCollection services)
    {
        services.AddCertificates();
        services.AddSingleton<IBrokerConnection>(provider =>
        {
            var address = new BrokerAddress(provider.GetRequiredService<IConfiguration>().GetRequired("Broker:Host"));
            var client = new BrokerClient(
                ServiceNames.DeviceGateway, [BuzzerTopics.AllPresses, BuzzerTopics.AllStatuses]);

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

            var address = provider.GetRequiredService<IConfiguration>().GetRequired("Game:Address");

            return GrpcChannel.ForAddress(address, new() { HttpHandler = handler });
        });
        services.AddSingleton(provider => new PressService.PressServiceClient(provider.GetRequiredService<GrpcChannel>()));
        services.AddSingleton(provider => new BuzzerService.BuzzerServiceClient(provider.GetRequiredService<GrpcChannel>()));
        services.AddSingleton(provider => new UpdateService.UpdateServiceClient(provider.GetRequiredService<GrpcChannel>()));

        return services;
    }

    /// <summary>Adds the gateway itself. Needs the other two methods.</summary>
    public static IServiceCollection AddGateway(this IServiceCollection services)
    {
        services.AddSingleton<IPressForwarder, PressForwarder>();
        services.AddSingleton<IStatePublisher, StatePublisher>();
        services.AddSingleton<IStatusReporter, StatusReporter>();
        services.AddSingleton<IGameListener, GameListener>();
        services.AddHostedService<GatewayWorker>();

        return services;
    }
}
