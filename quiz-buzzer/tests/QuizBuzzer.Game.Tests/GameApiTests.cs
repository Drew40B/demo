using System.Diagnostics;
using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Api;
using QuizBuzzer.Game.Rules;
using QuizBuzzer.Game.Storage;
using QuizBuzzer.Game.Updates;
using Xunit;

namespace QuizBuzzer.Game.Tests;

/// <summary>Uses the game service as its clients do, over gRPC. Two copies of it share one Redis.</summary>
public sealed class GameApiTests : IAsyncLifetime
{
    private readonly RedisFixture _redis;
    private readonly GameServer _first;
    private readonly GameServer _second;

    // Unique to each test, because tests share one Redis.
    private readonly string _prefix = string.Concat(Enumerable.Range(0, 12).Select(_ => (char)Random.Shared.Next('a', 'z' + 1)));

    // Stops a test that waits for an update that never comes.
    private readonly CancellationTokenSource _timeout =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    public GameApiTests(RedisFixture redis)
    {
        _redis = redis;
        _first = new GameServer(redis.ConnectionString);
        _second = new GameServer(redis.ConnectionString);
    }

    public ValueTask InitializeAsync()
    {
        _timeout.CancelAfter(TimeSpan.FromSeconds(30));

        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _first.DisposeAsync();
        await _second.DisposeAsync();
        _timeout.Dispose();
    }

    [Fact]
    public async Task A_full_game_can_be_played_while_another_copy_streams_it()
    {
        var id = await NewGameAsync("a", "b");
        var elapsed = Stopwatch.StartNew();
        using var watch = WatchAllGames(_second);
        var before = Assert.Single((await NextAsync(watch)).Games, g => g.GameId == id);
        Assert.Equal(["a", "b"], before.Players.Select(p => p.Name));

        // Question 1: Ann is wrong, then Bob is right.
        var r1 = (await OpenRoundAsync(id)).Round.RoundId;
        Assert.Equal(new RoundView { RoundId = r1 }, (await NextOfAsync(watch, id)).Round);

        Assert.Equal(PressOutcome.Won, await PressAsync("a", r1));
        Assert.Equal(PressOutcome.AlreadyClaimed, await PressAsync("b", r1));
        Assert.Equal(new WinnerView { BuzzerId = Buzzer("a"), ReactionMs = 200 }, (await NextOfAsync(watch, id)).Round.Winner);

        var r2 = (await MarkAsync(id, r1, Verdict.Wrong)).Round.RoundId;
        var afterWrong = await NextOfAsync(watch, id);
        Assert.Equal(r2, afterWrong.Round.RoundId);
        Assert.Equal([true, false], afterWrong.Players.Select(p => p.LockedOut));
        Assert.Equal([false, true], afterWrong.Players.Select(p => p.Open));

        Assert.Equal(PressOutcome.RoundNotCurrent, await PressAsync("b", r1));
        Assert.Equal(PressOutcome.LockedOut, await PressAsync("a", r2));
        Assert.Equal(PressOutcome.Won, await PressAsync("b", r2));
        Assert.Equal(Buzzer("b"), (await NextOfAsync(watch, id)).Round.Winner.BuzzerId);

        await MarkAsync(id, r2, Verdict.Right);
        var afterRight = await NextOfAsync(watch, id);
        Assert.Null(afterRight.Round);
        Assert.Equal([0, 1], afterRight.Players.Select(p => p.Score));

        // Question 2: skipped. Then Ann leaves.
        var r3 = (await OpenRoundAsync(id)).Round.RoundId;
        Assert.Equal(2, (await NextOfAsync(watch, id)).QuestionNumber);
        await _first.Host.SkipQuestionAsync(new() { GameId = id, RoundId = r3 }, cancellationToken: _timeout.Token);
        Assert.Null((await NextOfAsync(watch, id)).Round);
        await _first.Host.RemoveBuzzerAsync(new() { GameId = id, BuzzerId = Buzzer("a") }, cancellationToken: _timeout.Token);
        Assert.Equal(["b"], (await NextOfAsync(watch, id)).Players.Select(p => p.Name));

        var final = await EndGameAsync(id);
        Assert.True(final.Ended);
        Assert.Equal(final, await NextOfAsync(watch, id));

        // The final scores can still be fetched.
        Assert.Equal(final, await GetGameAsync(id));
        Assert.Equal(PressOutcome.NotAssigned, await PressAsync("b", r3));

        // Every change was announced. Otherwise, at least one update would have had to wait for the recheck.
        Assert.InRange(elapsed.Elapsed, TimeSpan.Zero, GameChangeFeed.RecheckInterval);
    }

    [Fact]
    public async Task A_client_that_reconnects_gets_a_full_snapshot()
    {
        var id = await NewGameAsync("a", "b");
        GamesUpdate before;
        using (var watch = WatchAllGames(_first))
        {
            before = await NextAsync(watch);
        }

        // All of this happens while the client is away.
        var r1 = (await OpenRoundAsync(id)).Round.RoundId;
        await PressAsync("a", r1);
        var latest = await MarkAsync(id, r1, Verdict.Wrong);

        using var allGames = WatchAllGames(_second);
        var snapshot = await NextAsync(allGames);

        Assert.True(before.Snapshot);
        Assert.Null(Assert.Single(before.Games, g => g.GameId == id).Round);
        Assert.True(snapshot.Snapshot);
        Assert.Equal(latest, Assert.Single(snapshot.Games, g => g.GameId == id));
        Assert.Equal(latest, await GetGameAsync(id));
    }

    [Fact]
    public async Task Watching_all_games_shows_them_start_change_and_end()
    {
        using var watch = WatchAllGames(_second);
        Assert.True((await NextAsync(watch)).Snapshot);

        var id = await NewGameAsync("a");
        var game = await NextWhereAsync(watch, id, g => g.Players.Count == 1);
        Assert.Equal(Buzzer("a"), game.Players[0].BuzzerId);

        var round = (await OpenRoundAsync(id)).Round.RoundId;
        await NextWhereAsync(watch, id, g => g.Round?.RoundId == round);
        await PressAsync("a", round);
        await NextWhereAsync(watch, id, g => g.Round?.Winner?.BuzzerId == Buzzer("a"));

        await EndGameAsync(id);
        await NextWhereAsync(watch, id, g => g.Ended);

        using var later = WatchAllGames(_second);
        Assert.DoesNotContain((await NextAsync(later)).Games, g => g.GameId == id);
    }

    [Fact]
    public async Task A_change_whose_announcement_was_lost_is_still_sent()
    {
        var id = await NewGameAsync("a");
        using var watch = WatchAllGames(_first);
        var before = Assert.Single((await NextAsync(watch)).Games, g => g.GameId == id);

        // Changes the game without announcing it, as if the announcement was lost.
        await _redis.First.Redis.GetDatabase().HashIncrementAsync(new GameKeys(id).Game, GameFields.Version);

        Assert.Equal(before.Version + 1, (await NextOfAsync(watch, id)).Version);
    }

    [Fact]
    public async Task Stopping_the_service_ends_streams_promptly_and_asks_clients_to_reconnect()
    {
        await using var stopped = new GameServer(_redis.ConnectionString);
        using var watch = WatchAllGames(stopped);
        await NextAsync(watch);

        // Other tests' games may still change meanwhile, so read until the stream breaks.
        var broken = Assert.ThrowsAsync<RpcException>(async () =>
        {
            while (await watch.ResponseStream.MoveNext(_timeout.Token))
            {
            }
        });
        var elapsed = Stopwatch.StartNew();
        await stopped.StopAsync();

        Assert.Equal(StatusCode.Unavailable, (await broken).StatusCode);
        Assert.InRange(elapsed.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Refusals_say_which_rule_was_broken()
    {
        var id = await NewGameAsync("a");
        var round = (await OpenRoundAsync(id)).Round.RoundId;
        await PressAsync("a", round);
        await MarkAsync(id, round, Verdict.Right);

        // The host clicked twice.
        await AssertRefusedAsync(
            StatusCode.FailedPrecondition, Refusal.RoundNotCurrent, () => MarkAsync(id, round, Verdict.Right));
        await AssertRefusedAsync(
            StatusCode.NotFound, Refusal.GameNotFound, () => OpenRoundAsync("missing"));
        await AssertRefusedAsync(
            StatusCode.NotFound, Refusal.GameNotFound, () => GetGameAsync("missing"));
    }

    [Fact]
    public void Every_rule_has_its_own_refusal()
    {
        var refusals = Enum.GetValues<GameRuleViolation>().Select(violation => violation.ToRefusal()).ToList();

        Assert.Distinct(refusals);
        Assert.DoesNotContain(Refusal.Unspecified, refusals);
    }

    [Fact]
    public async Task Requests_with_missing_values_are_invalid()
    {
        var id = await NewGameAsync("a");
        var round = (await OpenRoundAsync(id)).Round.RoundId;

        await AssertRefusedAsync(StatusCode.InvalidArgument, null, () => GetGameAsync(""));
        await AssertRefusedAsync(StatusCode.InvalidArgument, null, () => OpenRoundAsync(""));
        await AssertRefusedAsync(StatusCode.InvalidArgument, null, () => PressAsync("a", ""));
        await AssertRefusedAsync(StatusCode.InvalidArgument, null, () => MarkAsync(id, round, Verdict.Unspecified));
        await AssertRefusedAsync(StatusCode.InvalidArgument, null, () => AssignAsync(id, "b", " "));
    }

    [Theory]
    [InlineData("web-01", "123456789012345678901234567890", true)]
    [InlineData("web-01", "1234567890123456789012345678901", false)]
    [InlineData("web-01\n", "Ann", false)]
    [InlineData("web", "Ann", false)]
    [InlineData("WEB-01", "Ann", false)]
    [InlineData("web-01:players", "Ann", false)]
    [InlineData("web-1234567", "Ann", false)]
    public async Task Buzzer_ids_and_names_are_checked(string buzzerId, string playerName, bool valid)
    {
        // Unknown on purpose, so that a valid request is refused for that reason and leaves nothing behind.
        var request = new AssignBuzzerRequest { GameId = "missing", BuzzerId = buzzerId, PlayerName = playerName };

        var error = await Assert.ThrowsAsync<RpcException>(
            async () => await _first.Host.AssignBuzzerAsync(request, cancellationToken: _timeout.Token));

        Assert.Equal(valid ? StatusCode.NotFound : StatusCode.InvalidArgument, error.StatusCode);
    }

    [Fact]
    public async Task Everyone_following_a_game_sees_which_buzzers_are_online()
    {
        await ReportAsync("a", true);
        var id = await NewGameAsync("a", "b");
        Assert.Equal([true, false], (await GetGameAsync(id)).Players.Select(p => p.Online));

        using var watch = WatchAllGames(_second);
        await NextAsync(watch);
        await ReportAsync("b", true);
        Assert.Equal([true, true], (await NextOfAsync(watch, id)).Players.Select(p => p.Online));
        await ReportAsync("a", false);
        var latest = await NextOfAsync(watch, id);
        Assert.Equal([false, true], latest.Players.Select(p => p.Online));

        // Repeating a status is not a change.
        await ReportAsync("a", false);
        Assert.Equal(latest.Version, (await GetGameAsync(id)).Version);

        // An ended game must not change, or it could outlive its 24 hours.
        var final = await EndGameAsync(id);
        await ReportAsync("a", true);
        Assert.Equal(final.Version, (await GetGameAsync(id)).Version);
    }

    // Turns a one-letter name into a buzzer ID that no other test uses, such as xyz-097 for "a".
    private string Buzzer(string name) => $"{_prefix}-{(int)name[0]:000}";

    private async Task<string> NewGameAsync(params string[] names)
    {
        var id = (await _first.Host.CreateGameAsync(new(), cancellationToken: _timeout.Token)).GameId;
        foreach (var name in names)
        {
            await AssignAsync(id, name, name);
        }

        return id;
    }

    private async Task<GameView> AssignAsync(string gameId, string name, string playerName) =>
        await _first.Host.AssignBuzzerAsync(
            new() { GameId = gameId, BuzzerId = Buzzer(name), PlayerName = playerName }, cancellationToken: _timeout.Token);

    private async Task<GameView> OpenRoundAsync(string gameId) =>
        await _first.Host.OpenRoundAsync(new() { GameId = gameId }, cancellationToken: _timeout.Token);

    private async Task<GameView> MarkAsync(string gameId, string roundId, Verdict verdict) =>
        await _first.Host.MarkAnswerAsync(
            new() { GameId = gameId, RoundId = roundId, Verdict = verdict }, cancellationToken: _timeout.Token);

    private async Task<GameView> EndGameAsync(string gameId) =>
        await _first.Host.EndGameAsync(new() { GameId = gameId }, cancellationToken: _timeout.Token);

    private async Task<PressOutcome> PressAsync(string name, string roundId) =>
        (await _first.Presses.SubmitPressAsync(
            new() { BuzzerId = Buzzer(name), RoundId = roundId, ReactionMs = 200 }, cancellationToken: _timeout.Token)).Outcome;

    private async Task ReportAsync(string name, bool online) => await _first.Buzzers.ReportStatusAsync(
        new() { BuzzerId = Buzzer(name), Online = online }, cancellationToken: _timeout.Token);

    // From the copy that did not make the changes.
    private async Task<GameView> GetGameAsync(string gameId) =>
        await _second.Updates.GetGameAsync(new() { GameId = gameId }, cancellationToken: _timeout.Token);

    private AsyncServerStreamingCall<GamesUpdate> WatchAllGames(GameServer server) =>
        server.Updates.WatchAllGames(new(), cancellationToken: _timeout.Token);

    private async Task<GamesUpdate> NextAsync(AsyncServerStreamingCall<GamesUpdate> watch)
    {
        Assert.True(await watch.ResponseStream.MoveNext(_timeout.Token), "The stream finished early.");

        return watch.ResponseStream.Current;
    }

    // The next state of one game. Skips other tests' games.
    private Task<GameView> NextOfAsync(AsyncServerStreamingCall<GamesUpdate> watch, string gameId) =>
        NextWhereAsync(watch, gameId, _ => true);

    // Skips other tests' games, and states that this test does not need to see.
    private async Task<GameView> NextWhereAsync(
        AsyncServerStreamingCall<GamesUpdate> watch, string gameId, Func<GameView, bool> condition)
    {
        while (true)
        {
            var update = await NextAsync(watch);
            Assert.False(update.Snapshot);
            if (update.Games.SingleOrDefault(g => g.GameId == gameId) is { } game && condition(game))
            {
                return game;
            }
        }
    }

    private static async Task AssertRefusedAsync(StatusCode status, Refusal? refusal, Func<Task> action)
    {
        var error = await Assert.ThrowsAsync<RpcException>(action);

        Assert.Equal(status, error.StatusCode);
        Assert.Equal(refusal?.ToString(), error.Trailers.GetValue(GameErrors.RefusalTrailer));
    }
}
