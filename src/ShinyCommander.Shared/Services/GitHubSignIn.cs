using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Services;

/// <summary>
/// Signing in to GitHub with the OAuth device flow: show the one-time code (and put it on the clipboard), open
/// github.com/login/device, and wait for the user to approve. Used by the connection editor and whenever a saved
/// token stops working.
/// </summary>
[Singleton]
public sealed class GitHubSignIn(IAppDialogs dialogs)
{
    /// <summary>
    /// The Shiny Commander OAuth App's client id (Settings → Developer settings → OAuth Apps, "Enable Device Flow"
    /// ticked). It's public by design - the device flow uses no client secret.
    /// </summary>
    public const string BuiltInClientId = "";

    /// <summary>The built-in id, or SHINYCOMMANDER_GITHUB_CLIENT_ID for a development app.</summary>
    public static string ClientId => Environment.GetEnvironmentVariable("SHINYCOMMANDER_GITHUB_CLIENT_ID") is { Length: > 0 } id ? id : BuiltInClientId;

    /// <summary>The token and login, or null when the user gave up or GitHub said no (already shown to them).</summary>
    public async Task<(string Token, string Login)?> SignInAsync(string? host, CancellationToken ct = default)
    {
        var flow = new GitHubDeviceFlow(ClientId, host);
        try
        {
            var code = await flow.StartAsync(ct);
            await Clipboard.Default.SetTextAsync(code.UserCode);
            var go = await dialogs.Confirm(L.GitHub_SignInTitle, L.GitHub_SignInCodeFormat(code.UserCode, code.VerificationUri), L.GitHub_OpenGitHub, L.Common_Cancel);
            if (!go)
                return null;

            await Launcher.Default.OpenAsync(new Uri(code.VerificationUri));
            await dialogs.Toast(L.GitHub_Waiting);
            var token = await flow.WaitForTokenAsync(code, ct);
            var login = await GetLoginAsync(token, host, ct);
            await dialogs.Toast(L.GitHub_SignedInFormat(login), ToastKind.Success);
            return (token, login);
        }
        catch (Exception ex) when (ex is GitHubSignInException or HttpRequestException or IOException)
        {
            await dialogs.Alert(L.GitHub_SignInTitle, ex.Message);
            return null;
        }
    }

    /// <summary>Whose token this is - also how a pasted personal access token is checked.</summary>
    public static async Task<string> GetLoginAsync(string token, string? host, CancellationToken ct = default)
    {
        using var client = new GitHubClient(token, host);
        var user = await client.GetUserAsync(ct);
        return user.Login;
    }
}
