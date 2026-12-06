using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.Gitea;

/// <summary>A Gitea API call that came back with an error status; <see cref="Status"/> says which.</summary>
public sealed class GiteaException(HttpStatusCode status, string message) : IOException(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// A thin client for Gitea's (and Forgejo's) API v1 at <c>{server}/api/v1/</c>, signed in with a personal access token.
/// Refused tokens come back as <see cref="RemoteAuthenticationException"/> so the connection code asks again.
/// </summary>
public sealed class GiteaClient : IDisposable
{
    /// <summary>Items per page of a list - the server may cap it lower (MAX_RESPONSE_ITEMS), paging copes either way.</summary>
    const int PageSize = 50;

    /// <summary>A guard against a server that keeps saying there's more.</summary>
    const int MaxPages = 200;

    readonly HttpClient http;

    public GiteaClient(string token, string? host, HttpMessageHandler? handler = null)
    {
        this.Host = ForgeHosts.Normalize(ForgeKind.Gitea, host);
        if (this.Host.Length == 0)
            throw new ArgumentException("Gitea needs the server's address", nameof(host));

        this.WebBase = ForgeHosts.WebBase(ForgeKind.Gitea, host);
        this.http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        this.http.BaseAddress = new Uri(this.WebBase, "api/v1/");
        this.http.Timeout = TimeSpan.FromMinutes(10);
        this.http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(GitHubClient.UserAgent, "1.0"));
        this.http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("token", token);
    }

    /// <summary>The server as <see cref="ForgeHosts.Normalize"/> spells it ("git.example.com", "http://nas:3000").</summary>
    public string Host { get; }

    /// <summary>The server's web address, ending in "/".</summary>
    public Uri WebBase { get; }

    /// <summary>"owner/repo" (or any slash-separated path), escaped segment by segment.</summary>
    public static string RepoPath(string repo) => GitHubPath.EscapePath(repo);

    public Task<GiteaUser> GetUserAsync(CancellationToken ct = default)
        => this.GetRequiredAsync("user", GiteaJsonContext.Default.GiteaUser, ct);

    /// <summary>The resource, or null when the server answers 404.</summary>
    public async Task<T?> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
    {
        using var response = await this.http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false);
    }

    public async Task<T> GetRequiredAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
        => await this.GetAsync(path, type, ct).ConfigureAwait(false) ?? throw new GiteaException(HttpStatusCode.NotFound, $"{path} not found");

    /// <summary>A response body as text (a diff, a listing of unknown shape), or null on 404.</summary>
    public async Task<string?> GetStringAsync(string path, CancellationToken ct = default)
    {
        using var response = await this.http.GetAsync(path, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        await EnsureSuccess(response, ct).ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Every page of a list, or null when the first answers 404. The next page is asked for by number rather than by
    /// following the Link header: that's built from the server's ROOT_URL, often wrong on a LAN install.
    /// </summary>
    public async Task<List<T>?> GetAllAsync<T>(string path, JsonTypeInfo<List<T>> type, CancellationToken ct = default)
    {
        var all = new List<T>();
        var page = 1;
        var more = true;
        while (more)
        {
            var url = $"{path}{(path.Contains('?') ? '&' : '?')}limit={PageSize}&page={page}";
            using var response = await this.http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound && page == 1)
                return null;

            await EnsureSuccess(response, ct).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var items = await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false) ?? [];
            all.AddRange(items);
            more = items.Count > 0 && page < MaxPages && HasMore(response, all.Count);
            page++;
        }
        return all;
    }

    /// <summary>Whether a list goes on past this page: a rel="next" link, or a total count still ahead of us.</summary>
    internal static bool HasMore(HttpResponseMessage response, int seen)
    {
        if (response.Headers.TryGetValues("Link", out var links) && links.Any(x => x.Contains("rel=\"next\"", StringComparison.Ordinal)))
            return true;

        return response.Headers.TryGetValues("X-Total-Count", out var totals)
            && Int64.TryParse(totals.FirstOrDefault(), out var total)
            && total > seen;
    }

    public async Task<TResponse> SendAsync<TRequest, TResponse>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TResponse> responseType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonBody(body, requestType) };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, responseType, ct).ConfigureAwait(false)
            ?? throw new GiteaException(response.StatusCode, $"{path}: empty response");
    }

    /// <summary>A call with a JSON body whose answer isn't needed (merging answers with an empty body).</summary>
    public async Task SendAsync<TRequest>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonBody(body, requestType) };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }

    public async Task SendAsync(HttpMethod method, string path, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }

    static StringContent JsonBody<T>(T body, JsonTypeInfo<T> type)
        => new(JsonSerializer.Serialize(body, type), Encoding.UTF8, "application/json");

    /// <summary>A response body streamed as it arrives (relative to the API, or absolute); 404 is <see cref="FileNotFoundException"/>.</summary>
    public async Task<Stream> OpenStreamAsync(Uri url, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        var response = await this.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new FileNotFoundException($"{url} not found");
            await EnsureSuccess(response, ct).ConfigureAwait(false);
            var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return new OwnedStream(stream, response);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public Task<Stream> OpenStreamAsync(string path, CancellationToken ct = default)
        => this.OpenStreamAsync(new Uri(path, UriKind.Relative), ct);

    /// <summary>Uploads a release attachment: a multipart form with the file in the "attachment" field.</summary>
    public async Task<GiteaAsset> UploadAttachmentAsync(string path, string name, Stream content, long length, CancellationToken ct = default)
    {
        using var file = new StreamContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (length >= 0)
            file.Headers.ContentLength = length;
        using var form = new MultipartFormDataContent();
        form.Add(file, "attachment", name);

        var url = $"{path}{(path.Contains('?') ? '&' : '?')}name={Uri.EscapeDataString(name)}";
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, GiteaJsonContext.Default.GiteaAsset, ct).ConfigureAwait(false)
            ?? throw new GiteaException(response.StatusCode, "empty upload response");
    }

    static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = await ReadMessage(response, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new RemoteAuthenticationException(message ?? "Gitea refused the sign-in");

        throw new GiteaException(response.StatusCode, message ?? $"Gitea answered {(int)response.StatusCode} {response.ReasonPhrase}");
    }

    static async Task<string?> ReadMessage(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return text.Length == 0 ? null : JsonSerializer.Deserialize(text, GiteaJsonContext.Default.GiteaError)?.Message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public void Dispose() => this.http.Dispose();

    /// <summary>A response body that disposes its response along with it.</summary>
    sealed class OwnedStream(Stream inner, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                owner.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
