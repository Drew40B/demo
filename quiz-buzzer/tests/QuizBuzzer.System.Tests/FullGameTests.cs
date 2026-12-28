using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuizBuzzer.Certificates;
using QuizBuzzer.Contracts;
using QuizBuzzer.Emulator;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.System.Tests;

/// <summary>
/// Plays games through the whole system, from a press to the winner's light. scripts/check.sh runs these in a
/// container beside the real services. Anywhere else, they are skipped.
/// </summary>
/// <remarks>The tests act as the web app, using its certificate. browser_test.py covers the web app itself.</remarks>
public sealed class FullGameTests : IAsyncLifetime
{
    private static readonly string? GameAddress = Environment.GetEnvironmentVariable("Game__Address");

    private readonly CancellationTokenSource _timeout =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    private readonly CancellationTokenSource _stopBuzzers = new();
    private readonly List<(IEmulatedBuzzer Buzzer, Task Running)> _buzzers = [];
    private GrpcChannel _channel = null!;
    private HostService.HostServiceClient _host = null!;
    private UpdateService.UpdateServiceClient _updates = null!;

    public async ValueTask InitializeAsync()
    {
        Assert.SkipWhen(GameAddress is null, "Needs the whole system. Run scripts/check.sh instead.");
        _timeout.CancelAfter(TimeSpan.FromSeconds(30));
        _channel = Connect(GameAddress!);
        _updates = new(_channel);

        using var auth = Connect(Environment.GetEnvironmentVariable("Auth__Address")!);
        var password = Environment.GetEnvironmentVariable("HOST_PASSWORD");
        var login = await new AuthService.AuthServiceClient(auth).LoginAsync(
            new() { Username = "host", Password = password }, cancellationToken: _timeout.Token);
        _host = new(_channel.Intercept(headers =>
        {
            headers.Add("authorization", $"Bearer {login.Token}");

            return headers;
        }));
    }

    public async ValueTask DisposeAsync()
    {
        await _stopBuzzers.CancelAsync();
        foreach (var (buzzer, running) in _buzzers)
        {
            await running;
            await buzzer.DisposeAsync();
        }

        _channel?.Dispose();
        _timeout.Dispose();
        _stopBuzzers.Dispose();
    }

    [Fact]
    public async Task Emulated_buzzers_play_a_full_game_from_press_to_light()
    {
        var ann = StartBuzzer("web-39");
        var bob = StartBuzzer("web-40");
        var id = (await _host.CreateGameAsync(new(), cancellationToken: _timeout.Token)).GameId;
        await AssignAsync(id, ann.Id, "Ann");
        await AssignAsync(id, bob.Id, "Bob");
        await WaitAsync(ann, state => state == new BuzzerState(true));
        await WaitAsync(bob, state => state == new BuzzerState(true));
        Assert.False(await ann.PressAsync(), "A closed buzzer must not send a press.");

        // Ann presses first. Only her light goes on, and both buzzers close.
        var r1 = (await OpenRoundAsync(id)).Round.RoundId;
        await WaitAsync(ann, state => state == new BuzzerState(true, r1, Open: true));
        await WaitAsync(bob, state => state == new BuzzerState(true, r1, Open: true));
        Assert.True(await ann.PressAsync());
        await WaitAsync(ann, state => state == new BuzzerState(true, r1, Led: true));
        await WaitAsync(bob, state => state == new BuzzerState(true, r1));

        // She is wrong, so the next round opens for Bob only.
        var r2 = (await MarkAsync(id, r1, Verdict.Wrong)).Round.RoundId;
        await WaitAsync(ann, state => state == new BuzzerState(true, r2));
        await WaitAsync(bob, state => state == new BuzzerState(true, r2, Open: true));
        Assert.True(await bob.PressAsync());
        await WaitAsync(bob, state => state.Led);

        // He is right, which ends the question and turns his light off.
        var game = await MarkAsync(id, r2, Verdict.Right);
        Assert.Equal([0, 1], game.Players.Select(p => p.Score));
        await WaitAsync(bob, state => state == new BuzzerState(true));

        await _host.EndGameAsync(new() { GameId = id }, cancellationToken: _timeout.Token);
        await WaitAsync(ann, state => state == BuzzerState.Unassigned);
        await WaitAsync(bob, state => state == BuzzerState.Unassigned);
    }

    [Fact]
    public async Task Virtual_players_play_by_themselves()
    {
        using var channel = Connect(Environment.GetEnvironmentVariable("Emulator__Address")!);
        var emulator = new EmulatorService.EmulatorServiceClient(channel);
        var players = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            var buzzer = await emulator.AddBuzzerAsync(new() { Kind = BuzzerKind.Virtual }, cancellationToken: _timeout.Token);
            players.Add(buzzer.BuzzerId);
        }

        var id = (await _host.CreateGameAsync(new(), cancellationToken: _timeout.Token)).GameId;
        foreach (var player in players)
        {
            await AssignAsync(id, player, player);
        }

        // Each wrong answer locks one player out, so everyone wins a round in turn. The last one is right.
        var winners = new List<string>();
        var round = (await OpenRoundAsync(id)).Round.RoundId;
        while (true)
        {
            winners.Add(await WaitForWinnerAsync(id, round));
            if (winners.Count == players.Count)
            {
                break;
            }

            round = (await MarkAsync(id, round, Verdict.Wrong)).Round.RoundId;
        }

        var game = await MarkAsync(id, round, Verdict.Right);
        Assert.Equal(players.Order(), winners.Order());
        Assert.Equal(winners[^1], Assert.Single(game.Players, p => p.Score == 1).BuzzerId);
        await _host.EndGameAsync(new() { GameId = id }, cancellationToken: _timeout.Token);
    }

    private static GrpcChannel Connect(string address) => GrpcChannel.ForAddress(address, new()
    {
        HttpHandler = new SocketsHttpHandler
        {
            SslOptions = ServiceCertificates.Load("/certificates/web-app").CreateClientOptions(),
        },
    });

    private IEmulatedBuzzer StartBuzzer(string id)
    {
        var settings = Options.Create(new EmulatorSettings
        {
            BrokerHost = BrokerConnection.BrokerName,
            CertificatesPath = "/certificates/emulator",
        });
        var buzzer = new EmulatedBuzzerFactory(settings, NullLoggerFactory.Instance).Create(id);
        _buzzers.Add((buzzer, buzzer.RunAsync(_stopBuzzers.Token)));

        return buzzer;
    }

    private async Task WaitAsync(IEmulatedBuzzer buzzer, Func<BuzzerState, bool> condition)
    {
        var reached = new TaskCompletionSource();
        void Check(BuzzerState state)
        {
            if (condition(state))
            {
                reached.TrySetResult();
            }
        }

        buzzer.StateChanged += Check;
        try
        {
            Check(buzzer.State);
            await reached.Task.WaitAsync(_timeout.Token);
        }
        catch (OperationCanceledException)
        {
            Assert.Fail($"{buzzer.Id} did not reach the expected state. It is {buzzer.State}.");
        }
        finally
        {
            buzzer.StateChanged -= Check;
        }
    }

    private async Task<string> WaitForWinnerAsync(string gameId, string roundId)
    {
        using var watch = _updates.WatchAllGames(new(), cancellationToken: _timeout.Token);
        await foreach (var update in watch.ResponseStream.ReadAllAsync(_timeout.Token))
        {
            var round = update.Games.FirstOrDefault(game => game.GameId == gameId)?.Round;
            if (round?.RoundId == roundId && round.Winner is { } winner)
            {
                return winner.BuzzerId;
            }
        }

        throw new InvalidOperationException("The stream finished without a winner.");
    }

    private async Task AssignAsync(string gameId, string buzzerId, string name) => await _host.AssignBuzzerAsync(
        new() { GameId = gameId, BuzzerId = buzzerId, PlayerName = name }, cancellationToken: _timeout.Token);

    private async Task<GameView> OpenRoundAsync(string gameId) =>
        await _host.OpenRoundAsync(new() { GameId = gameId }, cancellationToken: _timeout.Token);

    private async Task<GameView> MarkAsync(string gameId, string roundId, Verdict verdict) => await _host.MarkAnswerAsync(
        new() { GameId = gameId, RoundId = roundId, Verdict = verdict }, cancellationToken: _timeout.Token);
}
