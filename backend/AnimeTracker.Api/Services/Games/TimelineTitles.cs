using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace AnimeTracker.Api.Services.Games;

/// <summary>What a Timeline card may call its anime before the check
/// (add-timeline-game design.md D6). A remake is told from the original by a year
/// in brackets at the end of its title, as in "Shaman King (2021)", and that year
/// would place the card on the timeline, so it is left out until the check. Both
/// titles go through it, since which one the card shows is the client's choice.
/// A year anywhere else is part of the name and stays, as in "Pokémon: The Movie
/// 2000".</summary>
public static partial class TimelineTitles
{
    // A year from 1900 to 2099 in round brackets at the very end, with the white
    // space before it, and any more such years before that, so what's left never
    // ends in one. [0-9] rather than \d, which also matches other scripts' digits,
    // and \z rather than $, which also matches before a trailing newline.
    [GeneratedRegex(@"(?:\s*\((?:19|20)[0-9]{2}\))+\s*\z")]
    private static partial Regex TrailingYear();

    /// <summary>The title without a year in brackets at its end. Null stays null,
    /// and a title that is nothing but such a year is kept whole rather than
    /// emptied.</summary>
    [return: NotNullIfNotNull(nameof(title))]
    public static string? WithoutYear(string? title)
    {
        if (title is null)
            return null;

        var stripped = TrailingYear().Replace(title, "");
        return string.IsNullOrWhiteSpace(stripped) ? title : stripped;
    }
}
