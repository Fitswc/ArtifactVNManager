using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ArtifactVNManager.Infrastructure.Metadata;
using Xunit;

namespace ArtifactVNManager.Core.Tests;

public sealed class TranslationServiceTests
{
    [Fact]
    public async Task LlmTranslationSendsTitleAndReturnsText()
    {
        string? body = null;
        using var http = new HttpClient(new JsonHandler(request =>
        {
            body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return """{"choices":[{"message":{"content":"译文内容"}}]}""";
        }));

        var config = new TranslationConfig("https://api.test/v1", "model-x", "key");
        string? result = await DescriptionTranslator.TranslateAsync(config, "9-nine", "原文", 
            TestContext.Current.CancellationToken, http);

        Assert.Equal("译文内容", result);
        using var document = System.Text.Json.JsonDocument.Parse(body!);
        var messages = document.RootElement.GetProperty("messages");
        string user = messages[1].GetProperty("content").GetString()!;
        string system = messages[0].GetProperty("content").GetString()!;
        Assert.Contains("作品名：9-nine", user);
        Assert.Contains("原文", user);
        Assert.Contains("视觉小说", system);
    }

    [Fact]
    public async Task MissingApiUrlSkipsRequest()
    {
        using var http = new HttpClient(new JsonHandler(_ => throw new InvalidOperationException("不应发起请求")));
        var config = new TranslationConfig("", "model-x", null);

        string? result = await DescriptionTranslator.TranslateAsync(config, null, "text",
            TestContext.Current.CancellationToken, http);

        Assert.Null(result);
    }

    [Fact]
    public async Task FetchModelsReturnsIds()
    {
        using var http = new HttpClient(new JsonHandler(_ => """{"data":[{"id":"m1"},{"id":"m2"}]}"""));

        string[] models = await DescriptionTranslator.FetchModelsAsync("https://api.test/v1", "key",
            TestContext.Current.CancellationToken, http);

        Assert.Equal(["m1", "m2"], models);
    }

    private sealed class JsonHandler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            });
    }
}
