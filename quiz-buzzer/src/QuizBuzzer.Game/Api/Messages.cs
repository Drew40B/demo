using System.Text.RegularExpressions;
using Grpc.Core;
using QuizBuzzer.Contracts;
using QuizBuzzer.Game.Presses;
using QuizBuzzer.Game.Rules;

namespace QuizBuzzer.Game.Api;

/// <summary>Converts between the game's own types and the messages in game.proto.</summary>
/// <remarks>They are separate so that the rules can change without breaking clients.</remarks>
public static partial class Messages
{
    // Game and round IDs have 36 characters.
    private const int MaxIdLength = 64;

    public static GameView ToView(this GameState game) => new()
    {
        GameId = game.Id,
        Version = game.Version,
        QuestionNumber = game.QuestionNumber,
        Round = game.Round?.ToView(),
        Ended = game.Ended,
        Players = { game.Players.Values.Select(player => player.ToView(game)) },
    };

    public static PressOutcome ToOutcome(this PressResult result) => result switch
    {
        PressResult.Won => PressOutcome.Won,
        PressResult.AlreadyClaimed => PressOutcome.AlreadyClaimed,
        PressResult.RoundNotCurrent => PressOutcome.RoundNotCurrent,
        PressResult.LockedOut => PressOutcome.LockedOut,
        PressResult.NotAssigned => PressOutcome.NotAssigned,
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, null),
    };

    public static Refusal ToRefusal(this GameRuleViolation violation) => violation switch
    {
        GameRuleViolation.GameNotFound => Refusal.GameNotFound,
        GameRuleViolation.GameEnded => Refusal.GameEnded,
        GameRuleViolation.QuestionInProgress => Refusal.QuestionInProgress,
        GameRuleViolation.NoPlayers => Refusal.NoPlayers,
        GameRuleViolation.BuzzerAlreadyAssigned => Refusal.BuzzerAlreadyAssigned,
        GameRuleViolation.BuzzerNotAssigned => Refusal.BuzzerNotAssigned,
        GameRuleViolation.RoundNotCurrent => Refusal.RoundNotCurrent,
        GameRuleViolation.RoundNotClaimed => Refusal.RoundNotClaimed,
        _ => throw new ArgumentOutOfRangeException(nameof(violation), violation, null),
    };

    /// <summary>Returns an ID from a request, or refuses the request if it is missing or too long.</summary>
    /// <remarks>In gRPC, a text field that was not set arrives as an empty string.</remarks>
    public static string Require(string value, string field, int maxLength = MaxIdLength) =>
        string.IsNullOrWhiteSpace(value) || value.Length > maxLength ? throw Invalid(field) : value;

    /// <summary>Returns a buzzer ID, or refuses the request if it does not look like one.</summary>
    public static string RequireBuzzerId(string value) =>
        BuzzerId().IsMatch(value) ? value : throw Invalid("buzzer_id");

    /// <summary>Returns a player's name, or refuses the request if it is missing or too long.</summary>
    public static string RequirePlayerName(string value) =>
        Require(value, "player_name", GameLimits.MaxPlayerNameLength);

    /// <summary>The error for a missing or invalid value.</summary>
    public static RpcException Invalid(string field) =>
        new(new Status(StatusCode.InvalidArgument, $"A valid {field} is required."));

    private static RoundView ToView(this Round round) => new()
    {
        RoundId = round.Id,
        Winner = round.Claim is { } claim
            ? new WinnerView { BuzzerId = claim.BuzzerId, ReactionMs = (uint)claim.ReactionTime.TotalMilliseconds }
            : null,
    };

    private static PlayerView ToView(this Player player, GameState game) => new()
    {
        BuzzerId = player.BuzzerId,
        Name = player.Name,
        Score = player.Score,
        LockedOut = player.LockedOut,
        Open = game.IsOpenFor(player),
        Online = game.OnlineBuzzers.Contains(player.BuzzerId),
    };

    [GeneratedRegex($@"\A{GameLimits.BuzzerIdPattern}\z")]
    private static partial Regex BuzzerId();
}
