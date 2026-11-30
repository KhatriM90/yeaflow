using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace YeaFlow.SapConnector.ServiceLayer;

/// <summary>
/// Decides whether to accept Service Layer's HTTPS certificate. A certificate that passes normal checks is always
/// accepted. One that fails only because it is self-signed (or names another host) is accepted when its exact
/// thumbprint is pinned in <see cref="ConnectorOptions.TrustedServiceLayerCertificates"/>. Checks are never switched off.
/// </summary>
public static class ServiceLayerCertificatePolicy
{
    public static bool IsTrusted(X509Certificate2? certificate, SslPolicyErrors errors, IReadOnlyCollection<string> pinnedThumbprints)
    {
        ArgumentNullException.ThrowIfNull(pinnedThumbprints);
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null || errors.HasFlag(SslPolicyErrors.RemoteCertificateNotAvailable) || pinnedThumbprints.Count == 0)
        {
            return false;
        }

        var sha1 = certificate.GetCertHashString(HashAlgorithmName.SHA1);
        var sha256 = certificate.GetCertHashString(HashAlgorithmName.SHA256);
        return pinnedThumbprints
            .Select(Normalize)
            .Any(pin => pin.Length > 0 && (string.Equals(pin, sha1, StringComparison.Ordinal) || string.Equals(pin, sha256, StringComparison.Ordinal)));
    }

    /// <summary>Upper-case hex with spaces, colons and dashes removed, as copied from Windows or a browser.</summary>
    public static string Normalize(string thumbprint) =>
        new((thumbprint ?? string.Empty).Where(char.IsAsciiHexDigit).Select(char.ToUpperInvariant).ToArray());
}
