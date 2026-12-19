using System.Security.Cryptography.X509Certificates;

namespace IDeviceStudio.Devices.Drivers;

/// <param name="IsTrusted">WinVerifyTrust accepted the signature (chain + revocation).</param>
/// <param name="Result">WinVerifyTrust HRESULT (0 = trusted).</param>
/// <param name="Signer">Subject of the signing certificate, if any.</param>
/// <param name="Organization">O= of the signer.</param>
/// <param name="CommonName">CN= of the signer.</param>
/// <param name="Country">C= of the signer.</param>
public sealed record SignatureCheck(bool IsTrusted, int Result, string? Signer, string? Organization, string? CommonName, string? Country)
{
    /// <summary>Trusted and signed by Apple Inc. (US).</summary>
    public bool IsSignedByApple => IsTrusted
        && Organization == "Apple Inc."
        && CommonName == "Apple Inc."
        && Country == "US";
}

/// <summary>Authenticode check for downloaded installers (WinVerifyTrust + signer identity).</summary>
public static class AuthenticodeVerifier
{
    private const string OidCommonName = "2.5.4.3";
    private const string OidOrganization = "2.5.4.10";
    private const string OidCountry = "2.5.4.6";

    public static unsafe SignatureCheck Verify(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fullPath = Path.GetFullPath(path);

        int result;
        fixed (char* filePath = fullPath)
        {
            var file = new Win32.WintrustFileInfo
            {
                StructSize = (uint)sizeof(Win32.WintrustFileInfo),
                FilePath = filePath,
            };
            var data = new Win32.WintrustData
            {
                StructSize = (uint)sizeof(Win32.WintrustData),
                UiChoice = Win32.WtdUiNone,
                RevocationChecks = Win32.WtdRevokeWholeChain,
                UnionChoice = Win32.WtdChoiceFile,
                File = &file,
                StateAction = Win32.WtdStateActionVerify,
                ProvFlags = Win32.WtdRevocationCheckChainExcludeRoot,
            };
            var action = Win32.WintrustActionGenericVerifyV2;
            result = Win32.WinVerifyTrust(-1, &action, &data); // INVALID_HANDLE_VALUE = no UI

            data.StateAction = Win32.WtdStateActionClose;
            _ = Win32.WinVerifyTrust(-1, &action, &data);
        }

        string? subject = null, organization = null, commonName = null, country = null;
        try
        {
#pragma warning disable SYSLIB0057 // Only way to read the Authenticode signer; the file was verified above.
            using var signer = X509Certificate.CreateFromSignedFile(fullPath);
#pragma warning restore SYSLIB0057
            using var cert = new X509Certificate2(signer);
            subject = cert.Subject;
            foreach (var rdn in cert.SubjectName.EnumerateRelativeDistinguishedNames())
            {
                var value = rdn.GetSingleElementValue();
                switch (rdn.GetSingleElementType().Value)
                {
                    case OidCommonName: commonName = value; break;
                    case OidOrganization: organization = value; break;
                    case OidCountry: country = value; break;
                }
            }
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // Unsigned file: IsTrusted is already false.
        }

        return new SignatureCheck(result == 0, result, subject, organization, commonName, country);
    }
}
