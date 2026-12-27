using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Rules;
using QuizBuzzer.Game.Storage;

namespace QuizBuzzer.Game;

/// <summary>Everything a host or buzzer can do.</summary>
/// <remarks>
/// Host actions return the new state, or throw <see cref="GameRuleException"/> if the rules do not allow them.
/// Those that take a round ID name the round the host is acting on. If it is no longer the current round, for
/// example because they clicked twice, the action is refused instead of affecting the next round.
/// </remarks>
public interface IGameActions
{
    Task<GameState> CreateGameAsync();

    /// <summary>Returns the IDs of games that have not ended.</summary>
    Task<IReadOnlyList<string>> ListActiveGamesAsync();

    /// <summary>Returns a game, or null if it does not exist or has expired.</summary>
    Task<GameState?> FindGameAsync(string gameId);

    Task<GameState> AssignBuzzerAsync(string gameId, string buzzerId, string playerName);

    /// <summary>Removes a buzzer, and its score with it.</summary>
    Task<GameState> RemoveBuzzerAsync(string gameId, string buzzerId);

    /// <summary>Starts the next question by opening its first round.</summary>
    Task<GameState> OpenRoundAsync(string gameId);

    /// <summary>Gives the winner a point and ends the question.</summary>
    Task<GameState> MarkRightAsync(string gameId, string roundId);

    /// <summary>Locks the winner out and opens a new round, or ends the question if nobody is left.</summary>
    Task<GameState> MarkWrongAsync(string gameId, string roundId);

    /// <summary>Ends the question without a point.</summary>
    Task<GameState> SkipQuestionAsync(string gameId, string roundId);

    /// <summary>Ends the game and frees its buzzers.</summary>
    Task<GameState> EndGameAsync(string gameId);

    /// <summary>Finds the game a buzzer is in, then tries to claim the round for it.</summary>
    Task<PressResult> SubmitPressAsync(Press press);
}

/// <summary>Carries out host actions and presses. Holds no game state.</summary>
/// <remarks>
/// Host actions and presses take different paths:
/// <list type="bullet">
/// <item>A host action loads the game, applies a rule from <see cref="GameState"/> and saves the result,
/// starting again if the game changed in the meantime. See <see cref="IGameStore.UpdateAsync"/>.</item>
/// <item>A press is decided by a script inside Redis, because many can arrive at the same moment
/// and only one may win. See <see cref="IWinnerSelector"/>.</item>
/// </list>
/// The class is partial because the body of <see cref="LogPress"/> is generated during the build,
/// from its <see cref="LoggerMessageAttribute"/>.
/// </remarks>
public sealed partial class GameActions(IGameStore store, IWinnerSelector winnerSelector, ILogger<GameActions> logger)
    : IGameActions
{
    public Task<GameState> CreateGameAsync() => store.CreateAsync(NewId());

    public Task<IReadOnlyList<string>> ListActiveGamesAsync() => store.ListActiveAsync();

    public Task<GameState?> FindGameAsync(string gameId) => store.FindAsync(gameId);

    public Task<GameState> AssignBuzzerAsync(string gameId, string buzzerId, string playerName) =>
        store.UpdateAsync(gameId, game => game.AssignBuzzer(buzzerId, playerName));

    public Task<GameState> RemoveBuzzerAsync(string gameId, string buzzerId) =>
        store.UpdateAsync(gameId, game => game.RemoveBuzzer(buzzerId));

    public Task<GameState> OpenRoundAsync(string gameId) =>
        store.UpdateAsync(gameId, game => game.OpenRound(NewId()));

    public Task<GameState> MarkRightAsync(string gameId, string roundId) =>
        store.UpdateAsync(gameId, game => game.MarkRight(roundId));

    // The new ID is for the round that opens for the remaining players.
    public Task<GameState> MarkWrongAsync(string gameId, string roundId) =>
        store.UpdateAsync(gameId, game => game.MarkWrong(roundId, NewId()));

    public Task<GameState> SkipQuestionAsync(string gameId, string roundId) =>
        store.UpdateAsync(gameId, game => game.SkipQuestion(roundId));

    public Task<GameState> EndGameAsync(string gameId) =>
        store.UpdateAsync(gameId, game => game.End());

    public async Task<PressResult> SubmitPressAsync(Press press)
    {
        // The claim checks the assignment again, in case the buzzer is moved after this lookup.
        var gameId = await store.FindGameOfBuzzerAsync(press.BuzzerId);
        var result = gameId is null ? PressResult.NotAssigned : await winnerSelector.SubmitAsync(gameId, press);
        LogPress(press.BuzzerId, press.RoundId, press.ReactionTime.TotalMilliseconds, result);

        return result;
    }

    // Unique without coordination, so any copy of the service can create games and rounds.
    private static string NewId() => Guid.NewGuid().ToString();

    [LoggerMessage(LogLevel.Information, "Press from {BuzzerId} in round {RoundId} after {ReactionMs} ms: {Result}")]
    private partial void LogPress(string buzzerId, string roundId, double reactionMs, PressResult result);
}
