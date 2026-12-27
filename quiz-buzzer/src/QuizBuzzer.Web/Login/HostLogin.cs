using System.Security.Claims;
using Grpc.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Web.Login;

/// <summary>Signs the host in.</summary>
public interface IHostLogin
{
    /// <summary>
    /// Checks the password with the auth service and stores the login in a cookie. Returns null if that worked, or
    /// a message for the user if not.
    /// </summary>
    Task<string?> SignInAsync(HttpContext context, string username, string password);
}

/// <summary>Keeps the host's token inside the encrypted cookie, where scripts in the browser cannot read it.</summary>
public sealed partial class HostLogin(AuthService.AuthServiceClient auth, ILogger<HostLogin> logger) : IHostLogin
{
    /// <summary>The name of the claim that holds the token for the game service.</summary>
    public const string TokenClaim = "game-token";

    public async Task<string?> SignInAsync(HttpContext context, string username, string password)
    {
        LoginResponse login;
        try
        {
            login = await auth.LoginAsync(
                new() { Username = username, Password = password },
                deadline: DateTime.UtcNow.AddSeconds(5),
                cancellationToken: context.RequestAborted);
        }
        catch (RpcException e) when (e.StatusCode == StatusCode.Unauthenticated)
        {
            return "The username or password is wrong.";
        }
        catch (RpcException e)
        {
            LogFailed(e.Status);
            return "Signing in is not available right now. Please try again.";
        }

        var identity = new ClaimsIdentity(
            [new(ClaimTypes.Name, username), new(TokenClaim, login.Token)],
            CookieAuthenticationDefaults.AuthenticationScheme);
        await context.SignInAsync(
            new ClaimsPrincipal(identity),
            new() { IsPersistent = true, ExpiresUtc = login.ExpiresAt.ToDateTimeOffset() });

        return null;
    }

    [LoggerMessage(LogLevel.Error, "The auth service could not be used: {Status}")]
    private partial void LogFailed(Status status);
}
