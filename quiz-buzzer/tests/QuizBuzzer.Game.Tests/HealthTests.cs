using System.Net;
using Xunit;

namespace QuizBuzzer.Game.Tests;

public class HealthTests
{
    [Fact]
    public async Task Health_endpoint_reports_ok_without_a_certificate_or_Redis()
    {
        await using var server = new GameServer("127.0.0.1:1");
        using var client = new HttpClient(GameServer.CreateHandler(null));

        var response = await client.GetAsync(new Uri(server.Address, "/health"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
