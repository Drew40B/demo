using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication.Certificate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuizBuzzer.Certificates;

namespace QuizBuzzer.Hosting;

/// <summary>Encryption and caller checks, shared by the services that need them.</summary>
public static class ServiceSecurityExtensions
{
    /// <summary>Adds this service's certificates, from the folder in the setting "Certificates:Path".</summary>
    public static IServiceCollection AddCertificates(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            var folder = provider.GetRequiredService<IConfiguration>().GetRequired("Certificates:Path");

            return ServiceCertificates.Load(folder);
        });

        return services;
    }

    /// <summary>
    /// Encrypts this service's port with its own certificate. For services that browsers use. Needs
    /// <see cref="AddCertificates"/>.
    /// </summary>
    public static IServiceCollection AddEncryptedPort(this IServiceCollection services)
    {
        services.AddOptions<KestrelServerOptions>().Configure<ServiceCertificates>((kestrel, certificates) =>
            kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = certificates.Own));

        return services;
    }

    /// <summary>
    /// Encrypts this service's port and checks the certificate of each caller. For services that other services call.
    /// Use <see cref="RequireCaller"/> to say who may call what: anything without such a rule is closed to everyone.
    /// Needs <see cref="AddCertificates"/>.
    /// </summary>
    /// <remarks>Replaces <see cref="AddEncryptedPort"/>, because only the last HTTPS setup is used.</remarks>
    public static IServiceCollection AddCallerCertificates(this IServiceCollection services)
    {
        services.AddOptions<KestrelServerOptions>().Configure<ServiceCertificates>((kestrel, certificates) =>
            kestrel.ConfigureHttpsDefaults(https => AskForCertificate(https, certificates)));
        services.AddCallerAuthentication();
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAssertion(_ => false).Build());

        return services;
    }

    /// <summary>
    /// Opens one encrypted port for browsers and another for services. Only the second asks for the caller's certificate,
    /// because a browser would show its user a confusing question. Use <see cref="RequireCaller"/> on everything meant for
    /// services: it is what keeps browsers out. Needs <see cref="AddCertificates"/>.
    /// </summary>
    public static IServiceCollection AddBrowserAndCallerPorts(
        this IServiceCollection services, int browserPort, int callerPort)
    {
        services.AddOptions<KestrelServerOptions>().Configure<ServiceCertificates>((kestrel, certificates) =>
        {
            kestrel.ListenAnyIP(browserPort, port => port.UseHttps(certificates.Own));
            kestrel.ListenAnyIP(callerPort, port => port.UseHttps(https => AskForCertificate(https, certificates)));
        });
        services.AddCallerAuthentication();

        return services;
    }

    private static void AskForCertificate(HttpsConnectionAdapterOptions https, ServiceCertificates certificates)
    {
        https.ServerCertificate = certificates.Own;
        // Not required while connecting, because health checks have no certificate. An unknown certificate is let through
        // here and refused by the authentication.
        https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
        https.AllowAnyClientCertificate();
    }

    private static void AddCallerAuthentication(this IServiceCollection services)
    {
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
    }

    /// <summary>Allows only the services with these names in their certificates.</summary>
    /// <remarks>A certificate from our CA is not enough by itself, because buzzers have those too.</remarks>
    public static AuthorizationPolicyBuilder RequireCaller(this AuthorizationPolicyBuilder policy, params string[] names) =>
        policy.RequireClaim(ClaimTypes.Name, names);
}
