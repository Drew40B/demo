using System.Net;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Game.Tests;

/// <summary>The whole game service, listening on a real port, with a client for each part of its API.</summary>
/// <remarks>Uses real connections, because the in-memory test server does not close streams as Kestrel does.</remarks>
public sealed class GameServer : IAsyncDisposable
{
    private readonly Factory _factory;
    private readonly GrpcChannel _channel;

    public GameServer(string redisConnectionString)
    {
        _factory = new Factory(redisConnectionString);

        // Without encryption, a port must be told to expect HTTP/2, which gRPC needs.
        _factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, port => port.Protocols = HttpProtocols.Http2));
        _factory.StartServer();
        _channel = GrpcChannel.ForAddress(_factory.ClientOptions.BaseAddress);
        Presses = new(_channel);
        Host = new(_channel);
        Updates = new(_channel);
    }

    public PressService.PressServiceClient Presses { get; }

    public HostService.HostServiceClient Host { get; }

    public UpdateService.UpdateServiceClient Updates { get; }

    /// <summary>Stops the service but leaves the clients open, as when the service is restarted.</summary>
    public ValueTask StopAsync() => _factory.DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        _channel.Dispose();
        await StopAsync();
    }

    private sealed class Factory(string redisConnectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) =>
            builder.UseSetting("ConnectionStrings:Redis", redisConnectionString);
    }
}
