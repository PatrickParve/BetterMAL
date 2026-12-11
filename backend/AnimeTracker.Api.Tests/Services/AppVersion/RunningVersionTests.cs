using System.Reflection;
using System.Reflection.Emit;
using AnimeTracker.Api.Services.AppVersion;

namespace AnimeTracker.Api.Tests.Services.AppVersion;

// app-version spec, "The app carries its version number" (add-update-notice design
// D2): the version this build carries, read from its assembly's informational version.
public class RunningVersionTests
{
    [Fact]
    public void ABuildMadeInAGitCheckoutReadsAsTheVersionBeforeThePlus()
    {
        // The SDK appends "+" and the commit to a build made inside a git checkout.
        Assert.Equal(new ReleaseVersion(1, 0, 0), RunningVersion.FromInformationalVersion("1.0.0+3f2a9c1"));
    }

    [Fact]
    public void ABuildWithNoCommitReadsAsItsVersion()
    {
        // The Docker build sees no git, so its informational version is the bare number.
        Assert.Equal(new ReleaseVersion(1, 2, 0), RunningVersion.FromInformationalVersion("1.2.0"));
    }

    [Fact]
    public void AMissingAttributeReadsAsNoVersion()
    {
        Assert.Null(RunningVersion.FromInformationalVersion(null));

        // An assembly that carries no informational version at all.
        var bare = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("NoVersion"), AssemblyBuilderAccess.Run);
        Assert.Null(bare.GetCustomAttribute<AssemblyInformationalVersionAttribute>());
        Assert.Null(RunningVersion.Read(bare));
        Assert.Null(RunningVersion.Of(bare).Current);
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("")]
    [InlineData("+3f2a9c1")]
    [InlineData("1.0.0-beta+3f2a9c1")]
    public void AnUnreadableVersionReadsAsNoVersion(string informationalVersion)
    {
        Assert.Null(RunningVersion.FromInformationalVersion(informationalVersion));
    }

    [Fact]
    public void TheBuiltAppReadsAsAVersion()
    {
        // The number isn't pinned, so raising it never breaks a test.
        var version = RunningVersion.Read(typeof(Program).Assembly);

        Assert.NotNull(version);
        Assert.Equal(version, RunningVersion.Of(typeof(Program).Assembly).Current);
    }
}
