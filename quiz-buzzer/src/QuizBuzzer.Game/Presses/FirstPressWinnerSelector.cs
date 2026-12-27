using QuizBuzzer.Game.Storage;
using StackExchange.Redis;

namespace QuizBuzzer.Game.Presses;

/// <summary>Decides which press wins a round, and records the winner.</summary>
/// <remarks>An interface, so that a fairer rule based on reaction times can replace the current one.</remarks>
public interface IWinnerSelector
{
    Task<PressResult> SubmitAsync(string gameId, Press press);
}

/// <summary>The first valid press to reach Redis wins.</summary>
/// <remarks>The decision is made in ClaimRound.lua. This class only runs it and reads the result.</remarks>
public sealed class FirstPressWinnerSelector(IConnectionMultiplexer redis) : IWinnerSelector
{
    private static readonly string ClaimScript = ReadScript();

    public async Task<PressResult> SubmitAsync(string gameId, Press press)
    {
        var keys = new GameKeys(gameId);
        var result = await redis.GetDatabase().ScriptEvaluateAsync(
            ClaimScript,
            // The script finds these by position, so their order must match its KEYS and ARGV.
            [keys.Game, keys.Players, keys.Lockouts],
            [
                press.RoundId,
                press.BuzzerId,
                (long)press.ReactionTime.TotalMilliseconds,
                GameKeys.Changes.ToString(),
                gameId,
            ]);

        return Enum.Parse<PressResult>(result.ToString());
    }

    // The project file embeds the script in the assembly, so there is no separate file to deploy.
    private static string ReadScript()
    {
        using var stream = typeof(FirstPressWinnerSelector).Assembly.GetManifestResourceStream("ClaimRound.lua")!;
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
