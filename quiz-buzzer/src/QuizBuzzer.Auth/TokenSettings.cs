namespace QuizBuzzer.Auth;

/// <summary>Settings for the host's tokens, from the "Tokens" section.</summary>
public sealed class TokenSettings
{
    public static readonly TimeSpan MaximumLifetime = TimeSpan.FromDays(1);

    /// <summary>The folder with the key that signs tokens, in tls.crt and tls.key.</summary>
    public string SigningPath { get; set; } = "";

    /// <summary>
    /// How long a login lasts, as hours:minutes:seconds. The default is long enough for an evening's quiz. A token cannot
    /// be withdrawn, so it should not last much longer than it is needed.
    /// </summary>
    public TimeSpan Lifetime { get; set; } = TimeSpan.FromHours(4);
}
