using ShinyCommander.Core.FileSystem;
using ShinyCommander.Core.Operations;
using ShinyCommander.Core.Remote;
using System.IO.Compression;
using ShinyCommander.Core.Forges;
using ShinyCommander.Core.Forges.AzureDevOps;
using ShinyCommander.Core.Forges.Gitea;
using ShinyCommander.Core.Forges.GitLab;
using ShinyCommander.Core.GitHub;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// Any panel path back to a row - what the clipboard and drags hand over, and what PR files point at - on disk, in an
/// archive and on a server.
/// </summary>
public class EntryLookupTests
{
    readonly MemoryRemote server = new();
    readonly VirtualFileSystem vfs;
    const string Root = "sftp://me@box";

    public EntryLookupTests()
    {
        var connection = new RemoteConnection { Name = "box", Protocol = RemoteProtocol.Sftp, Host = "box", UserName = "me" };
        var sessions = new RemoteSessions(new MemorySecretStore(), [this.server]);
        sessions.Secrets.Set(connection.Id, "pw");
        sessions.SetConnections([connection]);
        this.vfs = new VirtualFileSystem(sessions);
    }

    [Fact]
    public async Task Finds_files_and_folders_on_disk()
    {
        using var tmp = new TempDir();
        var file = tmp.File("a/b.txt", "four");

        var entry = (await this.vfs.GetEntryAsync(file))!;
        entry.Name.ShouldBe("b.txt");
        entry.Size.ShouldBe(4);
        entry.IsDirectory.ShouldBeFalse();
        (await this.vfs.GetEntryAsync(Path.Combine(tmp.Path, "a")))!.IsDirectory.ShouldBeTrue();
        (await this.vfs.GetEntryAsync(Path.Combine(tmp.Path, "nothing"))).ShouldBeNull();
    }

    [Fact]
    public async Task Finds_files_and_folders_inside_an_archive()
    {
        using var tmp = new TempDir();
        var zip = Path.Combine(tmp.Path, "pack.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var writer = new StreamWriter(archive.CreateEntry("docs/deep/readme.md").Open());
            writer.Write("hello");
        }

        var file = (await this.vfs.GetEntryAsync(Path.Combine(zip, "docs", "deep", "readme.md")))!;
        file.IsInArchive.ShouldBeTrue();
        file.Size.ShouldBe(5);

        // a folder only implied by the paths below it
        var folder = (await this.vfs.GetEntryAsync(Path.Combine(zip, "docs")))!;
        folder.IsDirectory.ShouldBeTrue();
        folder.IsInArchive.ShouldBeTrue();
        folder.Name.ShouldBe("docs");

        (await this.vfs.GetEntryAsync(Path.Combine(zip, "missing.txt"))).ShouldBeNull();
        // the archive itself is a file on disk
        (await this.vfs.GetEntryAsync(zip))!.IsInArchive.ShouldBeFalse();
    }

    [Fact]
    public async Task Finds_files_and_folders_on_a_server()
    {
        this.server.AddFile("/var/www/index.html", "<h1/>");

        var file = (await this.vfs.GetEntryAsync(Root + "/var/www/index.html"))!;
        file.IsRemote.ShouldBeTrue();
        file.FullPath.ShouldBe(Root + "/var/www/index.html");
        file.Size.ShouldBe(5);
        (await this.vfs.GetEntryAsync(Root + "/var/www"))!.IsDirectory.ShouldBeTrue();
        (await this.vfs.GetEntryAsync(Root + "/var/none.txt")).ShouldBeNull();

        var root = (await this.vfs.GetEntryAsync(Root))!;
        root.IsDirectory.ShouldBeTrue();
        root.Name.ShouldBe("me@box");
    }

    [Fact]
    public async Task Leaves_out_what_is_gone_and_keeps_the_order()
    {
        using var tmp = new TempDir();
        var a = tmp.File("a.txt");
        var b = tmp.File("b.txt");
        this.server.AddFile("/c.txt", "c");

        var entries = await this.vfs.GetEntriesAsync([b, Path.Combine(tmp.Path, "gone.txt"), Root + "/c.txt", a]);
        entries.Select(x => x.Name).ShouldBe(["b.txt", "c.txt", "a.txt"]);
    }

    [Fact]
    public async Task A_server_file_copies_to_another_server_folder_from_its_path_alone()
    {
        this.server.AddFile("/from/a.txt", "A");
        var entry = (await this.vfs.GetEntryAsync(Root + "/from/a.txt"))!;

        var result = await new FileOperationService(this.vfs).CopyAsync([entry], new OperationTarget(Root + "/to"));

        result.Errors.ShouldBeEmpty();
        this.server.Read("/to/a.txt").ShouldBe("A");
    }

    // ---- forge paths: the way back from a repository, branch and file to a panel path ---------------------------

    public static TheoryData<string> GitHubStylePaths => ["/octo/app", "/octo/app/main", "/octo/app/feature∕x/src/a.cs"];

    [Theory]
    [MemberData(nameof(GitHubStylePaths))]
    public void GitHub_paths_go_there_and_back(string inner)
    {
        var provider = new GitHubProvider();
        var at = provider.Locate(inner)!;
        provider.PathOf(at).ShouldBe(inner);
    }

    [Fact]
    public void Gitea_and_Azure_DevOps_name_two_levels_too()
    {
        new GiteaProvider().PathOf(new ForgeLocation("octo/app", "feature/x", "src/a.cs")).ShouldBe("/octo/app/feature∕x/src/a.cs");
        new AzureDevOpsProvider().PathOf(new ForgeLocation("My Project/app", "main", "README.md")).ShouldBe("/My Project/app/main/README.md");
    }

    [Fact]
    public void GitLab_groups_are_one_segment()
    {
        var provider = new GitLabProvider();
        var inner = provider.PathOf(new ForgeLocation("acme/tools/cli", "feature/x", "src/a.cs"));
        inner.ShouldBe("/acme∕tools/cli/feature∕x/src/a.cs");
        provider.Locate(inner).ShouldBe(new ForgeLocation("acme/tools/cli", "feature/x", "src/a.cs"));
        provider.PathOf(new ForgeLocation("alice/notes", null, null)).ShouldBe("/alice/notes");
    }
}
