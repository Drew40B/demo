using System.Security.Cryptography.X509Certificates;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QuizBuzzer.Contracts;

namespace QuizBuzzer.Game.Tests;

/// <summary>Creates host tokens like the auth service does, and faulty ones.</summary>
public static class TestTokens
{
    private static readonly X509Certificate2 Signer = TestCertificates.Trusted.Issue("host-tokens").Own;

    /// <summary>Writes the public certificate that the game service checks tokens with, and returns its path.</summary>
    public static string WriteCertificate(string folder)
    {
        var file = Path.Combine(folder, "tokens.crt");
        File.WriteAllText(file, Signer.ExportCertificatePem());

        return file;
    }

    /// <summary>Creates a valid token, except for the parts that are given.</summary>
    public static string Create(
        string role = HostTokens.HostRole,
        string audience = HostTokens.Audience,
        TimeSpan? lifetime = null,
        X509Certificate2? signer = null)
    {
        var expires = DateTime.UtcNow + (lifetime ?? TimeSpan.FromMinutes(5));

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = HostTokens.Issuer,
            Audience = audience,
            NotBefore = expires.AddHours(-1),
            Expires = expires,
            Claims = new Dictionary<string, object> { [HostTokens.RoleClaim] = role },
            SigningCredentials = new(
                new ECDsaSecurityKey((signer ?? Signer).GetECDsaPrivateKey()), SecurityAlgorithms.EcdsaSha256),
        });
    }
}
