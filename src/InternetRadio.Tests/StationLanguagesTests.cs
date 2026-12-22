using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>The directory's languages are typed in by hand: the world map groups them under one name each.</summary>
public class StationLanguagesTests
{
    [Theory]
    [InlineData("english", "English")]
    [InlineData("American English", "English")]
    [InlineData("español mexico", "Spanish")]
    [InlineData("castellano. español", "Spanish")]
    [InlineData("#spanish", "Spanish")]
    [InlineData("espaňol", "Spanish")]
    [InlineData("português (brasil)", "Portuguese")]
    [InlineData("pt-br", "Portuguese")]
    [InlineData("românä", "Romanian")]
    [InlineData("turkçe", "Turkish")]
    [InlineData("türkış", "")]
    [InlineData("язык: русский", "Russian")]
    [InlineData("العربية", "Arabic")]
    [InlineData("ภาษาไทย", "Thai")]
    [InlineData("தமிழ்", "Tamil")]
    [InlineData("swiss german", "German")]
    [InlineData("low german", "Low German")]
    [InlineData("haitian creole", "Haitian Creole")]
    [InlineData("pidgin english", "Pidgin English")]
    [InlineData("gwich'in", "Gwich'in")]
    [InlineData("bahasa jawa", "Javanese")]
    public void One_language(string listed, string name) => Assert.Equal(name, string.Join(", ", StationLanguages.Of(listed)));

    [Theory]
    [InlineData("english,spanish", "English, Spanish")]
    [InlineData("inglés/portugués/español", "English, Portuguese, Spanish")]
    [InlineData("espanol e ingles", "Spanish, English")]
    [InlineData("english and portuguese", "English, Portuguese")]
    [InlineData("français - lëtzebuergesch", "French, Luxembourgish")]
    [InlineData("spanish,español,castilian", "Spanish")]
    public void Several_languages_each_once(string listed, string names) => Assert.Equal(names, string.Join(", ", StationLanguages.Of(listed)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" , ")]
    [InlineData("multiculti")]
    [InlineData("only music")]
    [InlineData("p")]
    [InlineData("http://stream.example.com:80/aac-32")]
    public void No_language(string? listed) => Assert.Empty(StationLanguages.Of(listed));
}
