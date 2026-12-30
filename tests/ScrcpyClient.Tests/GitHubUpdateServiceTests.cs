using ScrcpyClient.Updates;
using Xunit;

namespace ScrcpyClient.Tests;

public sealed class GitHubUpdateServiceTests
{
    [Theory]
    [InlineData("1.0.0", "v1.0.1", true)]
    [InlineData("1.0.0", "v1.1.0", true)]
    [InlineData("1.0.0", "v2.0.0", true)]
    [InlineData("1.0.0", "v1.0.0", false)]
    [InlineData("1.2.0", "v1.1.9", false)]
    [InlineData("1.0.0", "v1.0.1-beta.1", true)]
    public void IsNewerVersion_ComparesSemVerCorrectly(string current, string candidate, bool expected)
    {
        Assert.Equal(expected, GitHubUpdateService.IsNewerVersion(current, candidate));
    }

    [Fact]
    public void ParseReleaseJson_ExtractsTagNotesAndAssets()
    {
        const string json = """
            {
              "tag_name": "v1.2.3",
              "name": "Scrcpy Clone .NET 1.2.3",
              "body": "Melhorias no áudio Bluetooth e correções.",
              "html_url": "https://github.com/hamadakio/scrcpy-clone-net/releases/tag/v1.2.3",
              "assets": [
                {
                  "name": "ScrcpyCloneSetup.exe",
                  "size": 123456,
                  "browser_download_url": "https://example.com/ScrcpyCloneSetup.exe"
                },
                {
                  "name": "ScrcpyClient-win-x64.zip",
                  "size": 98765432,
                  "browser_download_url": "https://example.com/ScrcpyClient-win-x64.zip"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 256,
                  "browser_download_url": "https://example.com/SHA256SUMS.txt"
                }
              ]
            }
            """;

        var info = GitHubUpdateService.ParseReleaseJson(json);
        Assert.Equal("v1.2.3", info.TagName);
        Assert.Equal("1.2.3", info.Version);
        Assert.Equal("Scrcpy Clone .NET 1.2.3", info.Title);
        Assert.Contains("Bluetooth", info.Notes);
        Assert.Equal("https://example.com/ScrcpyClient-win-x64.zip", info.ZipDownloadUrl);
        Assert.Equal(98765432, info.ZipSizeBytes);
        Assert.Equal("https://example.com/SHA256SUMS.txt", info.ChecksumsUrl);
    }

    [Fact]
    public void ParseSha256Sum_FindsMatchingFileHash()
    {
        const string sums = """
            aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa  ScrcpyCloneSetup.exe
            bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb *ScrcpyClient-win-x64.zip
            """;

        Assert.Equal(
            "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            GitHubUpdateService.ParseSha256Sum(sums, "ScrcpyClient-win-x64.zip"));
        Assert.Null(GitHubUpdateService.ParseSha256Sum(sums, "missing.zip"));
    }
}
