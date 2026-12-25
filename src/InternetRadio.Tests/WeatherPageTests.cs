using System.Globalization;
using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>A double-click on the forecast opens the weather service's page for the area.</summary>
public class WeatherPageTests
{
    [Theory]
    [InlineData(39.8, -89.6, "https://forecast.weather.gov/MapClick.php?lat=39.8&lon=-89.6")]
    [InlineData(45.0, -100.0, "https://forecast.weather.gov/MapClick.php?lat=45.0&lon=-100.0")]
    [InlineData(13.5, 144.8, "https://forecast.weather.gov/MapClick.php?lat=13.5&lon=144.8")]
    public void The_page_is_the_areas(double latitude, double longitude, string page) =>
        Assert.Equal(page, WebAddress.Weather(latitude, longitude));

    [Fact]
    public void Decimals_have_a_point_whatever_the_pc_uses()
    {
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try { Assert.Equal("https://forecast.weather.gov/MapClick.php?lat=39.8&lon=-89.6", WebAddress.Weather(39.8, -89.6)); }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(39.8, null)]
    [InlineData(null, -89.6)]
    public void Without_coordinates_its_the_front_page(double? latitude, double? longitude) =>
        Assert.Equal("https://www.weather.gov/", WebAddress.Weather(latitude, longitude));
}
