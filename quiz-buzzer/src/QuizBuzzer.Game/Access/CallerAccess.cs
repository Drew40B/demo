using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.Certificate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using QuizBuzzer.Certificates;

namespace QuizBuzzer.Game.Access;

/// <summary>Decides which service may call which part of the API, using the name in its certificate.</summary>
/// <remarks>
/// A certificate from our CA is not enough by itself, because buzzers have those too.
/// </remarks>
public static class CallerAccess
{
    public const string SubmitPresses = nameof(SubmitPresses);
    public const string ControlGames = nameof(ControlGames);
    public const string WatchGames = nameof(WatchGames);

    private const string DeviceGateway = "device-gateway";
    private const string WebApp = "web-app";

    /// <summary>Adds encryption, and a check of each caller's certificate. Needs ServiceCertificates.</summary>
    public static IServiceCollection AddCallerAccess(this IServiceCollection services)
    {
        services.AddOptions<KestrelServerOptions>().Configure<ServiceCertificates>((kestrel, certificates) =>
            kestrel.ConfigureHttpsDefaults(https =>
            {
                https.ServerCertificate = certificates.Own;
                // Not required while connecting, because health checks have no certificate. An unknown certificate is
                // let through here and refused by the authentication below.
                https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                https.AllowAnyClientCertificate();
            }));

        services.AddAuthentication(CertificateAuthenticationDefaults.AuthenticationScheme).AddCertificate();
        services.AddOptions<CertificateAuthenticationOptions>(CertificateAuthenticationDefaults.AuthenticationScheme)
            .Configure<ServiceCertificates>((options, certificates) =>
            {
                // Trust only our CA, not the public ones that the operating system trusts.
                options.ChainTrustValidationMode = X509ChainTrustMode.CustomRootTrust;
                options.CustomTrustStore = [certificates.Authority];
                // Our CA has no service for looking up withdrawn certificates.
                options.RevocationMode = X509RevocationMode.NoCheck;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(SubmitPresses, policy => policy.RequireClaim(ClaimTypes.Name, DeviceGateway))
            .AddPolicy(ControlGames, policy => policy.RequireClaim(ClaimTypes.Name, WebApp))
            .AddPolicy(WatchGames, policy => policy.RequireClaim(ClaimTypes.Name, DeviceGateway, WebApp))
            // Anything that does not say who may call it is closed to everyone.
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build());

        return services;
    }
}
