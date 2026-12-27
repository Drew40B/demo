using QuizBuzzer.Game.Rules;
using Xunit;

namespace QuizBuzzer.Game.Tests;

public class GameRulesTests
{
    private static readonly GameState TwoPlayers =
        new GameState("game").AssignBuzzer("a", "Ann").AssignBuzzer("b", "Bob");

    [Fact]
    public void Opening_a_round_starts_the_next_question()
    {
        var game = TwoPlayers.OpenRound("r1");

        Assert.Equal(1, game.QuestionNumber);
        Assert.Equal(new Round("r1"), game.Round);
    }

    [Fact]
    public void A_right_answer_scores_a_point_and_ends_the_question()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkRight("r1");

        Assert.Equal(1, game.Players["a"].Score);
        Assert.Equal(0, game.Players["b"].Score);
        Assert.Null(game.Round);
    }

    [Fact]
    public void A_wrong_answer_locks_the_player_out_and_opens_a_new_round()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkWrong("r1", "r2");

        Assert.True(game.Players["a"].LockedOut);
        Assert.Equal(0, game.Players["a"].Score);
        Assert.False(game.Players["b"].LockedOut);
        Assert.Equal(new Round("r2"), game.Round);
        Assert.Equal(1, game.QuestionNumber);
    }

    [Fact]
    public void Buzzers_are_open_until_someone_wins_except_for_locked_out_players()
    {
        var open = TwoPlayers.OpenRound("r1");
        var claimed = ClaimedBy(open, "a");
        var next = claimed.MarkWrong("r1", "r2");

        Assert.Equal([false, false], OpenFor(TwoPlayers));
        Assert.Equal([true, true], OpenFor(open));
        Assert.Equal([false, false], OpenFor(claimed));
        Assert.Equal([false, true], OpenFor(next));

        static IEnumerable<bool> OpenFor(GameState game) => game.Players.Values.Select(game.IsOpenFor);
    }

    [Fact]
    public void The_question_ends_when_every_player_is_locked_out()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkWrong("r1", "r2");
        game = ClaimedBy(game, "b").MarkWrong("r2", "r3");

        Assert.Null(game.Round);
    }

    [Fact]
    public void Lockouts_are_cleared_for_the_next_question()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkWrong("r1", "r2").SkipQuestion("r2").OpenRound("r3");

        Assert.All(game.Players.Values, player => Assert.False(player.LockedOut));
        Assert.Equal(2, game.QuestionNumber);
    }

    [Fact]
    public void Skipping_ends_the_question_even_after_a_claim()
    {
        var open = TwoPlayers.OpenRound("r1");

        Assert.Null(open.SkipQuestion("r1").Round);
        Assert.Null(ClaimedBy(open, "a").SkipQuestion("r1").Round);
    }

    [Fact]
    public void Actions_on_an_old_round_are_refused()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkWrong("r1", "r2");

        AssertRefused(GameRuleViolation.RoundNotCurrent, () => game.MarkRight("r1"));
        AssertRefused(GameRuleViolation.RoundNotCurrent, () => game.MarkWrong("r1", "r3"));
        AssertRefused(GameRuleViolation.RoundNotCurrent, () => game.SkipQuestion("r1"));
    }

    [Fact]
    public void An_unclaimed_round_cannot_be_marked()
    {
        var game = TwoPlayers.OpenRound("r1");

        AssertRefused(GameRuleViolation.RoundNotClaimed, () => game.MarkRight("r1"));
        AssertRefused(GameRuleViolation.RoundNotClaimed, () => game.MarkWrong("r1", "r2"));
    }

    [Fact]
    public void Players_and_rounds_cannot_change_during_a_question()
    {
        var game = TwoPlayers.OpenRound("r1");

        AssertRefused(GameRuleViolation.QuestionInProgress, () => game.AssignBuzzer("c", "Cat"));
        AssertRefused(GameRuleViolation.QuestionInProgress, () => game.RemoveBuzzer("a"));
        AssertRefused(GameRuleViolation.QuestionInProgress, () => game.OpenRound("r2"));
    }

    [Fact]
    public void Removing_a_buzzer_removes_its_score()
    {
        var game = ClaimedBy(TwoPlayers.OpenRound("r1"), "a").MarkRight("r1").RemoveBuzzer("a").AssignBuzzer("a", "Ann");

        Assert.Equal(0, game.Players["a"].Score);
    }

    [Fact]
    public void Invalid_assignments_are_refused()
    {
        AssertRefused(GameRuleViolation.BuzzerAlreadyAssigned, () => TwoPlayers.AssignBuzzer("a", "Cat"));
        AssertRefused(GameRuleViolation.BuzzerNotAssigned, () => TwoPlayers.RemoveBuzzer("c"));
        Assert.Throws<ArgumentException>(() => TwoPlayers.AssignBuzzer("c", " "));
    }

    [Fact]
    public void A_round_needs_a_player() =>
        AssertRefused(GameRuleViolation.NoPlayers, () => new GameState("game").OpenRound("r1"));

    [Fact]
    public void Nothing_can_happen_after_the_game_ends()
    {
        var game = TwoPlayers.OpenRound("r1").End();

        Assert.Null(game.Round);
        AssertRefused(GameRuleViolation.GameEnded, () => game.OpenRound("r2"));
        AssertRefused(GameRuleViolation.GameEnded, () => game.SkipQuestion("r1"));
        AssertRefused(GameRuleViolation.GameEnded, () => game.AssignBuzzer("c", "Cat"));
        AssertRefused(GameRuleViolation.GameEnded, () => game.End());
    }

    // Claims are made in Redis, so these tests set one directly.
    private static GameState ClaimedBy(GameState game, string buzzerId) =>
        game with { Round = game.Round! with { Claim = new Claim(buzzerId, TimeSpan.FromMilliseconds(200)) } };

    private static void AssertRefused(GameRuleViolation violation, Func<GameState> action) =>
        Assert.Equal(violation, Assert.Throws<GameRuleException>(action).Violation);
}
