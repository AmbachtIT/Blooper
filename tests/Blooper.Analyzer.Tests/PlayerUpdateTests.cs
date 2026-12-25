using System.Net;
using System.Security.Cryptography;
using Blooper.Tools;

namespace Blooper.Analyzer.Tests;

public class PlayerUpdateTests
{
    private static readonly byte[] Installer = RandomNumberGenerator.GetBytes(300_000);

    private static string Release(string tag, string asset = "BlooperSetup.exe", string? digest = null) => $$"""
        {"tag_name":"{{tag}}","assets":[{"name":"notes.txt"},{"name":"{{asset}}","size":{{Installer.Length}},
         "digest":{{(digest is null ? "null" : $"\"{digest}\"")}},"browser_download_url":"https://example.test/setup.exe"}]}
        """;

    private static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    [Theory]
    [InlineData("v1.0.10", true)]   // by number, not by text
    [InlineData("v1.1.0", true)]
    [InlineData("v1.0.9", false)]   // the assembly's 1.0.9.0 is the same version
    [InlineData("v1.0.8", false)]
    [InlineData("nightly", false)]
    public void OffersOnlyANewerVersion(string tag, bool offered)
        => Assert.Equal(offered, PlayerUpdate.Parse(Release(tag, digest: Digest(Installer)), new Version(1, 0, 9, 0)) is not null);

    [Fact]
    public void OffersNothingWithoutAnInstallerOrAChecksum()
    {
        Assert.Null(PlayerUpdate.Parse(Release("v2.0.0", "BlooperPlayer.exe", Digest(Installer)), new Version(1, 0, 9)));
        Assert.Null(PlayerUpdate.Parse(Release("v2.0.0"), new Version(1, 0, 9)));
    }

    [Fact]
    public async Task APrivateRepositoryHasNoUpdate()
        => Assert.Null(await PlayerUpdate.CheckAsync(Http(HttpStatusCode.NotFound, []), "https://example.test/latest", new Version(1, 0, 9)));

    [Fact]
    public async Task KeepsOnlyADownloadWithTheRightChecksum()
    {
        var folder = Directory.CreateTempSubdirectory("blooper-update-").FullName;
        try
        {
            var good = PlayerUpdate.Parse(Release("v2.0.0", digest: Digest(Installer)), new Version(1, 0, 9))!;
            var path = await good.DownloadAsync(Http(HttpStatusCode.OK, Installer), folder);
            Assert.Equal(Installer, await File.ReadAllBytesAsync(path));
            File.Delete(path);

            foreach (var bytes in new[] { Installer[..^1], [.. Installer, 0], [(byte)(Installer[0] ^ 1), .. Installer[1..]] })
                await Assert.ThrowsAsync<InvalidDataException>(() => good.DownloadAsync(Http(HttpStatusCode.OK, bytes), folder));
            Assert.Empty(Directory.GetFiles(folder));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static HttpClient Http(HttpStatusCode status, byte[] body) => new(new Answer(status, body));

    private sealed class Answer(HttpStatusCode status, byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(body) });
    }
}
