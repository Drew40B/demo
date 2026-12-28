using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace QuizBuzzer.Emulator;

/// <summary>Remembers in the player's browser which buzzer is theirs. Players need no account.</summary>
/// <remarks>The cookie is encrypted, so a player cannot change it to get someone else's buzzer.</remarks>
public static class PlayerCookie
{
    private const string BuzzerClaim = "buzzer";
    private const string KeyClaim = "key";

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    /// <summary>Stores a lease in the player's cookie.</summary>
    public static Task WriteAsync(HttpContext context, BuzzerLease lease)
    {
        var identity = new ClaimsIdentity(
            [new(BuzzerClaim, lease.BuzzerId), new(KeyClaim, lease.Key)],
            CookieAuthenticationDefaults.AuthenticationScheme);

        return context.SignInAsync(
            new ClaimsPrincipal(identity),
            new() { IsPersistent = true, ExpiresUtc = DateTimeOffset.UtcNow + Lifetime });
    }

    /// <summary>Returns the lease from the player's cookie, or null if there is none.</summary>
    public static BuzzerLease? Read(ClaimsPrincipal player) =>
        player.FindFirstValue(BuzzerClaim) is { } buzzerId && player.FindFirstValue(KeyClaim) is { } key
            ? new(buzzerId, key)
            : null;
}
