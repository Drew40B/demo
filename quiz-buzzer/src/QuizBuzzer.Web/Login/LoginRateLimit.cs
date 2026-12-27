using System.Threading.RateLimiting;

namespace QuizBuzzer.Web.Login;

/// <summary>Allows each address ten login attempts a minute.</summary>
public static class LoginRateLimit
{
    public const string Policy = "login";

    public static RateLimitPartition<string> GetPartition(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method))
        {
            return RateLimitPartition.GetNoLimiter("");
        }

        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(
            address, _ => new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) });
    }
}
