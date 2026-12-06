using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ShinyCommander.Core.Remote;

namespace ShinyCommander.Core.Forges.AzureDevOps;

/// <summary>An Azure DevOps API call that came back with an error status; <see cref="TypeKey"/> is the server's error type.</summary>
public sealed class AzureDevOpsException(HttpStatusCode status, string message, string? typeKey = null) : IOException(message)
{
    public HttpStatusCode Status { get; } = status;

    /// <summary>"GitReferenceStaleException" and the like - null when the body wasn't an Azure DevOps error.</summary>
    public string? TypeKey { get; } = typeKey;
}

/// <summary>
/// A thin REST client for one organisation (dev.azure.com/org) or Server collection, signed in with a personal access
/// token. Every call carries <c>api-version</c>. A refused token comes back as 401, or as 203 with the HTML sign-in
/// page - both are <see cref="RemoteAuthenticationException"/>.
/// </summary>
public sealed class AzureDevOpsClient : IDisposable
{
    /// <summary>Azure DevOps Services and Server 2022.1+; Server 2022 RTM (7.0) and older need a lower version.</summary>
    public const string ApiVersion = "7.1";

    /// <summary>connectionData is only offered as a preview.</summary>
    public const string ConnectionDataVersion = "7.1-preview.1";

    /// <summary>Work item comments are still a preview API.</summary>
    public const string CommentsVersion = "7.1-preview.4";

    const string ContinuationHeader = "x-ms-continuationtoken";

    readonly HttpClient http;

    public AzureDevOpsClient(string token, string? host, HttpMessageHandler? handler = null)
    {
        this.Host = ForgeHosts.Normalize(ForgeKind.AzureDevOps, host);
        if (this.Host.Length == 0)
            throw new ArgumentException("Azure DevOps needs an organisation, or a Server collection's address");

        this.WebBase = ForgeHosts.WebBase(ForgeKind.AzureDevOps, host);
        this.http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        this.http.BaseAddress = this.WebBase;
        this.http.Timeout = TimeSpan.FromMinutes(10);
        this.http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ShinyCommander", "1.0"));
        this.http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        this.http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + token)));
    }

    /// <summary>"dev.azure.com/org", or the Server's "host/collection".</summary>
    public string Host { get; }

    /// <summary>The organisation / collection URL every API path hangs off (ends with "/").</summary>
    public Uri WebBase { get; }

    /// <summary>A path segment (project or repository name) escaped for a URL - "My Project" is "My%20Project".</summary>
    public static string Segment(string name) => Uri.EscapeDataString(name);

    /// <summary>Adds <c>api-version</c> unless the path names one already.</summary>
    internal static string Versioned(string path)
        => path.Contains("api-version=", StringComparison.Ordinal) ? path : path + (path.Contains('?') ? "&" : "?") + "api-version=" + ApiVersion;

    public Task<AdoConnectionData> GetConnectionDataAsync(CancellationToken ct = default)
        => this.GetRequiredAsync("_apis/connectionData?api-version=" + ConnectionDataVersion, AzureDevOpsJsonContext.Default.AdoConnectionData, ct);

    /// <summary>The resource, or null when the server answers 404.</summary>
    public async Task<T?> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
    {
        using var response = await this.http.GetAsync(Versioned(path), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        await EnsureSuccess(response, ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false);
    }

    public async Task<T> GetRequiredAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken ct = default) where T : class
        => await this.GetAsync(path, type, ct).ConfigureAwait(false) ?? throw new AzureDevOpsException(HttpStatusCode.NotFound, $"{path} not found");

    /// <summary>Every page of a list (following the continuation token header), or null when the first answers 404.</summary>
    public async Task<List<T>?> GetAllAsync<T>(string path, JsonTypeInfo<AdoList<T>> type, CancellationToken ct = default)
    {
        var all = new List<T>();
        string? token = null;
        do
        {
            var url = token == null ? path : path + (path.Contains('?') ? "&" : "?") + "continuationToken=" + Uri.EscapeDataString(token);
            using var response = await this.http.GetAsync(Versioned(url), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound && all.Count == 0)
                return null;

            await EnsureSuccess(response, ct).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var page = await JsonSerializer.DeserializeAsync(stream, type, ct).ConfigureAwait(false);
            all.AddRange(page?.Value ?? []);
            token = response.Headers.TryGetValues(ContinuationHeader, out var values) ? values.FirstOrDefault() : null;
        }
        while (!String.IsNullOrEmpty(token));
        return all;
    }

    public async Task<TResponse> SendAsync<TRequest, TResponse>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TResponse> responseType, CancellationToken ct = default)
    {
        using var response = await this.SendRawAsync(method, path, body, requestType, "application/json", ct).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync(stream, responseType, ct).ConfigureAwait(false)
            ?? throw new AzureDevOpsException(response.StatusCode, $"{path}: empty response");
    }

    /// <summary>A call whose answer isn't needed. <paramref name="mediaType"/> is "application/json-patch+json" for work items.</summary>
    public async Task SendAsync<TRequest>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, CancellationToken ct = default, string mediaType = "application/json")
    {
        using var response = await this.SendRawAsync(method, path, body, requestType, mediaType, ct).ConfigureAwait(false);
    }

    async Task<HttpResponseMessage> SendRawAsync<TRequest>(HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, string mediaType, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Versioned(path))
        {
            Content = new StringContent(JsonSerializer.Serialize(body, requestType), Encoding.UTF8, mediaType)
        };
        var response = await this.http.SendAsync(request, ct).ConfigureAwait(false);
        try
        {
            await EnsureSuccess(response, ct).ConfigureAwait(false);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    /// <summary>A response body streamed as it arrives; 404 is <see cref="FileNotFoundException"/>.</summary>
    public async Task<Stream> OpenStreamAsync(string path, string accept, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Versioned(path));
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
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

    static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        // a bad or expired token often isn't a 401: the server answers 203 (or redirects) with its HTML sign-in page
        var signInPage = response.StatusCode == HttpStatusCode.NonAuthoritativeInformation
            || (response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "text/html");
        if (response.StatusCode == HttpStatusCode.Unauthorized || signInPage)
            throw new RemoteAuthenticationException("Azure DevOps refused the personal access token - it may have expired or lack a scope");

        if (response.IsSuccessStatusCode)
            return;

        var error = await ReadError(response, ct).ConfigureAwait(false);
        throw new AzureDevOpsException(response.StatusCode, error?.Message ?? $"Azure DevOps answered {(int)response.StatusCode} {response.ReasonPhrase}", error?.TypeKey);
    }

    static async Task<AdoError?> ReadError(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return text.Length == 0 ? null : JsonSerializer.Deserialize(text, AzureDevOpsJsonContext.Default.AdoError);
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
