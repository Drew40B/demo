using StackExchange.Redis;

namespace QuizBuzzer.Game.Storage;

/// <summary>The Redis keys that hold one game.</summary>
public sealed record GameKeys(string GameId)
{
    /// <summary>Set of the IDs of games that have not ended.</summary>
    public static readonly RedisKey ActiveGames = "games";

    /// <summary>Set of the IDs of buzzers that are connected.</summary>
    public static readonly RedisKey OnlineBuzzers = "online-buzzers";

    /// <summary>
    /// Publish/subscribe channel that announces every stored change. Each message is the ID of the game that changed.
    /// </summary>
    public static readonly RedisChannel Changes = RedisChannel.Literal("game-changes");

    /// <summary>Hash of the version, question and round. Its fields are in <see cref="GameFields"/>.</summary>
    public RedisKey Game => $"game:{GameId}";

    /// <summary>Hash of buzzer ID to player name.</summary>
    public RedisKey Players => $"game:{GameId}:players";

    /// <summary>Hash of buzzer ID to score.</summary>
    public RedisKey Scores => $"game:{GameId}:scores";

    /// <summary>Set of buzzer IDs locked out of the current question. Cleared when the next one opens.</summary>
    public RedisKey Lockouts => $"game:{GameId}:lockouts";

    /// <summary>The ID of the game a buzzer is assigned to.</summary>
    public static RedisKey Buzzer(string buzzerId) => $"buzzer:{buzzerId}";
}

/// <summary>Field names in the game hash. ClaimRound.lua uses the same names.</summary>
public static class GameFields
{
    public const string Version = "version";
    public const string Question = "question";
    public const string Ended = "ended";
    // Present only while a question is in progress.
    public const string RoundId = "round_id";
    // Present only once the round has been claimed.
    public const string Winner = "winner";
    public const string ReactionMs = "reaction_ms";
}
