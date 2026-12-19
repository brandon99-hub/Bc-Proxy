using System.Net;
using System.Text;

namespace BcProxy.Tests;

/// <summary>A stand-in for the Business Central OData server: answers from a routing function and records every request URL.</summary>
public class FakeBusinessCentral : HttpMessageHandler
{
    private readonly Func<Uri, (HttpStatusCode, string)> _route;
    public List<Uri> Requests { get; } = new();
    public List<string> PreferHeaders { get; } = new();

    public FakeBusinessCentral(Func<Uri, (HttpStatusCode, string)> route) => _route = route;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request.RequestUri!);
        if (request.Headers.TryGetValues("Prefer", out var prefer)) PreferHeaders.AddRange(prefer);
        var (status, body) = _route(request.RequestUri!);
        return Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        });
    }

    public HttpClient Client() => new(this) { BaseAddress = new Uri("http://bc.test/odata/") };

    /// <summary>The decoded $filter of a request, or "" when there is none.</summary>
    public static string FilterOf(Uri uri)
    {
        var query = uri.Query.TrimStart('?');
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith("$filter=")) return Uri.UnescapeDataString(part["$filter=".Length..]);
        }
        return "";
    }
}
