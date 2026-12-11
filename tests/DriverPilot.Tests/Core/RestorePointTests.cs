using System.Runtime.InteropServices;
using DriverPilot.Core.Install;

namespace DriverPilot.Tests.Core;

public sealed class RestorePointTests
{
    [Fact]
    public void ExplainsWhySystemRestoreIsOff()
    {
        Assert.Contains("grup ilkesiyle", RestorePoint.DisabledReason(1, 1));
        Assert.Contains("Sistem Koruması", RestorePoint.DisabledReason(null, 0));
        Assert.Null(RestorePoint.DisabledReason(null, 1));
        Assert.Null(RestorePoint.DisabledReason(0, null));
        Assert.Null(RestorePoint.DisabledReason(null, null));
    }

    [Fact]
    public void ExplainsCommonHResults()
    {
        Assert.Contains("hizmeti", RestorePoint.ExplainHResult(unchecked((int)0x80070422)));
        Assert.Contains("izni reddedildi", RestorePoint.ExplainHResult(unchecked((int)0x80070005)));
        Assert.Null(RestorePoint.ExplainHResult(unchecked((int)0x80004005)));
    }

    [Fact]
    public void DescribesComErrorsWithoutMessage()
    {
        var ex = new COMException(" ", unchecked((int)0x80070422));
        Assert.Equal("0x80070422", RestorePoint.Describe(ex));
        Assert.Equal("Erişim reddedildi (0x80070005)",
            RestorePoint.Describe(new COMException("Erişim reddedildi", unchecked((int)0x80070005))));
    }
}
