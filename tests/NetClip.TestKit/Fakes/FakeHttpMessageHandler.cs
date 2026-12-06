using System.Net;
using System.Text;

namespace NetClip.TestKit.Fakes;

/// <summary>
/// Programmable HttpMessageHandler for offline deterministic testing of URL preview,
/// redirects, update checks, and error handling without network access.
/// </summary>
public sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;
    private readonly List<Uri> _requestedUris = [];

    public IReadOnlyList<Uri> RequestedUris => _requestedUris;
    public int RequestCount => _requestedUris.Count;

    public FakeHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
    {
        _responder = responder ?? throw new ArgumentNullException(nameof(responder));
    }

    public static FakeHttpMessageHandler FromHtml(string html, HttpStatusCode status = HttpStatusCode.OK)
        => new((_, _) =>
        {
            var resp = new HttpResponseMessage(status)
            {
                Content = new StringContent(html, Encoding.UTF8, "text/html")
            };
            return Task.FromResult(resp);
        });

    public static FakeHttpMessageHandler FromJson(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new((_, _) =>
        {
            var resp = new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(resp);
        });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null)
        {
            _requestedUris.Add(request.RequestUri);
        }

        return await _responder(request, cancellationToken).ConfigureAwait(false);
    }
}
