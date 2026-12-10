using System.Net;
using System.Text;

namespace NasCertificate.Core.Tests.Fakes;

/// <param name="Method">HTTP method.</param>
/// <param name="Uri">The full address that was requested.</param>
/// <param name="Headers">Request and content headers exactly as they were set.</param>
/// <param name="Body">The request body as text, or null when there was none.</param>
public sealed record SentRequest(HttpMethod Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, string? Body)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    /// <summary>The body read as a form post.</summary>
    public IReadOnlyDictionary<string, string> Form =>
        (Body ?? string.Empty)
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(pair => pair.Split('=', 2))
        .ToDictionary(
            parts => WebUtility.UrlDecode(parts[0]),
            parts => parts.Length > 1 ? WebUtility.UrlDecode(parts[1]) : string.Empty);
}

/// <summary>
/// Stands in for the network. Responses come from a queue first and from
/// <see cref="Responder"/> once the queue is empty; every request is recorded with its
/// headers and body.
/// </summary>
public sealed class StubHttpHandler : HttpMessageHandler
{
    private readonly Lock _gate = new();
    private readonly Queue<Func<SentRequest, Task<HttpResponseMessage>>> _queue = new();
    private readonly List<SentRequest> _requests = [];

    public Func<SentRequest, HttpResponseMessage>? Responder { get; set; }

    public IReadOnlyList<SentRequest> Requests
    {
        get
        {
            lock (_gate)
            {
                return [.. _requests];
            }
        }
    }

    public static HttpResponseMessage Response(HttpStatusCode status, string body = "", string mediaType = "application/json") =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, mediaType) };

    public static HttpResponseMessage Json(string body) => Response(HttpStatusCode.OK, body);

    public StubHttpHandler Enqueue(HttpStatusCode status, string body = "", string mediaType = "application/json") =>
        Enqueue(_ => Response(status, body, mediaType));

    public StubHttpHandler Enqueue(Func<SentRequest, HttpResponseMessage> respond) =>
        EnqueueAsync(request => Task.FromResult(respond(request)));

    public StubHttpHandler EnqueueFailure(Exception exception) =>
        EnqueueAsync(_ => Task.FromException<HttpResponseMessage>(exception));

    public StubHttpHandler EnqueueAsync(Func<SentRequest, Task<HttpResponseMessage>> respond)
    {
        lock (_gate)
        {
            _queue.Enqueue(respond);
        }

        return this;
    }

    public HttpClient CreateClient() => new(this, disposeHandler: false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var header in request.Headers.NonValidated)
        {
            headers[header.Key] = header.Value.ToString();
        }

        string? body = null;

        if (request.Content is not null)
        {
            body = await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            foreach (var header in request.Content.Headers.NonValidated)
            {
                headers[header.Key] = header.Value.ToString();
            }
        }

        var sent = new SentRequest(request.Method, request.RequestUri!, headers, body);
        Func<SentRequest, Task<HttpResponseMessage>>? next;

        lock (_gate)
        {
            _requests.Add(sent);
            _queue.TryDequeue(out next);
        }

        if (next is not null)
        {
            return await next(sent).ConfigureAwait(false);
        }

        if (Responder is null)
        {
            throw new InvalidOperationException("The test did not prepare a response for " + sent.Method + " " + sent.Uri);
        }

        return Responder(sent);
    }
}
