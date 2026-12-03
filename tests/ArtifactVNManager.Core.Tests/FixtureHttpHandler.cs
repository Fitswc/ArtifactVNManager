using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Core.Tests;

internal sealed class FixtureHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply)
    : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        reply(request, cancellationToken);
}
