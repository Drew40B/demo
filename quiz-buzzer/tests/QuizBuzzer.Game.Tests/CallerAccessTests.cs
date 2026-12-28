using System.Security.Authentication;
using Grpc.Core;
using Grpc.Net.Client;
using QuizBuzzer.Contracts;
using Xunit;

namespace QuizBuzzer.Game.Tests;

/// <summary>Checks who can call each part of the API.</summary>
public sealed class CallerAccessTests(RedisFixture redis) : IAsyncLifetime
{
    private readonly GameServer _server = new(redis.ConnectionString);

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    // Everyone here also has a valid host token, which must not be enough by itself.
    [Theory]
    [InlineData("device-gateway", true, false, true)]
    [InlineData("web-app", false, true, true)]
    // Our CA issued these too, but they have no reason to call the game service.
    [InlineData("web-01", false, false, false)]
    [InlineData("game-service", false, false, false)]
    public async Task Each_caller_can_use_only_what_it_needs(string name, bool presses, bool host, bool updates) =>
        await AssertAccessAsync(_server.Connect(TestCertificates.Trusted.Issue(name)), presses, host, updates);

    [Fact]
    public async Task A_caller_without_a_certificate_is_refused() =>
        await AssertAccessAsync(_server.Connect(null), false, false, false);

    [Fact]
    public async Task A_certificate_from_another_authority_is_refused()
    {
        using var other = new TestCertificates();

        await AssertAccessAsync(_server.Connect(other.Issue("web-app")), false, false, false);
    }

    [Fact]
    public async Task A_client_refuses_a_service_whose_authority_it_does_not_trust()
    {
        using var other = new TestCertificates();
        using var trusting = new HttpClient(HandlerFor(TestCertificates.Trusted));
        using var distrusting = new HttpClient(HandlerFor(other));
        var health = new Uri(_server.Address, "/health");
        var cancel = TestContext.Current.CancellationToken;

        Assert.True((await trusting.GetAsync(health, cancel)).IsSuccessStatusCode);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => distrusting.GetAsync(health, cancel));
        Assert.IsType<AuthenticationException>(error.InnerException);

        // The same settings that a service uses to connect to another one.
        static SocketsHttpHandler HandlerFor(TestCertificates authority) =>
            new() { SslOptions = authority.Issue("web-app").CreateClientOptions() };
    }

    [Fact]
    public async Task Host_actions_need_a_valid_token()
    {
        var web = _server.Connect(TestCertificates.Trusted.Issue("web-app"));
        using var other = new TestCertificates();

        Assert.True(await CanCreateGameAsync(web, TestTokens.Create()));
        Assert.False(await CanCreateGameAsync(web, null));
        Assert.False(await CanCreateGameAsync(web, "nonsense"));
        Assert.False(await CanCreateGameAsync(web, TestTokens.Create(role: "player")));
        Assert.False(await CanCreateGameAsync(web, TestTokens.Create(audience: "another-service")));
        Assert.False(await CanCreateGameAsync(web, TestTokens.Create(lifetime: TimeSpan.FromMinutes(-2))));
        Assert.False(await CanCreateGameAsync(web, TestTokens.Create(signer: other.Issue("host-tokens").Own)));
    }

    private static Task<bool> CanCreateGameAsync(GrpcChannel channel, string? token)
    {
        var headers = new Metadata();
        if (token is not null)
        {
            headers.Add("authorization", $"Bearer {token}");
        }

        return IsAllowedAsync(async () => await new HostService.HostServiceClient(channel)
            .CreateGameAsync(new(), headers, cancellationToken: TestContext.Current.CancellationToken));
    }

    private static async Task AssertAccessAsync(GrpcChannel channel, bool presses, bool host, bool updates)
    {
        var cancel = TestContext.Current.CancellationToken;

        Assert.Equal(presses, await IsAllowedAsync(async () => await new PressService.PressServiceClient(channel)
            .SubmitPressAsync(new() { BuzzerId = "nobody-1", RoundId = "none" }, cancellationToken: cancel)));
        Assert.Equal(presses, await IsAllowedAsync(async () => await new BuzzerService.BuzzerServiceClient(channel)
            .ReportStatusAsync(new() { BuzzerId = "nobody-1" }, cancellationToken: cancel)));
        Assert.Equal(host, await CanCreateGameAsync(channel, TestTokens.Create()));
        Assert.Equal(updates, await IsAllowedAsync(async () =>
        {
            using var watch = new UpdateService.UpdateServiceClient(channel).WatchAllGames(new(), cancellationToken: cancel);
            await watch.ResponseStream.MoveNext(cancel);
        }));
    }

    // Any other failure is thrown, so that it cannot be mistaken for a refusal.
    private static async Task<bool> IsAllowedAsync(Func<Task> call)
    {
        try
        {
            await call();
            return true;
        }
        catch (RpcException e) when (e.StatusCode is StatusCode.PermissionDenied or StatusCode.Unauthenticated)
        {
            return false;
        }
    }
}
