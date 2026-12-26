using AnimeTracker.Api.Services.Mal;

namespace AnimeTracker.Api.Tests.Services.Mal;

// compare-with-a-mal-user design.md D5: which names MyAnimeList is asked about. The name becomes
// part of a request's address, so what must stay out of it is listed as well as what must pass.
public class MalUserNameTests
{
    [Theory]
    [InlineData("Kaori")]
    [InlineData("a-b_9")]
    [InlineData("k")]
    [InlineData("007")]
    [InlineData("-")]
    [InlineData("_")]
    [InlineData("AZaz09")]
    public void LettersDigitsHyphensAndUnderscoresAreAName(string name) => Assert.True(MalUserName.IsValid(name));

    [Fact]
    public void ANameHoldsUpToSixtyFourCharacters()
    {
        Assert.True(MalUserName.IsValid(new string('a', 64)));
        Assert.False(MalUserName.IsValid(new string('a', 65)));
        Assert.False(MalUserName.IsValid(""));
    }

    [Theory]
    [InlineData("@me")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("a b")]
    [InlineData(" Kaori")]
    [InlineData("Kaori\n")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a?b")]
    [InlineData("a#b")]
    [InlineData("a%2Fb")]
    [InlineData("a&b")]
    [InlineData("ä")]
    [InlineData("Käori")]
    [InlineData("かおり")]
    [InlineData("\u0661\u0662")] // Arabic digits: digits to char.IsDigit, not to MyAnimeList
    [InlineData("\u212Aaori")] // the Kelvin sign, which lowercases to k
    [InlineData("https://myanimelist.net/profile/Kaori")]
    public void AnythingElseIsNot(string name) => Assert.False(MalUserName.IsValid(name));
}
