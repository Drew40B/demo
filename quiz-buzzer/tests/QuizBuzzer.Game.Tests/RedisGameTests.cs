using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Rules;
using QuizBuzzer.Game.Storage;
using Xunit;

namespace QuizBuzzer.Game.Tests;

/// <summary>Plays games against a real Redis, using two copies of the service.</summary>
public class RedisGameTests(RedisFixture redis)
{
    // Races depend on timing, so repeat them to make a bug likely to show.
    private const int RaceRepeats = 100;

    private readonly IGameActions _first = redis.First.Actions;
    private readonly IGameActions _second = redis.Second.Actions;

    // Unique to each test, because tests share one Redis.
    private readonly string _prefix = Guid.NewGuid().ToString("N");

    [Fact]
    public async Task A_full_game_can_be_played_and_ended()
    {
        var id = await NewGameAsync("a", "b");

        // Question 1: Ann is wrong, then Bob is right.
        var r1 = await OpenRoundAsync(id);
        Assert.Equal(PressResult.Won, await PressAsync("a", r1));
        var r2 = (await _first.MarkWrongAsync(id, r1)).Round!.Id;
        Assert.Equal(PressResult.RoundNotCurrent, await PressAsync("b", r1));
        Assert.Equal(PressResult.LockedOut, await PressAsync("a", r2));
        Assert.Equal(PressResult.Won, await PressAsync("b", r2));
        await _first.MarkRightAsync(id, r2);

        // Question 2: both are wrong, so it ends.
        var r3 = await OpenRoundAsync(id);
        Assert.Equal(PressResult.Won, await PressAsync("a", r3));
        var r4 = (await _first.MarkWrongAsync(id, r3)).Round!.Id;
        Assert.Equal(PressResult.Won, await PressAsync("b", r4));
        Assert.Null((await _first.MarkWrongAsync(id, r4)).Round);

        // Question 3: skipped.
        var r5 = await OpenRoundAsync(id);
        await _first.SkipQuestionAsync(id, r5);
        Assert.Equal(PressResult.RoundNotCurrent, await PressAsync("a", r5));

        // Question 4: Bob is right again.
        var r6 = await OpenRoundAsync(id);
        Assert.Equal(PressResult.Won, await PressAsync("b", r6));
        await _first.MarkRightAsync(id, r6);

        Assert.Contains(id, await redis.First.Store.ListActiveAsync());
        await _first.EndGameAsync(id);
        Assert.DoesNotContain(id, await redis.First.Store.ListActiveAsync());

        var final = await _second.FindGameAsync(id);
        Assert.True(final!.Ended);
        Assert.Equal(4, final.QuestionNumber);
        Assert.Equal(0, final.Players[Buzzer("a")].Score);
        Assert.Equal(2, final.Players[Buzzer("b")].Score);
    }

    [Fact]
    public async Task Another_copy_of_the_service_sees_the_whole_game_mid_round()
    {
        var id = await NewGameAsync("a", "b", "c");
        var r1 = await OpenRoundAsync(id);
        await PressAsync("a", r1);
        var r2 = (await _first.MarkWrongAsync(id, r1)).Round!.Id;
        await _first.SubmitPressAsync(new Press(Buzzer("b"), r2, TimeSpan.FromMilliseconds(321)));

        var game = await _second.FindGameAsync(id);

        Assert.Equal(new Round(r2, new Claim(Buzzer("b"), TimeSpan.FromMilliseconds(321))), game!.Round);
        Assert.Equal(
            [
                new Player(Buzzer("a"), "a", LockedOut: true),
                new Player(Buzzer("b"), "b"),
                new Player(Buzzer("c"), "c"),
            ],
            game.Players.Values);
    }

    [Fact]
    public async Task Simultaneous_presses_give_exactly_one_winner()
    {
        string[] names = ["a", "b", "c", "d", "e", "f", "g", "h"];
        var id = await NewGameAsync(names);

        for (var i = 0; i < RaceRepeats; i++)
        {
            var round = await OpenRoundAsync(id);

            // Everyone presses at once, half through each copy of the service.
            var results = await Task.WhenAll(names.Select((name, n) =>
                Task.Run(() => PressAsync(name, round, n % 2 == 0 ? _first : _second))));

            var winner = names[Assert.Single(Enumerable.Range(0, names.Length), n => results[n] == PressResult.Won)];
            Assert.Equal(names.Length - 1, results.Count(r => r == PressResult.AlreadyClaimed));
            var game = await _first.FindGameAsync(id);
            Assert.Equal(Buzzer(winner), game!.Round!.Claim!.BuzzerId);
            await _first.SkipQuestionAsync(id, round);
        }
    }

    [Fact]
    public async Task A_round_marked_twice_at_once_scores_once()
    {
        var id = await NewGameAsync("a");

        for (var i = 1; i <= RaceRepeats; i++)
        {
            var round = await OpenRoundAsync(id);
            await PressAsync("a", round);

            var refusals = await Task.WhenAll(
                Task.Run(() => RefusalAsync(_first.MarkRightAsync(id, round))),
                Task.Run(() => RefusalAsync(_second.MarkRightAsync(id, round))));

            // One succeeds. The other finds that the round has already closed.
            Assert.Single(refusals, r => r is null);
            Assert.Single(refusals, r => r == GameRuleViolation.RoundNotCurrent);
            Assert.Equal(i, (await _first.FindGameAsync(id))!.Players[Buzzer("a")].Score);
        }
    }

    [Fact]
    public async Task A_press_racing_a_skip_never_reopens_the_round()
    {
        var id = await NewGameAsync("a");

        for (var i = 0; i < RaceRepeats; i++)
        {
            var round = await OpenRoundAsync(id);

            var press = Task.Run(() => PressAsync("a", round, _second));
            var skip = Task.Run(() => _first.SkipQuestionAsync(id, round));
            await Task.WhenAll(press, skip);

            // Either may come first, but the skip must always be the final result.
            Assert.True(await press is PressResult.Won or PressResult.RoundNotCurrent);
            Assert.Null((await _first.FindGameAsync(id))!.Round);
        }
    }

    [Fact]
    public async Task A_claim_made_while_a_host_action_is_saving_is_not_overwritten()
    {
        var id = await NewGameAsync("a");
        var round = await OpenRoundAsync(id);
        var claimsSeen = new List<Claim?>();

        await redis.First.Store.UpdateAsync(id, game =>
        {
            claimsSeen.Add(game.Round!.Claim);
            if (claimsSeen.Count == 1)
            {
                // Lands between this update's load and its save.
                Assert.Equal(PressResult.Won, Task.Run(() => PressAsync("a", round, _second)).GetAwaiter().GetResult());
            }

            return game;
        });

        // The first save was refused, so the change ran again and saw the claim.
        Assert.Equal(2, claimsSeen.Count);
        Assert.Null(claimsSeen[0]);
        Assert.NotNull(claimsSeen[1]);
        Assert.NotNull((await _first.FindGameAsync(id))!.Round!.Claim);
    }

    [Fact]
    public async Task A_winning_press_sent_again_still_wins()
    {
        var id = await NewGameAsync("a", "b");
        var round = await OpenRoundAsync(id);
        var press = new Press(Buzzer("a"), round, TimeSpan.Zero);

        Assert.Equal(PressResult.Won, await _first.SubmitPressAsync(press));
        Assert.Equal(PressResult.Won, await _second.SubmitPressAsync(press));
        Assert.Equal(PressResult.AlreadyClaimed, await PressAsync("b", round));
    }

    [Fact]
    public async Task A_buzzer_can_be_in_only_one_game_at_a_time()
    {
        var one = await NewGameAsync("a");
        var two = await NewGameAsync();

        Assert.Equal(GameRuleViolation.BuzzerAlreadyAssigned, await RefusalAsync(_second.AssignBuzzerAsync(two, Buzzer("a"), "Ann")));

        await _first.RemoveBuzzerAsync(one, Buzzer("a"));
        await _second.AssignBuzzerAsync(two, Buzzer("a"), "Ann");
        var round = await OpenRoundAsync(two);
        Assert.Equal(PressResult.Won, await PressAsync("a", round));
    }

    [Fact]
    public async Task Ending_a_game_frees_its_buzzers_and_expires_its_scores()
    {
        var id = await NewGameAsync("a");
        var round = await OpenRoundAsync(id);
        await _first.EndGameAsync(id);

        Assert.Equal(PressResult.NotAssigned, await PressAsync("a", round));
        await NewGameAsync("a");

        var keys = new GameKeys(id);
        foreach (var key in new[] { keys.Game, keys.Players, keys.Scores })
        {
            var lifetime = await redis.First.Redis.GetDatabase().KeyTimeToLiveAsync(key);
            Assert.InRange(lifetime!.Value, TimeSpan.FromHours(23), GameStore.EndedGameLifetime);
        }
    }

    [Fact]
    public async Task Presses_outside_a_game_are_rejected()
    {
        var id = await NewGameAsync("a");
        var round = await OpenRoundAsync(id);

        Assert.Equal(PressResult.NotAssigned, await PressAsync("stranger", round));

        // The claim itself also checks, in case a buzzer is moved after its game was looked up.
        var press = new Press(Buzzer("stranger"), round, TimeSpan.Zero);
        Assert.Equal(PressResult.NotAssigned, await redis.First.Selector.SubmitAsync(id, press));
    }

    [Fact]
    public async Task Changing_an_unknown_game_is_refused()
    {
        Assert.Null(await _first.FindGameAsync("missing"));
        Assert.Equal(GameRuleViolation.GameNotFound, await RefusalAsync(_first.OpenRoundAsync("missing")));
    }

    // Turns a short name such as "a" into a buzzer ID that no other test uses.
    private string Buzzer(string name) => $"{_prefix}-{name}";

    private async Task<string> NewGameAsync(params string[] names)
    {
        var id = (await _first.CreateGameAsync()).Id;
        foreach (var name in names)
        {
            await _first.AssignBuzzerAsync(id, Buzzer(name), name);
        }

        return id;
    }

    private async Task<string> OpenRoundAsync(string gameId) => (await _first.OpenRoundAsync(gameId)).Round!.Id;

    private Task<PressResult> PressAsync(string name, string roundId, IGameActions? service = null) =>
        (service ?? _first).SubmitPressAsync(new Press(Buzzer(name), roundId, TimeSpan.FromMilliseconds(200)));

    // Returns why an action was refused, or null if it succeeded.
    private static async Task<GameRuleViolation?> RefusalAsync(Task<GameState> action)
    {
        try
        {
            await action;
            return null;
        }
        catch (GameRuleException e)
        {
            return e.Violation;
        }
    }
}
