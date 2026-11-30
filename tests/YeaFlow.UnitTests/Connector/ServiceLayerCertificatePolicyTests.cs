using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using YeaFlow.SapConnector.ServiceLayer;

namespace YeaFlow.UnitTests.Connector;

public sealed class ServiceLayerCertificatePolicyTests : IDisposable
{
    private readonly X509Certificate2 _selfSigned;

    public ServiceLayerCertificatePolicyTests()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=sapserver", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        _selfSigned = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    public void Dispose() => _selfSigned.Dispose();

    [Fact]
    public void ValidCertificate_IsTrusted_WithoutPins() =>
        Assert.True(ServiceLayerCertificatePolicy.IsTrusted(_selfSigned, SslPolicyErrors.None, []));

    [Fact]
    public void SelfSigned_IsRefused_WhenNotPinned()
    {
        Assert.False(ServiceLayerCertificatePolicy.IsTrusted(_selfSigned, SslPolicyErrors.RemoteCertificateChainErrors, []));
        Assert.False(ServiceLayerCertificatePolicy.IsTrusted(_selfSigned, SslPolicyErrors.RemoteCertificateChainErrors, [new string('A', 40)]));
    }

    [Fact]
    public void SelfSigned_IsTrusted_WhenSha1ThumbprintPinned_AsCopiedFromWindows()
    {
        // Windows certificate viewer shows lower-case pairs separated by spaces, sometimes with an invisible mark in front.
        var pin = "‎" + string.Join(' ', _selfSigned.Thumbprint.ToLowerInvariant().Chunk(2).Select(c => new string(c)));
        Assert.True(ServiceLayerCertificatePolicy.IsTrusted(_selfSigned, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, [pin]));
    }

    [Fact]
    public void SelfSigned_IsTrusted_WhenSha256FingerprintPinned_AsCopiedFromBrowser()
    {
        var pin = string.Join(':', _selfSigned.GetCertHashString(HashAlgorithmName.SHA256).Chunk(2).Select(c => new string(c)));
        Assert.True(ServiceLayerCertificatePolicy.IsTrusted(_selfSigned, SslPolicyErrors.RemoteCertificateChainErrors, [pin]));
    }

    [Fact]
    public void MissingCertificate_IsNeverTrusted() =>
        Assert.False(ServiceLayerCertificatePolicy.IsTrusted(null, SslPolicyErrors.RemoteCertificateNotAvailable, [_selfSigned.Thumbprint]));
}
