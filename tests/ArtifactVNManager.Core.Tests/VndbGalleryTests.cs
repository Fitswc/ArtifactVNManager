using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class VndbGalleryTests
{
    [Fact]
    public async Task GalleryMergesScreenshotsAndReleaseArtwork()
    {
        using var http = new HttpClient(new GalleryHandler());
        var client = new VndbClient(http);
        var cover = new Uri("https://t.vndb.org/s1.jpg");

        var gallery = await client.GetGalleryAsync("v1", cover, TestContext.Current.CancellationToken);

        var artwork = Assert.Single(gallery.Images);
        Assert.Equal("https://t.vndb.org/i1.jpg", artwork.Thumbnail.ToString());
        Assert.Equal("pkgbox", artwork.ReleaseType);
        Assert.False(gallery.IsIncomplete);
    }

    [Fact]
    public async Task GalleryRejectsInvalidGameId()
    {
        using var http = new HttpClient(new GalleryHandler());
        var client = new VndbClient(http);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            client.GetGalleryAsync("bogus", null, TestContext.Current.CancellationToken));
    }

    private sealed class GalleryHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string json = request.RequestUri!.AbsolutePath switch
            {
                "/kana/vn" => """
                    {"results":[{"screenshots":[{"thumbnail":"https://t.vndb.org/s1.jpg",
                    "url":"https://t.vndb.org/s1.jpg"}]}],"more":false}
                    """,
                _ => """
                    {"results":[{"images":[{"thumbnail":"https://t.vndb.org/i1.jpg",
                    "url":"https://t.vndb.org/i1.jpg","type":"pkgbox","vn":"v1"}]}],"more":false}
                    """
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }
}
