using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ShinyCommander.Core.GitHub;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.GitLab;

/// <summary>A GitLab API call that came back with an error status; <see cref="Status"/> says which.</summary>
public sealed class GitLabException(HttpStatusCode status, string message) : IOException(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>
/// A thin REST (v4) client for one personal access token on gitlab.com or a self-managed server. Refused tokens come
/// back as <see cref="RemoteAuthenticationException"/> so the connection code asks for a new one.
/// </summary>
public sealed class GitLabClient : IDisposable
{
    readonly HttpClient http;

    public GitLabClient(string token, string? host = null, HttpMessageHandler? handler = null)
    {
        this.Host = ForgeHosts.Normalize(ForgeKind.GitLab, host);
        this.WebBase = ForgeHosts.WebBase(ForgeKind.GitLab, host);
        this.http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        this.http.BaseAddress = new Uri(this.WebBase, "api/v4/");
        this.http.Timeout = TimeSpan.FromMinutes(10);
        this.http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(GitHubClient.UserAgent, "1.0"));
        this.http.DefaultRequestHeaders.Add("PRIVATE-TOKEN", token);
    }

    /// <summary>"gitlab.com", or the self-managed server as <see cref="ForgeHosts.Normalize"/> spells it.</summary>
    public string Host { get; }

    /// <summary>The server's web address ("https://gitlab.com/").</summary>
    public Uri WebBase { get; }

    /// <summary>A project (or group, namespace...) as the API takes it in a URL: its full path, "/" escaped.</summary>
    public static string Id(string fullPath) => Uri.EscapeDataString(fullPath);

    public Task<GitLabUser> GetUserAsync(CancellationToken ct = default)
        => this.GetRequiredAsync("user", GitLabJsonContext.Default.GitLabUser, ct);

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
        => await this.GetAsync(path, type, ct).ConfigureAwait(false) ?? throw new GitLabException(HttpStatusCode.NotFound, $"{path} not found");

    /// <summary>
    /// Every page of a list (100 at a time), or null when the first answers 404. Follows the Link header (offset and
    /// keyset pagination both send one), else X-Next-Page.
    /// </summary>
    public async Task<List<T>?> GetAllAsync<T>(string path, JsonTypeInfo<List<T>> type, CancellationToken ct = default)
    {
        var all = new List<T>();
        var first = path + (path.Contains('?') ? "&" : "?") + "per_page=100";
        string? next = first;
        while (next != null)
        {
            using var response = await this.http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound && all.Count == 0)
                return null;

            await EnsureSuccess(response, ct).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var page = await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false) ?? [];
            all.AddRange(page);
            next = page.Count == 0 ? null : GitHubClient.NextLink(response) ?? NextPage(response, first);
        }
        return all;
    }

    /// <summary>The URL of the page X-Next-Page names, if there's another.</summary>
    internal static string? NextPage(HttpResponseMessage response, string first)
    {
        if (!response.Headers.TryGetValues("X-Next-Page", out var values))
            return null;

        var page = values.FirstOrDefault()?.Trim();
        return String.IsNullOrEmpty(page) ? null : first + "&page=" + page;
    }

    /// <summary>A request with no body to send; whatever comes back is dropped.</summary>
    public async Task SendAsync(HttpMethod method, string path, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path);
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }

    /// <summary>A JSON body; whatever comes back is dropped.</summary>
    public async Task SendAsync<TRequest>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(method, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, requestType), Encoding.UTF8, "application/json")
        };
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
    }

    /// <summary>A response header from a HEAD request: null when the server answers 404, empty when it isn't sent.</summary>
    public async Task<string?> HeadAsync(string path, string header, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, path);
        using var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        await EnsureSuccess(response, ct).ConfigureAwait(false);
        return response.Headers.TryGetValues(header, out var values) ? values.FirstOrDefault() ?? String.Empty : String.Empty;
    }

    /// <summary>A response body streamed as it arrives; 404 is <see cref="FileNotFoundException"/>.</summary>
    public async Task<Stream> OpenStreamAsync(string path, CancellationToken ct = default)
    {
        var response = await this.http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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

    static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;

        var message = await ReadMessage(response, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new RemoteAuthenticationException(message ?? "GitLab refused the access token");

        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            var reset = response.Headers.TryGetValues("RateLimit-Reset", out var r) && Int64.TryParse(r.FirstOrDefault(), out var epoch)
                ? DateTimeOffset.FromUnixTimeSeconds(epoch).ToLocalTime().ToString("t")
                : "later";
            throw new GitLabException(response.StatusCode, $"GitLab's rate limit is used up - try again at {reset}");
        }
        throw new GitLabException(response.StatusCode, message ?? $"GitLab answered {(int)response.StatusCode} {response.ReasonPhrase}");
    }

    /// <summary>
    /// The error's text: "message" is a string, or field -> errors ("name": ["has already been taken"]); OAuth-style
    /// errors (a token missing a scope) say "error" / "error_description".
    /// </summary>
    internal static async Task<string?> ReadMessage(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (text.Length == 0)
                return null;

            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (root.TryGetProperty("message", out var message))
                return Flatten(message);
            if (root.TryGetProperty("error_description", out var description) && description.ValueKind == JsonValueKind.String)
                return description.GetString();
            return root.TryGetProperty("error", out var error) ? Flatten(error) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static string? Flatten(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array => String.Join("; ", value.EnumerateArray().Select(Flatten).Where(x => !String.IsNullOrEmpty(x))),
        JsonValueKind.Object => String.Join("; ", value.EnumerateObject().Select(x => $"{x.Name} {Flatten(x.Value)}")),
        _ => null
    };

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
