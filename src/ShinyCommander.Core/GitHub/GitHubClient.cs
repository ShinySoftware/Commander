using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.GitHub;

/// <summary>A GitHub API call that came back with an error status; <see cref="Status"/> says which.</summary>
public sealed class GitHubException(HttpStatusCode status, string message) : IOException(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// A thin REST client for one signed-in account: github.com, or a GitHub Enterprise Server by its host name.
/// Refused tokens come back as <see cref="RemoteAuthenticationException"/> so the connection code signs in again.
/// </summary>
public sealed class GitHubClient : IDisposable
{
    public const string UserAgent = "ShinyCommander";
    const string ApiVersion = "2022-11-28";

    readonly HttpClient http;

    public GitHubClient(string token, string? host = null, HttpMessageHandler? handler = null)
    {
        this.Host = NormalizeHost(host);
        this.http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        this.http.BaseAddress = ApiBase(this.Host);
        this.http.Timeout = TimeSpan.FromMinutes(10);
        this.http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(UserAgent, "1.0"));
        this.http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        this.http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", ApiVersion);
    }

    /// <summary>"github.com", or the Enterprise server's host.</summary>
    public string Host { get; }

    public static string NormalizeHost(string? host)
    {
        var h = (host ?? String.Empty).Trim().TrimEnd('/');
        var scheme = h.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
            h = h[(scheme + 3)..];
        h = h.ToLowerInvariant();
        return h is "" or "api.github.com" or "www.github.com" ? "github.com" : h;
    }

    public static bool IsDotCom(string host) => host == "github.com";

    public static Uri ApiBase(string host) => IsDotCom(host) ? new Uri("https://api.github.com/") : new Uri($"https://{host}/api/v3/");

    /// <summary>The web page for a path on the server ("owner/repo/pull/3").</summary>
    public static Uri WebUrl(string host, string path) => new($"https://{host}/{path.TrimStart('/')}");

    public Task<GitHubUser> GetUserAsync(CancellationToken ct = default)
        => this.GetRequiredAsync("user", GitHubJsonContext.Default.GitHubUser, ct);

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
        => await this.GetAsync(path, type, ct).ConfigureAwait(false) ?? throw new GitHubException(HttpStatusCode.NotFound, $"{path} not found");

    /// <summary>Every page of a list (100 at a time, following the Link header), or null when the first answers 404.</summary>
    public async Task<List<T>?> GetAllAsync<T>(string path, JsonTypeInfo<List<T>> type, CancellationToken ct = default)
    {
        var all = new List<T>();
        string? next = path + (path.Contains('?') ? "&" : "?") + "per_page=100";
        while (next != null)
        {
            using var response = await this.http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound && all.Count == 0)
                return null;

            await EnsureSuccess(response, ct).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var page = await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false);
            all.AddRange(page ?? []);
            next = NextLink(response);
        }
        return all;
    }

    /// <summary>The rel="next" URL of a paged response, if there's another page.</summary>
    internal static string? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values))
            return null;

        return String.Join(',', values)
            .Split(',')
            .Select(x => x.Trim())
            .Where(x => x.EndsWith("rel=\"next\"", StringComparison.Ordinal))
            .Select(x => x[(x.IndexOf('<') + 1)..x.IndexOf('>')])
            .FirstOrDefault();
    }

    public async Task<TResponse> SendAsync<TRequest, TResponse>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TResponse> responseType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, requestType), Encoding.UTF8, "application/json")
        };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, responseType, ct).ConfigureAwait(false)
            ?? throw new GitHubException(response.StatusCode, $"{path}: empty response");
    }

    public async Task SendAsync(HttpMethod method, string path, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }

    /// <summary>A blob's bytes, streamed (the raw media type skips the base64 JSON wrapper).</summary>
    public Task<Stream> OpenBlobAsync(string owner, string repo, string sha, CancellationToken ct = default)
        => this.OpenStreamAsync($"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/git/blobs/{sha}", new MediaTypeWithQualityHeaderValue("application/vnd.github.raw+json"), ct);

    /// <summary>A release asset's bytes: the API redirects to storage (and the auth header isn't sent there).</summary>
    public Task<Stream> OpenAssetAsync(string repoPath, long id, CancellationToken ct = default)
        => this.OpenStreamAsync($"repos/{repoPath}/releases/assets/{id}", new MediaTypeWithQualityHeaderValue("application/octet-stream"), ct);

    /// <summary>A response body streamed as it arrives; 404 is <see cref="FileNotFoundException"/>.</summary>
    public async Task<Stream> OpenStreamAsync(string path, MediaTypeWithQualityHeaderValue accept, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.Add(accept);
        var response = await this.http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        try
        {
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new FileNotFoundException($"{path} not found");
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

    /// <summary>
    /// Uploads a release asset to the release's upload URL (a template - "…/assets{?name,label}" - from the API).
    /// </summary>
    public async Task<GitHubAsset> UploadAssetAsync(string uploadUrlTemplate, string name, Stream content, long length, CancellationToken ct = default)
    {
        var brace = uploadUrlTemplate.IndexOf('{');
        var url = (brace < 0 ? uploadUrlTemplate : uploadUrlTemplate[..brace]) + "?name=" + Uri.EscapeDataString(name);
        using var body = new StreamContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        if (length >= 0)
            body.Headers.ContentLength = length;
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url)) { Content = body };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, GitHubJsonContext.Default.GitHubAsset, ct).ConfigureAwait(false)
            ?? throw new GitHubException(response.StatusCode, "empty upload response");
    }

    static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = await ReadMessage(response, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new RemoteAuthenticationException(message ?? "GitHub refused the sign-in");

        var limited = response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
            && response.Headers.TryGetValues("x-ratelimit-remaining", out var remaining)
            && remaining.FirstOrDefault() == "0";
        if (limited)
        {
            var reset = response.Headers.TryGetValues("x-ratelimit-reset", out var r) && Int64.TryParse(r.FirstOrDefault(), out var epoch)
                ? DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("t")
                : "later";
            throw new GitHubException(response.StatusCode, $"GitHub's rate limit is used up - it resets at {reset}");
        }
        throw new GitHubException(response.StatusCode, message ?? $"GitHub answered {(int)response.StatusCode} {response.ReasonPhrase}");
    }

    static async Task<string?> ReadMessage(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return text.Length == 0 ? null : JsonSerializer.Deserialize(text, GitHubJsonContext.Default.GitHubError)?.Message;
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
