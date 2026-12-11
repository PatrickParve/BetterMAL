namespace AnimeTracker.Api.Services.AppVersion;

/// <summary>A BetterMAL version: major, minor and patch, compared as numbers
/// (spec `app-version`, add-update-notice design D3). Read from a release's tag and
/// from the version this build carries, and stored and sent as its normalised text,
/// such as <c>1.3.0</c>.</summary>
public readonly record struct ReleaseVersion(int Major, int Minor, int Patch) : IComparable<ReleaseVersion>
{
    /// <summary>The most digits one number may have: nine always fits in an int.</summary>
    private const int MaxDigits = 9;

    /// <summary>Reads an optional <c>v</c> or <c>V</c>, then one to three whole numbers
    /// of at most nine digits each, separated by dots. A missing number is 0, so
    /// <c>v2</c> reads as 2.0.0. Anything else isn't a version: <c>v1.4.0-beta</c>,
    /// <c>1.2.3.4</c>, <c>spring-update</c>, an empty string. So a pre-release
    /// published without GitHub's pre-release box ticked is never read as the
    /// release it comes before.</summary>
    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = default;
        if (string.IsNullOrEmpty(text))
            return false;

        var numbers = (text[0] is 'v' or 'V' ? text[1..] : text).Split('.');
        if (numbers.Length > 3)
            return false;

        var values = new int[3];
        for (var i = 0; i < numbers.Length; i++)
        {
            var number = numbers[i];
            if (number.Length is 0 or > MaxDigits || !number.All(char.IsAsciiDigit))
                return false;

            foreach (var digit in number)
                values[i] = values[i] * 10 + (digit - '0');
        }

        version = new ReleaseVersion(values[0], values[1], values[2]);
        return true;
    }

    /// <summary>Major first, then minor, then patch, each as a number, so 1.10.0 comes
    /// after 1.9.0.</summary>
    public int CompareTo(ReleaseVersion other)
    {
        if (Major != other.Major)
            return Major.CompareTo(other.Major);
        if (Minor != other.Minor)
            return Minor.CompareTo(other.Minor);
        return Patch.CompareTo(other.Patch);
    }

    /// <summary>Whether this version is higher than <paramref name="other"/>: the one
    /// question the update check asks of two versions.</summary>
    public bool IsNewerThan(ReleaseVersion other) => CompareTo(other) > 0;

    /// <summary>The normalised text, <c>M.m.p</c>, as stored and sent.</summary>
    public override string ToString() => FormattableString.Invariant($"{Major}.{Minor}.{Patch}");
}
