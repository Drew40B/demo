using QuizBuzzer.Contracts;
using QuizBuzzer.Mqtt;
using Xunit;

namespace QuizBuzzer.Gateway.Tests;

public class BuzzerStatesTests
{
    private readonly BuzzerStates _states = new();

    [Fact]
    public void Each_player_is_told_what_a_round_means_for_them()
    {
        var game = Game("g", Player("a", open: true), Player("b"));
        game.Round = new() { RoundId = "r1" };

        var open = _states.Update(Snapshot(game));
        Assert.Equal(new BuzzerState(true, "r1", Open: true), open["a"]);
        Assert.Equal(new BuzzerState(true, "r1", Open: false), open["b"]);

        // Only the winner's light goes on. Nothing changes for the player whose buzzer was already closed.
        game.Round.Winner = new() { BuzzerId = "a" };
        game.Players[0].Open = false;
        var won = Assert.Single(_states.Update(Change(game)));
        Assert.Equal("a", won.Key);
        Assert.Equal(new BuzzerState(true, "r1", Open: false, Led: true), won.Value);

        game.Round = null;
        Assert.All(_states.Update(Change(game)).Values, state => Assert.Equal(new BuzzerState(true), state));
    }

    [Fact]
    public void Buzzers_are_released_when_removed_or_when_the_game_ends()
    {
        _states.Update(Snapshot(Game("g", Player("a"), Player("b"))));

        var removed = _states.Update(Change(Game("g", Player("b"))));
        Assert.Equal(BuzzerState.Unassigned, Assert.Single(removed, s => s.Key == "a").Value);

        var ended = Game("g", Player("b"));
        ended.Ended = true;
        Assert.Equal(BuzzerState.Unassigned, Assert.Single(_states.Update(Change(ended))).Value);
    }

    [Fact]
    public void A_game_missing_from_a_new_snapshot_has_ended()
    {
        _states.Update(Snapshot(Game("g", Player("a"))));

        Assert.Equal(BuzzerState.Unassigned, Assert.Single(_states.Update(Snapshot())).Value);
    }

    [Fact]
    public void Nobody_is_told_anything_before_the_first_snapshot()
    {
        Assert.Empty(_states.Repeat("a"));
        Assert.Empty(_states.Repeat("old"));
        Assert.Empty(_states.RepeatAll());

        // "old" was in a game that ended while the gateway was not running, so the broker still has its old state.
        var states = _states.Update(Snapshot(Game("g", Player("a"))));
        Assert.Equal(new BuzzerState(true), states["a"]);
        Assert.Equal(BuzzerState.Unassigned, states["old"]);
    }

    [Fact]
    public void States_are_repeated_only_when_asked()
    {
        var game = Game("g", Player("a"), Player("b"));
        Assert.Equal(2, _states.Update(Snapshot(game)).Count);

        Assert.Empty(_states.Update(Snapshot(game)));
        Assert.Equal("a", Assert.Single(_states.Repeat("a")).Key);
        Assert.Equal(2, _states.RepeatAll().Count);
    }

    private static GamesUpdate Snapshot(params GameView[] games) => new() { Snapshot = true, Games = { games } };

    private static GamesUpdate Change(params GameView[] games) => new() { Games = { games } };

    private static GameView Game(string id, params PlayerView[] players) => new() { GameId = id, Players = { players } };

    private static PlayerView Player(string id, bool open = false) => new() { BuzzerId = id, Open = open };
}
