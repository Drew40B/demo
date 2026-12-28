using System.Net;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using QuizBuzzer.Certificates;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Game.Tests;

/// <summary>
/// The whole game service, listening on a real encrypted port, with a client for each part of its API. Each
/// client uses the certificate of the service that would normally call that part.
/// </summary>
/// <remarks>Uses real connections, because the in-memory test server has no encryption or certificates.</remarks>
public sealed class GameServer : IAsyncDisposable
{
    private readonly Factory _factory;
    private readonly List<GrpcChannel> _channels = [];

    public GameServer(string redisConnectionString)
    {
        _factory = new Factory(redisConnectionString);
        _factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0, port => port.UseHttps()));
        _factory.StartServer();
        var gateway = Connect(TestCertificates.Trusted.Issue("device-gateway"));
        var web = Connect(TestCertificates.Trusted.Issue("web-app"));
        Presses = new(gateway);
        Buzzers = new(gateway);
        Host = new(web.Intercept(AddToken));
        Updates = new(web);
    }

    public PressService.PressServiceClient Presses { get; }

    public BuzzerService.BuzzerServiceClient Buzzers { get; }

    public HostService.HostServiceClient Host { get; }

    public UpdateService.UpdateServiceClient Updates { get; }

    public Uri Address => new UriBuilder(_factory.ClientOptions.BaseAddress) { Scheme = "https", Host = "127.0.0.1" }.Uri;

    /// <summary>Connects with any certificate, or with none.</summary>
    public GrpcChannel Connect(ServiceCertificates? certificates)
    {
        var channel = GrpcChannel.ForAddress(
            Address, new() { HttpHandler = CreateHandler(certificates), DisposeHttpClient = true });
        _channels.Add(channel);

        return channel;
    }

    /// <summary>Always checks the service's certificate, whichever one the client offers.</summary>
    public static SocketsHttpHandler CreateHandler(ServiceCertificates? certificates)
    {
        var options = TestCertificates.Trusted.Issue("client").CreateClientOptions();
        options.ClientCertificateContext = certificates?.CreateClientOptions().ClientCertificateContext;

        return new() { SslOptions = options };
    }

    /// <summary>Stops the service but leaves the clients open, as when the service is restarted.</summary>
    public ValueTask StopAsync() => _factory.DisposeAsync();

    public async ValueTask DisposeAsync()
    {
        _channels.ForEach(channel => channel.Dispose());
        await StopAsync();
        _factory.DeleteCertificates();
    }

    // As the web app does for a host who is signed in.
    private static Metadata AddToken(Metadata headers)
    {
        headers.Add("authorization", $"Bearer {TestTokens.Create()}");

        return headers;
    }

    private sealed class Factory(string redisConnectionString) : WebApplicationFactory<Program>
    {
        private readonly string _certificates = TestCertificates.Trusted.IssueToFolder("game-service");

        public void DeleteCertificates() => Directory.Delete(_certificates, recursive: true);

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder
            .UseSetting("ConnectionStrings:Redis", redisConnectionString)
            .UseSetting("Certificates:Path", _certificates)
            .UseSetting("Tokens:CertificateFile", TestTokens.WriteCertificate(_certificates));
    }
}
