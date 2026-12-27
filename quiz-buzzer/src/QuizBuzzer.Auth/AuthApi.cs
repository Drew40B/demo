using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Auth;

/// <summary>Receives logins from the web app.</summary>
/// <remarks>The interface is the base class generated from auth.proto.</remarks>
public sealed partial class AuthApi(IHostAccount account, ITokenIssuer tokens, ILogger<AuthApi> logger)
    : AuthService.AuthServiceBase
{
    public override Task<LoginResponse> Login(LoginRequest request, ServerCallContext context)
    {
        // The username is not logged, because people sometimes type their password there.
        if (!account.Check(request.Username, request.Password))
        {
            LogRefused();
            throw new RpcException(new Status(StatusCode.Unauthenticated, "The username or password is wrong."));
        }

        var (token, expiresAt) = tokens.Issue(request.Username);
        LogAccepted(expiresAt);

        return Task.FromResult(new LoginResponse { Token = token, ExpiresAt = expiresAt.ToTimestamp() });
    }

    [LoggerMessage(LogLevel.Information, "The host logged in, until {ExpiresAt}")]
    private partial void LogAccepted(DateTimeOffset expiresAt);

    [LoggerMessage(LogLevel.Warning, "A login was refused")]
    private partial void LogRefused();
}
