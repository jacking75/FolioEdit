using FolioEdit.Core.Drive;

namespace FolioEdit.Core.Tests;

public class DriveClientSourceTests
{
    private const string Google = """{"installed":{"client_id":"g.apps.googleusercontent.com","project_id":"p","client_secret":"sec","redirect_uris":["http://localhost"]}}""";
    private const string Own = """{"clientId":"own.apps.googleusercontent.com","clientSecret":"s2"}""";

    [Fact]
    public void Parses_google_download_and_own_format()
    {
        var g = DriveClientSource.Parse(Google)!;
        Assert.Equal(("g.apps.googleusercontent.com", "sec"), (g.ClientId, g.ClientSecret));
        var o = DriveClientSource.Parse(Own)!;
        Assert.Equal(("own.apps.googleusercontent.com", "s2"), (o.ClientId, o.ClientSecret));
        Assert.Equal("w", DriveClientSource.Parse("""{"web":{"client_id":"w"}}""")!.ClientId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"installed":{}}""")]
    [InlineData("""{"clientId":""}""")]
    public void Rejects_unusable_json(string? json) => Assert.Null(DriveClientSource.Parse(json));

    [Fact]
    public void Data_folder_override_wins_and_embedded_is_not_read()
    {
        bool embeddedRead = false;
        var r = DriveClientSource.Resolve(() => Own, () => { embeddedRead = true; return Google; });
        Assert.Equal(DriveClientOrigin.DataFolder, r.Origin);
        Assert.Equal("own.apps.googleusercontent.com", r.Config!.ClientId);
        Assert.False(embeddedRead);
    }

    [Fact]
    public void Embedded_client_is_used_without_override()
    {
        var r = DriveClientSource.Resolve(() => null, () => Google);
        Assert.True(r.IsAvailable);
        Assert.Equal(DriveClientOrigin.Embedded, r.Origin);
        Assert.Null(r.Problem);
    }

    [Fact]
    public void Broken_override_falls_back_to_embedded()
    {
        var r = DriveClientSource.Resolve(() => "{broken", () => Google);
        Assert.Equal(DriveClientOrigin.Embedded, r.Origin);
        var none = DriveClientSource.Resolve(() => "{broken", () => null);
        Assert.False(none.IsAvailable);
        Assert.Contains("drive-client.json", none.Problem);
    }

    [Fact]
    public void Nothing_available_gives_the_short_message()
    {
        var r = DriveClientSource.Resolve(() => null, () => null);
        Assert.False(r.IsAvailable);
        Assert.Equal(DriveClientSource.NotIncludedMessage, r.Problem);
        Assert.DoesNotContain("Cloud", r.Problem);
    }
}
