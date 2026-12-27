using System.Text.Json;

namespace QuizBuzzer.Mqtt;

/// <summary>What a buzzer sends when it is pressed.</summary>
/// <param name="RoundId">The round that the buzzer was told is open.</param>
/// <param name="ReactionMs">Time since the buzzer learned that the round was open.</param>
public sealed record PressMessage(string RoundId, uint ReactionMs);

/// <summary>What a buzzer needs to know. The broker keeps the latest one for when the buzzer reconnects.</summary>
/// <param name="Assigned">Whether the buzzer is in a game.</param>
/// <param name="RoundId">The current round, or null between questions.</param>
/// <param name="Open">Whether this buzzer can be pressed. False if its player is locked out.</param>
/// <param name="Led">Whether the light is on, which means that this buzzer won the round.</param>
public sealed record BuzzerState(bool Assigned, string? RoundId = null, bool Open = false, bool Led = false)
{
    public static readonly BuzzerState Unassigned = new(false);
}

/// <summary>The contents of a status message, which is plain text.</summary>
public static class BuzzerStatus
{
    public const string Online = "online";
    public const string Offline = "offline";
}

/// <summary>Converts messages to and from JSON.</summary>
public static class MessageJson
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        // A press without a round ID is an error, not a press with an empty one.
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static string Write<T>(T message) => JsonSerializer.Serialize(message, Options);

    /// <summary>Returns null if the text is not a valid message.</summary>
    public static T? Read<T>(string text) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
