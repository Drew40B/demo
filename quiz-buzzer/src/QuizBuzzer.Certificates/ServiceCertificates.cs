using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace QuizBuzzer.Certificates;

/// <summary>A service's own certificate, and the certificate authority (CA) that issued everyone's.</summary>
/// <remarks>
/// Read from a folder that holds the files cert-manager creates in Kubernetes. In Docker Compose,
/// deploy/certificates/issue.sh creates the same ones.
/// </remarks>
public sealed record ServiceCertificates(X509Certificate2 Own, X509Certificate2 Authority)
{
    /// <summary>Reads ca.crt, tls.crt and tls.key. They are read once, so a new certificate needs a restart.</summary>
    public static ServiceCertificates Load(string folder) => new(
        X509Certificate2.CreateFromPemFile(Path.Combine(folder, "tls.crt"), Path.Combine(folder, "tls.key")),
        X509CertificateLoader.LoadCertificateFromFile(Path.Combine(folder, "ca.crt")));

    /// <summary>Settings for connecting to another service, with both sides checking each other.</summary>
    /// <param name="host">
    /// The name that the other side's certificate must have. Leave it out for an HTTP client, which uses the
    /// name in the address.
    /// </param>
    public SslClientAuthenticationOptions CreateClientOptions(string? host = null) => new()
    {
        TargetHost = host,
        ClientCertificateContext = SslStreamCertificateContext.Create(Own, additionalCertificates: null, offline: true),
        CertificateChainPolicy = new X509ChainPolicy
        {
            // Trust only our CA, not the public ones that the operating system trusts.
            TrustMode = X509ChainTrustMode.CustomRootTrust,
            CustomTrustStore = { Authority },
            // Our CA has no service for looking up withdrawn certificates.
            RevocationMode = X509RevocationMode.NoCheck,
        },
    };
}
