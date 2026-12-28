using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.Certificate;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using QuizBuzzer.Contracts;
using QuizBuzzer.Hosting;

namespace QuizBuzzer.Game.Access;

/// <summary>Decides who may call which part of the API.</summary>
public static class CallerAccess
{
    public const string SubmitPresses = nameof(SubmitPresses);
    public const string ReportBuzzers = nameof(ReportBuzzers);
    public const string ControlGames = nameof(ControlGames);
    public const string WatchGames = nameof(WatchGames);

    /// <summary>Adds the rules. Needs <see cref="ServiceSecurityExtensions.AddCallerCertificates"/>.</summary>
    public static IServiceCollection AddCallerAccess(this IServiceCollection services)
    {
        services.AddAuthentication().AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, configuration) =>
            {
                // The auth service's public key. It can check tokens but not create them.
                var certificate = X509CertificateLoader.LoadCertificateFromFile(
                    configuration.GetRequired("Tokens:CertificateFile"));
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new()
                {
                    ValidIssuer = HostTokens.Issuer,
                    ValidAudience = HostTokens.Audience,
                    IssuerSigningKey = new ECDsaSecurityKey(certificate.GetECDsaPublicKey()),
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
                    ClockSkew = TimeSpan.FromSeconds(30),
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(SubmitPresses, policy => policy.RequireCaller(ServiceNames.DeviceGateway))
            .AddPolicy(ReportBuzzers, policy => policy.RequireCaller(ServiceNames.DeviceGateway))
            .AddPolicy(WatchGames, policy => policy.RequireCaller(ServiceNames.DeviceGateway, ServiceNames.WebApp))
            // Needs both: the web app's certificate and a token from a host who logged in there.
            .AddPolicy(ControlGames, policy => policy
                .AddAuthenticationSchemes(
                    CertificateAuthenticationDefaults.AuthenticationScheme, JwtBearerDefaults.AuthenticationScheme)
                .RequireCaller(ServiceNames.WebApp)
                .RequireClaim(HostTokens.RoleClaim, HostTokens.HostRole));

        return services;
    }
}
