using DriverPilot.Core.Install;

namespace DriverPilot.Tests.Core;

public sealed class DownloaderHashTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"dp-hash-{Guid.NewGuid():N}.bin");

    // SHA-256 and MD5 of the ASCII bytes "abc".
    private const string Sha256 = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
    private const string Md5 = "900150983CD24FB0D6963F7D28E17F72";

    public DownloaderHashTests() => File.WriteAllText(_file, "abc");

    public void Dispose()
    {
        if (File.Exists(_file)) File.Delete(_file);
    }

    [Fact]
    public async Task MatchingOrMissingHashIsNotAMismatch()
    {
        Assert.Null(await Downloader.HashMismatchAsync(_file, Sha256.ToLowerInvariant(), null, CancellationToken.None));
        Assert.Null(await Downloader.HashMismatchAsync(_file, null, $" {Md5} ", CancellationToken.None));
        Assert.Null(await Downloader.HashMismatchAsync(_file, null, null, CancellationToken.None));
    }

    [Fact]
    public async Task MismatchNamesTheHashAndBothValues()
    {
        var why = await Downloader.HashMismatchAsync(_file, new string('0', 64), Md5, CancellationToken.None);
        Assert.NotNull(why);
        Assert.StartsWith("SHA-256 uyuşmuyor", why);
        Assert.Contains("beklenen 0000000000000000…", why);
        Assert.Contains("indirilen BA7816BF8F01CFEA…", why);

        Assert.StartsWith("MD5 uyuşmuyor", await Downloader.HashMismatchAsync(_file, null, new string('F', 32), CancellationToken.None));
    }
}
