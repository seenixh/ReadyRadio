using InternetRadio.Services;
using Xunit;

namespace InternetRadio.Tests;

/// <summary>
/// The log must keep no personal details: what's masked, and what must stay as it is (times, versions, the stations
/// played, LibVLC's own text), so a report still says what happened. Addresses, names and places here are examples.
/// </summary>
public class LogPrivacyTests
{
    // ------------------------------------------------------------------ masked

    [Theory]
    [InlineData("Remote control: a phone connected from 192.168.0.25.", "192.168.0.25")]          // end of a sentence
    [InlineData("Remote control: ::ffff:10.0.0.42 asked for the station list", "10.0.0.42")]       // IPv4 over IPv6
    [InlineData("Speaker at 172.16.5.9 didn't answer", "172.16.5.9")]
    [InlineData("Connecting to [2001:db8::8a2e:370:7334]:8000", "2001:db8::8a2e")]                  // IPv6 in brackets
    [InlineData("Listening on fe80::1c2b:3a4d:5e6f:7a8b%12 now", "fe80::1c2b")]                    // IPv6, no brackets
    [InlineData("From 2001:db8:85a3:0:0:8a2e:370:7334, a phone", "2001:db8:85a3")]                 // all eight groups
    public void Masks_ip_addresses(string line, string secret)
    {
        var masked = LogPrivacy.Scrub(line);
        Assert.DoesNotContain(secret, masked);
        Assert.Contains(LogPrivacy.IpMark, masked);
    }

    [Fact]
    public void Masks_email_addresses() =>
        Assert.Equal("Sign-in for <email>.", LogPrivacy.Scrub("Sign-in for someone@example.com."));

    [Theory]
    [InlineData(@"Reading the cover of C:\Users\SomeoneElse\Music\song.mp3 failed",
                @"Reading the cover of C:\Users\<user>\Music\song.mp3 failed")]
    [InlineData("Playing file:///C:/Users/SomeoneElse/Music/song.mp3", "Playing file:///C:/Users/<user>/Music/song.mp3")]
    [InlineData(@"C:\Users\Public\Music stays", @"C:\Users\Public\Music stays")]
    public void Masks_other_home_folders(string line, string expected) =>
        Assert.Equal(expected, LogPrivacy.Scrub(line));

    [Fact]
    public void Masks_this_users_home_folder_and_name()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var masked = LogPrivacy.Scrub($@"Music folder: {home}\Music (user {Environment.UserName})");
        Assert.StartsWith(@"Music folder: %USERPROFILE%\Music", masked);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, masked, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Masks_this_pcs_name()
    {
        if (Environment.MachineName.Length < 3) return;
        var masked = LogPrivacy.Scrub($"Remote control page: http://{Environment.MachineName}:8080/");
        Assert.DoesNotContain(Environment.MachineName, masked, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Weather: https://api.weather.gov/points?lat=40.71&lon=-74.01")]
    [InlineData("Area found at 40.7128, -74.0060")]
    public void Masks_locations(string line)
    {
        var masked = LogPrivacy.Scrub(line);
        Assert.DoesNotContain("40.71", masked);
        Assert.DoesNotContain("74.01", masked);
    }

    [Fact]
    public void Masks_the_area_set_for_the_weather()
    {
        LogPrivacy.AreaWords = () => ["Exampleville", "54321", "EX", null];
        try
        {
            var masked = LogPrivacy.Scrub("Local stations for Exampleville, EX 54321");
            Assert.DoesNotContain("Exampleville", masked);
            Assert.DoesNotContain("54321", masked);
            Assert.Contains(LogPrivacy.AreaMark, masked);
        }
        finally
        {
            LogPrivacy.AreaWords = null;
        }
    }

    [Theory]
    [InlineData("Local stations: New Example has 112 of 116 placed stations within the distance (97 %)",
        "Local stations: <area> has 112 of 116 placed stations within the distance (97 %)")]
    [InlineData("Local station search found 1038 stations, with those listed in New Example and Otherstate",
        "Local station search found 1038 stations, with those listed in <area>")]
    [InlineData("Loudness of NOAA Weather Radio KXX00 - Exampleville / North EX: -23.1 dB (turned +10.0 dB)",
        "Loudness of NOAA Weather Radio <area>: -23.1 dB (turned +10.0 dB)")]
    [InlineData("Stream problem (attempt 1) (NOAA Weather Radio KXX00 - Exampleville: https://wxradio.org/EX-Exampleville-KXX00)",
        "Stream problem (attempt 1) (NOAA Weather Radio <area>: https://wxradio.org/<area>)")]
    [InlineData("Local stations: a neighbouring area has 112 of 116 placed stations within the distance (97 %)",
        "Local stations: a neighbouring area has 112 of 116 placed stations within the distance (97 %)")]
    public void Masks_the_places_around_the_area(string line, string expected)
    {
        var masked = LogPrivacy.Scrub(line);
        Assert.Equal(expected, masked);
        Assert.Equal(expected, LogPrivacy.Scrub(masked));   // the saved file masks what was masked already
    }

    // ------------------------------------------------------------------ kept as they are

    [Theory]
    [InlineData("Started: Ready Radio 1.8.0 on Windows 11 Pro 10.0.26300")]
    [InlineData("Loaded System.Private.CoreLib, Version=10.0.0.0, Culture=neutral")]
    [InlineData("Playing since 10:51:34, the alarm at 4:30:00 AM.")]
    [InlineData("Stream problem (attempt 2): https://stream.example-radio.com:8000/live.mp3 timed out")]   // stations stay
    [InlineData("Remote control on http://127.0.0.1:8080/ and http://localhost:8080/")]
    [InlineData("Listening on [::1]:8080 and ::1")]
    [InlineData("Update: https://github.com/releases/latest")]
    [InlineData("[0000021c4d5e6f70] main input debug: Creating an input for 'live.mp3'")]
    [InlineData("std::chrono::steady_clock failed with 0x80004005")]
    [InlineData("128 kbit/s, 44100 Hz, stereo; buffer 1.5 s")]
    [InlineData("Now playing: Some Artist - Some Song (Live, 2024)")]
    public void Keeps_what_isnt_personal(string line) =>
        Assert.Equal(line, LogPrivacy.Scrub(line));

    [Fact]
    public void Never_throws_or_loses_an_empty_line()
    {
        Assert.Equal("", LogPrivacy.Scrub(""));
        Assert.Equal("   ", LogPrivacy.Scrub("   "));
    }
}
