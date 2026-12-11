using AnimeTracker.Api.Services.AppVersion;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "A newer version is a newer published release on GitHub" and
// "Newer is decided by number" (add-update-notice design D3): what reads as a version,
// and how two versions compare.
public class ReleaseVersionTests
{
    private static ReleaseVersion Read(string text)
    {
        Assert.True(ReleaseVersion.TryParse(text, out var version), $"{text} should read as a version.");
        return version;
    }

    // --- Reading ---

    [Theory]
    [InlineData("v1.3.0", 1, 3, 0)]
    [InlineData("1.3.0", 1, 3, 0)]
    [InlineData("V1.3.0", 1, 3, 0)]
    [InlineData("v2", 2, 0, 0)]   // a missing number counts as zero
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("v0.0.1", 0, 0, 1)]
    [InlineData("999999999.0.0", 999999999, 0, 0)] // nine digits, the most a number may have
    public void ATagReadsAsItsThreeNumbers(string text, int major, int minor, int patch)
    {
        Assert.Equal(new ReleaseVersion(major, minor, patch), Read(text));
    }

    [Theory]
    [InlineData("v1.4.0-beta")]     // a pre-release published without GitHub's pre-release box ticked
    [InlineData("1.2.3.4")]         // four numbers
    [InlineData("spring-update")]
    [InlineData("")]
    [InlineData("1234567890")]      // a number of ten digits
    [InlineData("1.2.1234567890")]
    [InlineData("v")]
    [InlineData("1..2")]
    [InlineData("1.2.")]
    [InlineData(".1.2")]
    [InlineData(" 1.2.3")]
    [InlineData("1.2.3 ")]
    [InlineData("vv1.2.3")]
    [InlineData("release-1.2.3")]
    [InlineData("1.2.3+build")]
    [InlineData("1.-2.3")]
    [InlineData("\u0661.\u0662.\u0663")] // Arabic-Indic digits: digits, but not ASCII ones
    public void AnythingElseIsNotAVersion(string text)
    {
        Assert.False(ReleaseVersion.TryParse(text, out _));
    }

    [Fact]
    public void NoTextIsNotAVersion()
    {
        Assert.False(ReleaseVersion.TryParse(null, out _));
    }

    [Theory]
    [InlineData("v2", "2.0.0")]
    [InlineData("V1.3", "1.3.0")]
    [InlineData("v1.3.0", "1.3.0")]
    [InlineData("01.02.03", "1.2.3")]
    public void AVersionIsStoredAndSentAsItsNormalisedText(string text, string normalised)
    {
        Assert.Equal(normalised, Read(text).ToString());
    }

    // --- Comparing ---

    [Fact]
    public void NumbersCompareAsNumbers_SoOneTenIsNewerThanOneNine()
    {
        Assert.True(Read("1.10.0").IsNewerThan(Read("1.9.0")));
        Assert.False(Read("1.9.0").IsNewerThan(Read("1.10.0")));
    }

    [Fact]
    public void TheSameVersionIsNotNewer()
    {
        Assert.False(Read("1.3.0").IsNewerThan(Read("1.3.0")));
        Assert.False(Read("v1.3.0").IsNewerThan(Read("1.3")));
    }

    [Fact]
    public void AnOlderVersionIsNotNewer()
    {
        Assert.False(Read("1.3.0").IsNewerThan(Read("1.4.0")));
    }

    [Theory]
    [InlineData("2.0.0", "1.99.99")]  // the major number comes first
    [InlineData("1.3.0", "1.2.99")]   // then the minor
    [InlineData("1.2.10", "1.2.9")]   // then the patch, also as a number
    [InlineData("1.0.1", "1.0.0")]
    public void MajorThenMinorThenPatch(string newer, string older)
    {
        Assert.True(Read(newer).IsNewerThan(Read(older)));
        Assert.False(Read(older).IsNewerThan(Read(newer)));
        Assert.True(Read(newer).CompareTo(Read(older)) > 0);
        Assert.True(Read(older).CompareTo(Read(newer)) < 0);
    }
}
