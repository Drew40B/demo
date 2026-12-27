using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Auth;

/// <summary>Issues tokens that prove to the game service that the host logged in.</summary>
public interface ITokenIssuer
{
    (string Token, DateTimeOffset ExpiresAt) Issue(string username);
}

/// <summary>Signs tokens with a private key that only this service has.</summary>
public sealed class TokenIssuer : ITokenIssuer
{
    private readonly TimeSpan _lifetime;
    private readonly SigningCredentials _credentials;

    public TokenIssuer(IOptions<TokenSettings> settings)
    {
        _lifetime = settings.Value.Lifetime;

        // A key of its own, not the one that encrypts connections, so that each can do only one thing.
        var folder = settings.Value.SigningPath;
        var certificate = X509Certificate2.CreateFromPemFile(
            Path.Combine(folder, "tls.crt"), Path.Combine(folder, "tls.key"));
        _credentials = new(new ECDsaSecurityKey(certificate.GetECDsaPrivateKey()), SecurityAlgorithms.EcdsaSha256);
    }

    public (string Token, DateTimeOffset ExpiresAt) Issue(string username)
    {
        var now = DateTimeOffset.UtcNow;
        var expiresAt = now + _lifetime;
        var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = HostTokens.Issuer,
            Audience = HostTokens.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = username,
                [HostTokens.RoleClaim] = HostTokens.HostRole,
            },
            SigningCredentials = _credentials,
        });

        return (token, expiresAt);
    }
}
