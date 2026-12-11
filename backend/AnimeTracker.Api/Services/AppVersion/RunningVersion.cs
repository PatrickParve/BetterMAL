using System.Reflection;

namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>The version this build carries (add-update-notice design D2): the
/// <c>&lt;Version&gt;</c> in AnimeTracker.Api.csproj, which the SDK stamps into the
/// assembly as its informational version. Read once as the app starts and held for
/// the life of the process, so an update takes effect as soon as the rebuilt app
/// runs. <see cref="Current"/> is null when the version can't be read; then there is
/// no update notice and no version line.</summary>
public sealed class RunningVersion(ReleaseVersion? current)
{
    public ReleaseVersion? Current { get; } = current;

    /// <summary>The version <paramref name="assembly"/> was built with. Program.cs
    /// passes the app's own assembly, rather than the entry assembly, which under
    /// test is the test host.</summary>
    public static RunningVersion Of(Assembly assembly) => new(Read(assembly));

    /// <summary>The assembly's informational version, read as a version, or null when
    /// it has none or it can't be read.</summary>
    public static ReleaseVersion? Read(Assembly assembly)
    {
        string? informationalVersion;
        try
        {
            informationalVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        }
        catch (Exception)
        {
            // A malformed attribute is an unreadable version, not a reason to stop
            // the app from starting.
            return null;
        }

        return FromInformationalVersion(informationalVersion);
    }

    /// <summary>A build made inside a git checkout, such as <c>dotnet run</c>, gets
    /// <c>+</c> and the commit appended by the SDK, while the Docker build, which sees
    /// no git, doesn't. The version is the part before the <c>+</c>.</summary>
    public static ReleaseVersion? FromInformationalVersion(string? informationalVersion)
    {
        if (informationalVersion is null)
            return null;

        var plus = informationalVersion.IndexOf('+');
        var version = plus < 0 ? informationalVersion : informationalVersion[..plus];
        return ReleaseVersion.TryParse(version, out var parsed) ? parsed : null;
    }
}
