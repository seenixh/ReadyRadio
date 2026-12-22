using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>A station's website comes from a public directory: only a web address may be opened.</summary>
public class WebAddressTests
{
    [Theory]
    [InlineData("https://www.wfdu.fm", "https://www.wfdu.fm/")]
    [InlineData("  http://example.com/a?b=c ", "http://example.com/a?b=c")]
    public void Web_addresses_are_opened(string text, string address) => Assert.Equal(address, WebAddress.In(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("www.example.com")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData(@"\\server\share\run.exe")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://")]
    public void Anything_else_is_not(string? text) => Assert.Null(WebAddress.In(text));
}
