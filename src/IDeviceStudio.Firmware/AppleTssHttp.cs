using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using IDeviceStudio.Core.Net;

namespace IDeviceStudio.Firmware;

/// <summary>
/// HTTP client for gs.apple.com. Its certificate chains up to "Apple Root CA", which Windows does not
/// trust, so the chain is validated against that root alone (pinned by SHA-256). libtatsu and
/// tsschecker switch verification off instead; plain HTTP would let anyone fake the signing status.
/// </summary>
internal static class AppleTssHttp
{
    private const string RootResource = "IDeviceStudio.Firmware.AppleIncRootCertificate.cer";

    /// <summary>SHA-256 of Apple Root CA (valid until 2035-02-09).</summary>
    internal const string RootSha256 = "B0B1730ECBC7FF4505142C49F1295E6EDA6BCAED7E2C68C5BE91B5A11001F024";

    private static readonly Lazy<X509Certificate2> s_root = new(LoadRoot);

    public static HttpClient Create(string userAgent)
    {
        var handler = HappyEyeballs.CreateHandler();
        handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = Validate };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        return http;
    }

    internal static bool Validate(object sender, X509Certificate? certificate, X509Chain? chain, SslPolicyErrors errors)
    {
        if (certificate is null || (errors & (SslPolicyErrors.RemoteCertificateNotAvailable | SslPolicyErrors.RemoteCertificateNameMismatch)) != 0)
        {
            return false;
        }

        using var custom = new X509Chain();
        custom.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        custom.ChainPolicy.CustomTrustStore.Add(s_root.Value);
        custom.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        if (chain is not null)
        {
            foreach (var element in chain.ChainElements)
            {
                custom.ChainPolicy.ExtraStore.Add(element.Certificate);
            }
        }

        using var leaf = new X509Certificate2(certificate);
        return custom.Build(leaf);
    }

    private static X509Certificate2 LoadRoot()
    {
        using var stream = typeof(AppleTssHttp).Assembly.GetManifestResourceStream(RootResource)
            ?? throw new InvalidOperationException($"Embedded resource {RootResource} is missing.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(RootSha256, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Embedded Apple Root CA does not match the pinned hash.");
        }

        return X509CertificateLoader.LoadCertificate(bytes);
    }
}
