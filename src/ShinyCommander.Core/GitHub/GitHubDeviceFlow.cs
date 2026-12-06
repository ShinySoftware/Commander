using System.Net.Http.Headers;
using System.Text.Json;

namespace ShinyCommander.Core.GitHub;

/// <summary>The user turned the sign-in down on github.com, or let the code expire.</summary>
public sealed class GitHubSignInException(string message) : Exception(message);

/// <summary>
/// OAuth device flow: the app shows a short code, the user enters it at github.com/login/device, and the app polls
/// until GitHub hands over a token. No client secret is involved, so nothing sensitive ships in the app.
/// See https://docs.github.com/apps/oauth-apps/building-oauth-apps/authorizing-oauth-apps#device-flow
/// </summary>
public sealed class GitHubDeviceFlow(string clientId, string? host = null, HttpMessageHandler? handler = null)
{
    /// <summary>
    /// Read and write repositories (private ones too), see organisations, change workflow files (writing under
    /// .github/workflows needs its own scope) and read notifications.
    /// </summary>
    public const string Scopes = "repo read:org workflow notifications";

    readonly string host = GitHubClient.NormalizeHost(host);

    /// <summary>Waits between polls - replaced in tests.</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;

    public async Task<DeviceCodeResponse> StartAsync(CancellationToken ct = default)
    {
        if (String.IsNullOrWhiteSpace(clientId))
            throw new GitHubSignInException("GitHub sign-in isn't set up in this build (no OAuth client id)");

        return await this.PostAsync("login/device/code", [new("client_id", clientId), new("scope", Scopes)], GitHubJsonContext.Default.DeviceCodeResponse, ct).ConfigureAwait(false);
    }

    /// <summary>Polls until the user approves (the token), declines or the code expires (<see cref="GitHubSignInException"/>).</summary>
    public async Task<string> WaitForTokenAsync(DeviceCodeResponse code, CancellationToken ct = default)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(code.Interval, 1));
        var deadline = DateTime.UtcNow.AddSeconds(code.ExpiresIn);
        while (DateTime.UtcNow < deadline)
        {
            await this.Delay(interval, ct).ConfigureAwait(false);
            var answer = await this.PostAsync(
                "login/oauth/access_token",
                [new("client_id", clientId), new("device_code", code.DeviceCode), new("grant_type", "urn:ietf:params:oauth:grant-type:device_code")],
                GitHubJsonContext.Default.DeviceTokenResponse,
                ct).ConfigureAwait(false);

            if (!String.IsNullOrEmpty(answer.AccessToken))
                return answer.AccessToken;

            interval = answer.Error switch
            {
                "authorization_pending" => interval,
                // GitHub asks for 5s more each time it says this
                "slow_down" => TimeSpan.FromSeconds(answer.Interval ?? interval.TotalSeconds + 5),
                "expired_token" => throw new GitHubSignInException("The sign-in code expired - start again"),
                "access_denied" => throw new GitHubSignInException("The sign-in was cancelled on GitHub"),
                _ => throw new GitHubSignInException(answer.ErrorDescription ?? answer.Error ?? "GitHub sign-in failed")
            };
        }
        throw new GitHubSignInException("The sign-in code expired - start again");
    }

    async Task<T> PostAsync<T>(string path, KeyValuePair<string, string>[] form, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken ct)
    {
        using var http = handler == null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"https://{this.host}/{path}"))
        {
            Content = new FormUrlEncodedContent(form)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue(GitHubClient.UserAgent, "1.0"));
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new GitHubSignInException($"GitHub answered {(int)response.StatusCode} - is device flow enabled for the OAuth app?");

        return JsonSerializer.Deserialize(text, type) ?? throw new GitHubSignInException("GitHub sent an empty answer");
    }
}
