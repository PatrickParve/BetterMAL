using AnimeTracker.Api.Services.Games;

namespace AnimeTracker.Api.Tests.Services.Games;

// add-timeline-game task 2.1 (design D6): a year in brackets at the end of a title
// would date a card before the check, so it is left out; any other year stays.
public class TimelineTitlesTests
{
    [Theory]
    [InlineData("Shaman King (2021)", "Shaman King")]
    [InlineData("Berserk (2016)", "Berserk")]
    [InlineData("Hunter x Hunter (2011)", "Hunter x Hunter")]
    [InlineData("JoJo's Bizarre Adventure (2012)", "JoJo's Bizarre Adventure")]
    public void ARemakesYearAtTheEndIsLeftOut(string title, string expected)
    {
        Assert.Equal(expected, TimelineTitles.WithoutYear(title));
    }

    [Theory]
    [InlineData("Mirai Nikki (TV)")]
    [InlineData("Pokémon: The Movie 2000")]
    [InlineData("Kino no Tabi (2017): The Beautiful World")]
    [InlineData("Fate/stay night (2006) Movie")]
    [InlineData("Old Show (1899)")]
    [InlineData("Far Future (2100)")]
    [InlineData("Remake (2021 TV)")]
    [InlineData("Short (202)")]
    [InlineData("Long (20211)")]
    [InlineData("Square [2021]")]
    [InlineData("Cowboy Bebop")]
    [InlineData("")]
    public void AnythingElseStaysWhole(string title)
    {
        Assert.Equal(title, TimelineTitles.WithoutYear(title));
    }

    [Theory]
    [InlineData("Shaman King (2021)")]
    [InlineData("Shaman King  (2021)")]
    [InlineData("Shaman King(2021)")]
    [InlineData("Shaman King (2021) ")]
    public void TheSpaceBeforeTheBracketsGoesToo(string title)
    {
        Assert.Equal("Shaman King", TimelineTitles.WithoutYear(title));
    }

    [Theory]
    [InlineData("First (1900)", "First")]
    [InlineData("Last (2099)", "Last")]
    public void TheYearsAtEitherEndOfTheRangeAreLeftOut(string title, string expected)
    {
        Assert.Equal(expected, TimelineTitles.WithoutYear(title));
    }

    [Fact]
    public void OnlyTheYearsAtTheEndGo()
    {
        Assert.Equal("Title (TV)", TimelineTitles.WithoutYear("Title (TV) (2021)"));
        Assert.Equal("Tokyo 2020", TimelineTitles.WithoutYear("Tokyo 2020 (2020)"));
        Assert.Equal("Title (2004) Movie", TimelineTitles.WithoutYear("Title (2004) Movie (2021)"));
    }

    [Fact]
    public void WhatIsLeftNeverEndsInAYear()
    {
        Assert.Equal("Both", TimelineTitles.WithoutYear("Both (2004) (2021)"));
        Assert.Equal("Both", TimelineTitles.WithoutYear("Both (2004)(2021)"));
    }

    [Fact]
    public void ATitleThatIsNothingButAYearIsKeptWhole()
    {
        Assert.Equal("(2021)", TimelineTitles.WithoutYear("(2021)"));
        Assert.Equal(" (2021)", TimelineTitles.WithoutYear(" (2021)"));
    }

    [Fact]
    public void NullStaysNull()
    {
        Assert.Null(TimelineTitles.WithoutYear(null));
    }
}
