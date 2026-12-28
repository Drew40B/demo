using System.Collections.Immutable;

namespace QuizBuzzer.Game.Rules;

/// <summary>A player, identified by their buzzer. The score belongs to the buzzer.</summary>
public sealed record Player(string BuzzerId, string Name, int Score = 0, bool LockedOut = false);

/// <summary>The press that won a round.</summary>
public sealed record Claim(string BuzzerId, TimeSpan ReactionTime);

/// <summary>One period when buzzers are open. It closes when a press claims it.</summary>
public sealed record Round(string Id, Claim? Claim = null);

/// <summary>
/// A game and its rules. Each action returns the new state, or throws <see cref="GameRuleException"/>
/// if the rules do not allow it. Presses are not handled here: they are claimed atomically in Redis.
/// </summary>
/// <remarks>
/// A question goes through these steps:
/// <code>
/// between questions (Round is null)
///   -> OpenRound:    round open (Claim is null)
///   -> a press wins: round claimed (Claim is set)
///   -> MarkRight:    between questions, and the winner scores
///   -> MarkWrong:    a new round opens, or between questions if everyone is locked out
/// </code>
/// SkipQuestion returns to between questions from any round. The state is immutable, so an action
/// can safely be applied again to a newer state if saving the first result fails.
/// </remarks>
public sealed record GameState(string Id)
{
    /// <summary>Increases with every stored change, so that simultaneous changes are detected.</summary>
    public long Version { get; init; }

    /// <summary>The current or latest question, counting from 1. It is 0 before the first.</summary>
    public int QuestionNumber { get; init; }

    /// <summary>The current round, or null between questions.</summary>
    public Round? Round { get; init; }

    /// <summary>Whether the host has ended the game. No action is allowed after that.</summary>
    public bool Ended { get; init; }

    /// <summary>Players by buzzer ID, sorted so that the order is always the same.</summary>
    public ImmutableSortedDictionary<string, Player> Players { get; init; } =
        ImmutableSortedDictionary.Create<string, Player>(StringComparer.Ordinal);

    /// <summary>Every buzzer that was connected when the game was loaded, including those of other games.</summary>
    /// <remarks>Only for showing to the host. It is stored separately, and no rule depends on it.</remarks>
    public IReadOnlySet<string> OnlineBuzzers { get; init; } = ImmutableHashSet<string>.Empty;

    /// <summary>Whether a press from this player would be accepted now.</summary>
    /// <remarks>Used to tell players. ClaimRound.lua checks the same when a press arrives, and has the final say.</remarks>
    public bool IsOpenFor(Player player) => Round is { Claim: null } && !player.LockedOut;

    /// <summary>Adds a player with no score.</summary>
    /// <remarks>
    /// This checks only this game. <see cref="Storage.GameStore"/> checks that the buzzer is not in another.
    /// </remarks>
    public GameState AssignBuzzer(string buzzerId, string playerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buzzerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerName);
        RequireBetweenQuestions();
        if (Players.ContainsKey(buzzerId))
        {
            throw new GameRuleException(GameRuleViolation.BuzzerAlreadyAssigned);
        }

        return this with { Players = Players.Add(buzzerId, new Player(buzzerId, playerName)) };
    }

    /// <summary>Removes a buzzer, and its score with it.</summary>
    public GameState RemoveBuzzer(string buzzerId)
    {
        RequireBetweenQuestions();
        if (!Players.ContainsKey(buzzerId))
        {
            throw new GameRuleException(GameRuleViolation.BuzzerNotAssigned);
        }

        return this with { Players = Players.Remove(buzzerId) };
    }

    /// <summary>Starts the next question by opening its first round.</summary>
    public GameState OpenRound(string roundId)
    {
        RequireBetweenQuestions();
        if (Players.IsEmpty)
        {
            throw new GameRuleException(GameRuleViolation.NoPlayers);
        }

        return this with
        {
            QuestionNumber = QuestionNumber + 1,
            Round = new Round(roundId),
            // Lockouts last for one question, so everyone can play again.
            Players = Players.SetItems(Players.Select(p => KeyValuePair.Create(p.Key, p.Value with { LockedOut = false }))),
        };
    }

    /// <summary>Gives the winner a point and ends the question.</summary>
    public GameState MarkRight(string roundId)
    {
        var winner = RequireWinner(roundId);

        return this with { Round = null, Players = Players.SetItem(winner.BuzzerId, winner with { Score = winner.Score + 1 }) };
    }

    /// <summary>Locks the winner out and opens a new round, or ends the question if nobody is left.</summary>
    public GameState MarkWrong(string roundId, string nextRoundId)
    {
        var winner = RequireWinner(roundId);
        var players = Players.SetItem(winner.BuzzerId, winner with { LockedOut = true });

        return this with
        {
            Players = players,
            Round = players.Values.All(p => p.LockedOut) ? null : new Round(nextRoundId),
        };
    }

    /// <summary>Ends the question without a point, whether or not the round has been claimed.</summary>
    public GameState SkipQuestion(string roundId)
    {
        RequireCurrentRound(roundId);

        return this with { Round = null };
    }

    /// <summary>Ends the game at any point, abandoning any open question.</summary>
    public GameState End()
    {
        RequireNotEnded();

        return this with { Ended = true, Round = null };
    }

    // The Require methods check that an action is allowed, and throw if it is not.
    private void RequireNotEnded()
    {
        if (Ended)
        {
            throw new GameRuleException(GameRuleViolation.GameEnded);
        }
    }

    // Players can change only between questions. Otherwise a locked-out player could leave and rejoin
    // to clear the lockout.
    private void RequireBetweenQuestions()
    {
        RequireNotEnded();
        if (Round is not null)
        {
            throw new GameRuleException(GameRuleViolation.QuestionInProgress);
        }
    }

    // Naming the round makes a repeated or late host action harmless.
    private Round RequireCurrentRound(string roundId)
    {
        RequireNotEnded();

        return Round is { } round && round.Id == roundId
            ? round
            : throw new GameRuleException(GameRuleViolation.RoundNotCurrent);
    }

    // An answer can be marked only once somebody has claimed the round.
    private Player RequireWinner(string roundId)
    {
        var claim = RequireCurrentRound(roundId).Claim
            ?? throw new GameRuleException(GameRuleViolation.RoundNotClaimed);

        // Always present, because buzzers cannot be removed during a question.
        return Players[claim.BuzzerId];
    }
}
