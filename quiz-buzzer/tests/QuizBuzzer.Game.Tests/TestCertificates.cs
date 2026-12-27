using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using QuizBuzzer.Certificates;

namespace QuizBuzzer.Game.Tests;

/// <summary>A certificate authority for tests, which issues certificates like deploy/certificates/issue.sh does.</summary>
public sealed class TestCertificates : IDisposable
{
    /// <summary>The CA that the service under test trusts.</summary>
    public static readonly TestCertificates Trusted = new();

    private readonly X509Certificate2 _authority;

    public TestCertificates()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=Test CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        _authority = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
    }

    /// <summary>Issues a certificate with this name, also valid for connections to this computer.</summary>
    public ServiceCertificates Issue(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var hosts = new SubjectAlternativeNameBuilder();
        hosts.AddDnsName(name);
        hosts.AddIpAddress(System.Net.IPAddress.Loopback);
        request.CertificateExtensions.Add(hosts.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var certificate = request.Create(
            _authority, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), Guid.NewGuid().ToByteArray());

        return new(certificate.CopyWithPrivateKey(key), X509CertificateLoader.LoadCertificate(_authority.RawData));
    }

    /// <summary>Writes a certificate to a new temporary folder, with the file names that services expect.</summary>
    public string IssueToFolder(string name)
    {
        var folder = Directory.CreateTempSubdirectory("quiz-buzzer-").FullName;
        var certificates = Issue(name);
        using var key = certificates.Own.GetECDsaPrivateKey()!;
        File.WriteAllText(Path.Combine(folder, "ca.crt"), certificates.Authority.ExportCertificatePem());
        File.WriteAllText(Path.Combine(folder, "tls.crt"), certificates.Own.ExportCertificatePem());
        File.WriteAllText(Path.Combine(folder, "tls.key"), key.ExportPkcs8PrivateKeyPem());

        return folder;
    }

    public void Dispose() => _authority.Dispose();
}
