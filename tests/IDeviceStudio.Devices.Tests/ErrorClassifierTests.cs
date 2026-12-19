using System.Security.Authentication;

namespace IDeviceStudio.Devices.Tests;

public sealed class ErrorClassifierTests
{
    [Fact]
    public void Rejected_certificate_beats_the_generic_network_error()
    {
        var error = new HttpRequestException("SSL failed", new AuthenticationException("NotTimeValid"));
        Assert.Equal(ErrorCause.Certificate, ErrorClassifier.Classify(error));
    }

    [Fact]
    public void Network_errors()
    {
        Assert.Equal(ErrorCause.Network, ErrorClassifier.Classify(new HttpRequestException("no route")));
        Assert.Equal(ErrorCause.Network, ErrorClassifier.Classify(new TaskCanceledException("timeout", new TimeoutException())));
    }

    [Fact]
    public void File_system_errors_by_hresult()
    {
        Assert.Equal(ErrorCause.DiskFull, ErrorClassifier.Classify(new IOException("full", unchecked((int)0x80070070))));
        Assert.Equal(ErrorCause.FileInUse, ErrorClassifier.Classify(new IOException("in use", unchecked((int)0x80070020))));
        Assert.Equal(ErrorCause.NoAccess, ErrorClassifier.Classify(new UnauthorizedAccessException("denied")));
        Assert.Equal(ErrorCause.Unknown, ErrorClassifier.Classify(new IOException("other")));
    }

    [Fact]
    public void Wrapped_causes_are_found()
    {
        var error = new InvalidOperationException("outer", new IOException("full", unchecked((int)0x80070070)));
        Assert.Equal(ErrorCause.DiskFull, ErrorClassifier.Classify(error));
    }

    [Fact]
    public void Description_lists_the_chain_without_stack()
    {
        var text = ErrorClassifier.Describe(new InvalidOperationException("outer", new IOException("inner", unchecked((int)0x80070020))));
        Assert.Equal($"InvalidOperationException: outer{Environment.NewLine}IOException: inner (0x80070020)", text);
    }
}
