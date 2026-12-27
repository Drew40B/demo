namespace QuizBuzzer.Mqtt;

/// <summary>The MQTT topics. The broker's permissions.acl uses the same names.</summary>
public static class BuzzerTopics
{
    public const string AllPresses = "buzzers/+/press";
    public const string AllStatuses = "buzzers/+/status";

    public static string Press(string buzzerId) => $"buzzers/{buzzerId}/press";

    public static string State(string buzzerId) => $"buzzers/{buzzerId}/state";

    public static string Status(string buzzerId) => $"buzzers/{buzzerId}/status";

    /// <summary>
    /// Splits a topic such as buzzers/web-01/press into the buzzer ID and the kind of message. The ID can be
    /// trusted, because the broker lets a buzzer publish only to topics that contain its own.
    /// </summary>
    public static (string BuzzerId, string Kind) Parse(string topic) => topic.Split('/') switch
    {
        ["buzzers", var id, var kind] => (id, kind),
        _ => throw new FormatException($"Unexpected topic '{topic}'."),
    };
}
