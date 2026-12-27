using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using QuizBuzzer.Game.Tests;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Gateway.Tests;

/// <summary>Checks that a client talks only to the real broker. The rest is covered by the system tests.</summary>
public class BrokerConnectionTests
{
    [Fact]
    public async Task The_real_broker_is_trusted() =>
        Assert.True(await SendsDataToAsync(TestCertificates.Trusted, BrokerConnection.BrokerName));

    [Fact]
    public async Task A_broker_from_another_authority_is_not_trusted()
    {
        using var other = new TestCertificates();

        Assert.False(await SendsDataToAsync(other, BrokerConnection.BrokerName));
    }

    // Buzzers have certificates from our CA too, and must not be able to pose as the broker.
    [Fact]
    public async Task A_broker_with_another_name_is_not_trusted() =>
        Assert.False(await SendsDataToAsync(TestCertificates.Trusted, "web-01"));

    // Starts a server with this certificate, and returns whether the client sends it anything.
    private static async Task<bool> SendsDataToAsync(TestCertificates authority, string serverName)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var address = new BrokerAddress("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        await using var connection = new BrokerConnection(
            address,
            new("web-01", [BuzzerTopics.State("web-01")]),
            TestCertificates.Trusted.Issue("web-01"),
            NullLogger<BrokerConnection>.Instance);
        var running = connection.RunAsync(_ => { }, () => { }, stop.Token);
        try
        {
            using var socket = await listener.AcceptTcpClientAsync(stop.Token);
            await using var tls = new SslStream(socket.GetStream());
            await tls.AuthenticateAsServerAsync(authority.Issue(serverName).Own);

            return await tls.ReadAsync(new byte[1], stop.Token) > 0;
        }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException)
        {
            return false;
        }
        finally
        {
            await stop.CancelAsync();
            await running;
        }
    }
}
