namespace QuizBuzzer.Contracts;

/// <summary>What the game service accepts. The web app checks the same first, to give a clearer message.</summary>
public static class GameLimits
{
    /// <summary>A regular expression for a whole buzzer ID, such as web-01 or pico-01.</summary>
    public const string BuzzerIdPattern = "[a-z]{1,16}-[0-9]{1,6}";

    public const int MaxPlayerNameLength = 30;
}
