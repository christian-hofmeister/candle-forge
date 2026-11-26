using System.Net.Sockets;
using Xunit;

namespace CandleForge.Tests;

public sealed class FailureDiagnosticsTests
{
    [Fact]
    public void IncludesSocketCodeWithoutExposingExceptionMessages()
    {
        var exception = new IOException("Password=secret", new SocketException((int)SocketError.ConnectionRefused));
        var result = FailureDiagnostics.Describe(exception);
        Assert.Contains("IOException -> SocketException (ConnectionRefused)", result);
        Assert.DoesNotContain("secret", result);
    }
}
