namespace QuizBuzzer.Contracts;

/// <summary>What the auth service puts in a host's token, and the game service expects to find there.</summary>
public static class HostTokens
{
    public const string Issuer = "quiz-buzzer-auth";
    public const string Audience = "quiz-buzzer-game";
    public const string RoleClaim = "role";
    public const string HostRole = "host";
}
