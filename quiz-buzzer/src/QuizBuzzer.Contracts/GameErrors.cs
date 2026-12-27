namespace QuizBuzzer.Contracts;

/// <summary>How the game service reports a broken rule, and the web app reads it.</summary>
public static class GameErrors
{
    /// <summary>The trailer that holds the name of a <see cref="Refusal"/>.</summary>
    public const string RefusalTrailer = "game-rule-violation";
}
