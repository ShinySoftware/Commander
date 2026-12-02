using System.Text;
using ShinyCommander.Core.Remote;
using ShinyCommander.Remote;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// The SMB provider against a real server. Runs when SHINYCOMMANDER_SMB_HOST is set - e.g. a Samba container:
/// <code>
/// docker run -d --name samba -p 445:445 -e ACCOUNT_tester=secret123 -e UID_tester=1000 \
///   -e 'SAMBA_VOLUME_CONFIG_files=[files]; path=/shares/files; valid users = tester; read only = no; force user = tester' \
///   ghcr.io/servercontainers/samba
/// docker exec samba sh -c 'mkdir -p /shares/files &amp;&amp; chown tester /shares/files'
/// SHINYCOMMANDER_SMB_HOST=127.0.0.1 SHINYCOMMANDER_SMB_USER=tester SHINYCOMMANDER_SMB_PASSWORD=secret123 SHINYCOMMANDER_SMB_SHARE=files
/// </code>
/// Keep the share inside the container: on a macOS folder bind-mounted into Docker, Samba can't open folders for
/// deletion (STATUS_NOT_SUPPORTED) - a limit of the mount, not of the client.
/// </summary>
public class SmbTests
{
    static readonly string? Host = Environment.GetEnvironmentVariable("SHINYCOMMANDER_SMB_HOST");
    static string User => Environment.GetEnvironmentVariable("SHINYCOMMANDER_SMB_USER") ?? String.Empty;
    static string Password => Environment.GetEnvironmentVariable("SHINYCOMMANDER_SMB_PASSWORD") ?? String.Empty;
    static string Share => Environment.GetEnvironmentVariable("SHINYCOMMANDER_SMB_SHARE") ?? "files";

    static async Task<IRemoteFileSystem> Connect(string? password = null)
    {
        Assert.SkipWhen(String.IsNullOrEmpty(Host), "set SHINYCOMMANDER_SMB_HOST to run against an SMB server");
        var connection = new RemoteConnection { Name = "smb", Protocol = RemoteProtocol.Smb, Host = Host!, UserName = User };
        return await new SmbProvider().ConnectAsync(connection, password ?? Password, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Root_is_smb_scheme_on_445()
    {
        var c = new RemoteConnection { Name = "nas", Protocol = RemoteProtocol.Smb, Host = "NAS.local", UserName = "me" };
        c.Root.ShouldBe("smb://me@nas.local");
        c.DefaultPort.ShouldBe(445);
    }

    [Fact]
    public async Task Root_lists_the_shares()
    {
        await using var fs = await Connect();
        var shares = await fs.ListAsync("/", TestContext.Current.CancellationToken);
        shares.ShouldContain(x => x.Name == Share && x.IsDirectory);
        shares.ShouldNotContain(x => x.Name.EndsWith('$'));
    }

    [Fact]
    public async Task Wrong_password_is_an_authentication_error()
    {
        // skipped out here - inside ThrowAsync the skip would count as the wrong exception
        Assert.SkipWhen(String.IsNullOrEmpty(Host), "set SHINYCOMMANDER_SMB_HOST to run against an SMB server");
        await Should.ThrowAsync<RemoteAuthenticationException>(() => Connect("not-the-password"));
    }

    [Fact]
    public async Task Write_list_read_rename_delete()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fs = await Connect();
        var dir = $"/{Share}/test-{Guid.NewGuid():N}";
        await fs.CreateDirectoryAsync(dir, ct);
        try
        {
            var payload = Encoding.UTF8.GetBytes(String.Concat(Enumerable.Repeat("smb round trip ", 200_000)));
            var when = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            await fs.WriteAsync(dir + "/a.txt", new MemoryStream(payload), payload.Length, when, ct);
            await fs.CreateDirectoryAsync(dir + "/sub", ct);

            var listing = await fs.ListAsync(dir, ct);
            listing.Select(x => x.Name).Order().ShouldBe(["a.txt", "sub"]);
            var file = listing.Single(x => x.Name == "a.txt");
            file.Size.ShouldBe(payload.Length);
            file.Modified.ToUniversalTime().ShouldBe(when, TimeSpan.FromSeconds(2));

            await using (var read = await fs.OpenReadAsync(dir + "/a.txt", ct))
            {
                var copy = new MemoryStream();
                await read.CopyToAsync(copy, ct);
                copy.ToArray().ShouldBe(payload);
            }

            await fs.RenameAsync(dir + "/a.txt", dir + "/sub/b.txt", false, ct);
            (await fs.GetItemAsync(dir + "/a.txt", ct)).ShouldBeNull();
            (await fs.GetItemAsync(dir + "/sub/b.txt", ct))!.Size.ShouldBe(payload.Length);

            // a listing may run while a read is open (copying within one server)
            await using (var open = await fs.OpenReadAsync(dir + "/sub/b.txt", ct))
            {
                (await fs.ListAsync(dir + "/sub", ct)).Count.ShouldBe(1);
                (await open.ReadAsync(new byte[16], ct)).ShouldBe(16);
            }
        }
        finally
        {
            await fs.DeleteDirectoryAsync(dir, ct);
        }
        (await fs.GetItemAsync(dir, ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Missing_folder_is_not_found()
    {
        await using var fs = await Connect();
        await Should.ThrowAsync<DirectoryNotFoundException>(() => fs.ListAsync($"/{Share}/no-such-folder", TestContext.Current.CancellationToken));
    }
}
