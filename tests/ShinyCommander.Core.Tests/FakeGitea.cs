using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// Enough of Gitea's API v1, in memory, to drive <c>GiteaFileSystem</c> and <c>GiteaForge</c>: one account with
/// repositories whose branches point at commits holding flat file maps (path -> blob). Every request is logged with
/// its JSON body so tests can check what was sent - one ChangeFiles call per change, with the right shas.
/// </summary>
sealed class FakeGitea : HttpMessageHandler
{
    public const string Token = "gitea_test";
    public const string Login = "gopher";
    public const string Host = "git.example.com";

    public sealed record Blob(string Sha, byte[] Bytes);

    public sealed record Commit(Dictionary<string, Blob> Files, string? Parent, string Message, DateTime Date);

    public readonly Dictionary<string, Commit> Commits = new();
    /// <summary>"owner/repo" -> branch -> commit sha.</summary>
    public readonly Dictionary<string, Dictionary<string, string>> Branches = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> DefaultBranch = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Orgs = ["team"];
    public readonly List<(string Line, JsonNode? Body)> Requests = [];

    /// <summary>The server's cap on tree entries per page (DEFAULT_GIT_TREES_PER_PAGE).</summary>
    public int TreePageCap { get; set; } = 1000;

    /// <summary>Whether PATCH /branches/:b exists (Gitea 1.23+).</summary>
    public bool CanRenameBranches { get; set; } = true;

    /// <summary>Runs an action before the next ChangeFiles is applied, as if someone else pushed.</summary>
    public Action? BeforeChange { get; set; }

    public sealed class Release
    {
        public long Id;
        public required string Tag;
        public bool Draft;
        public string? Target;
        public Dictionary<string, (long Id, byte[] Bytes)> Assets = new();
    }

    /// <summary>"owner/repo" -> its releases.</summary>
    public readonly Dictionary<string, List<Release>> Releases = new(StringComparer.OrdinalIgnoreCase);

    public sealed class Issue
    {
        public required string Repo;
        public int Number;
        public required string Title;
        public bool IsPull;
        public string State = "open";
        public bool Merged;
        public string Author = "someone";
        public DateTime Updated = new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        public bool ReviewRequested, Created, Assigned, Mentioned;
        public List<string> Comments = [];
    }

    public readonly List<Issue> Issues = [];
    public readonly List<JsonObject> Notifications = [];
    /// <summary>Actions runs per repository; null is a server without the runs list (404).</summary>
    public JsonArray? Runs { get; set; }
    public string Diff { get; set; } = String.Empty;

    long nextId = 100;
    int nextCommit;

    static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData(bytes));

    static Blob NewBlob(byte[] bytes) => new(Sha(bytes), bytes);

    string NewCommit(Commit commit)
    {
        var sha = (++this.nextCommit).ToString("x40");
        this.Commits[sha] = commit;
        return sha;
    }

    public void AddRepo(string fullName, Dictionary<string, string> files, string branch = "main")
    {
        var blobs = files.ToDictionary(x => x.Key, x => NewBlob(Encoding.UTF8.GetBytes(x.Value)));
        var commit = this.NewCommit(new Commit(blobs, null, "init", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)));
        this.Branches[fullName] = new Dictionary<string, string> { [branch] = commit };
        this.DefaultBranch[fullName] = branch;
    }

    Dictionary<string, Blob> FilesAt(string repo, string branch) => this.Commits[this.Branches[repo][branch]].Files;

    /// <summary>A file's text at a branch head, or null.</summary>
    public string? Read(string repo, string branch, string path)
        => this.FilesAt(repo, branch).TryGetValue(path, out var blob) ? Encoding.UTF8.GetString(blob.Bytes) : null;

    public string BlobSha(string repo, string branch, string path) => this.FilesAt(repo, branch)[path].Sha;

    public int CommitCount(string repo, string branch)
    {
        var count = 0;
        for (string? c = this.Branches[repo][branch]; c != null; c = this.Commits[c].Parent)
            count++;
        return count;
    }

    public string HeadMessage(string repo, string branch) => this.Commits[this.Branches[repo][branch]].Message;

    /// <summary>The ChangeFiles bodies sent so far.</summary>
    public List<JsonNode> Changes => this.Requests.Where(x => x.Line.StartsWith("POST ", StringComparison.Ordinal) && x.Line.EndsWith("/contents", StringComparison.Ordinal)).Select(x => x.Body!).ToList();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var method = request.Method.Method;
        var full = uri.AbsolutePath.TrimStart('/');
        var isApi = full.StartsWith("api/v1/", StringComparison.Ordinal);
        var path = isApi ? full["api/v1/".Length..] : full;
        var query = QueryOf(uri);

        var isForm = request.Content is MultipartFormDataContent;
        var text = request.Content == null || isForm ? null : await request.Content.ReadAsStringAsync(ct);
        var body = String.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
        this.Requests.Add(($"{method} {path}", body));

        if (uri.Host != Host)
            return NotFound();
        if (request.Headers.Authorization?.Scheme != "token" || request.Headers.Authorization.Parameter != Token)
            return Json(HttpStatusCode.Unauthorized, new JsonObject { ["message"] = "user does not exist" });

        var seg = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (!isApi)
            return this.WebDownload(seg);

        if (path == "user")
            return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 1, ["login"] = Login });
        if (path == "user/orgs")
            return Json(HttpStatusCode.OK, new JsonArray(this.Orgs.Select(x => (JsonNode)new JsonObject { ["name"] = x, ["username"] = x }).ToArray()));
        if (path == "user/repos" && method == "GET")
            return Json(HttpStatusCode.OK, this.Repos(x => x.StartsWith(Login + "/", StringComparison.OrdinalIgnoreCase) || this.Orgs.Any(o => x.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase))));
        if (path == "user/repos" && method == "POST")
            return this.CreateRepo(Login, body!);
        if (seg is ["orgs", var org, "repos"] && method == "POST")
            return this.CreateRepo(org, body!);
        if (seg is ["orgs", var o2, "repos"])
            return this.Orgs.Contains(o2) ? Json(HttpStatusCode.OK, this.Repos(x => x.StartsWith(o2 + "/", StringComparison.OrdinalIgnoreCase))) : NotFound();
        if (seg is ["users", var user, "repos"])
            return Json(HttpStatusCode.OK, this.Repos(x => x.StartsWith(user + "/", StringComparison.OrdinalIgnoreCase)));
        if (seg is ["users", var u])
            return Json(HttpStatusCode.OK, new JsonObject { ["login"] = u });
        if (path == "repos/issues/search")
            return Json(HttpStatusCode.OK, new JsonArray(this.Search(query).Select(x => (JsonNode)IssueJson(x)).ToArray()));
        if (path == "notifications")
            return Json(HttpStatusCode.OK, new JsonArray(this.Notifications.Where(n => query["status-types"].Contains(n["unread"]!.GetValue<bool>() ? "unread" : "read")).Select(n => n.DeepClone()).ToArray()));
        if (seg is ["notifications", "threads", var thread] && method == "PATCH")
        {
            this.Notifications.Single(n => n["id"]!.GetValue<long>().ToString() == thread)["unread"] = false;
            return new HttpResponseMessage(HttpStatusCode.ResetContent);
        }

        if (seg.Length < 3 || seg[0] != "repos")
            return NotFound();

        var repo = $"{seg[1]}/{seg[2]}";
        if (!this.Branches.TryGetValue(repo, out var branches))
            return NotFound();
        var rest = seg[3..];

        switch (rest)
        {
            case [] when method == "GET":
                return Json(HttpStatusCode.OK, this.RepoJson(repo));
            case [] when method == "PATCH":
            {
                var to = $"{seg[1]}/{body!["name"]!.GetValue<string>()}";
                this.Branches[to] = branches;
                this.Branches.Remove(repo);
                this.DefaultBranch[to] = this.DefaultBranch[repo];
                return Json(HttpStatusCode.OK, this.RepoJson(to));
            }

            case ["branches"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(branches.Select(x => (JsonNode)this.BranchJson(x.Key, x.Value)).ToArray()));
            case ["branches"] when method == "POST":
            {
                var name = body!["new_branch_name"]!.GetValue<string>();
                var from = body["old_branch_name"]!.GetValue<string>();
                if (branches.ContainsKey(name))
                    return Json(HttpStatusCode.Conflict, new JsonObject { ["message"] = "branch exists" });
                branches[name] = branches[from];
                return Json(HttpStatusCode.Created, this.BranchJson(name, branches[name]));
            }
            case ["branches", .. var b] when method == "GET":
            {
                var name = String.Join('/', b);
                return branches.TryGetValue(name, out var sha) ? Json(HttpStatusCode.OK, this.BranchJson(name, sha)) : NotFound();
            }
            case ["branches", .. var b] when method == "DELETE":
                return branches.Remove(String.Join('/', b)) ? new HttpResponseMessage(HttpStatusCode.NoContent) : NotFound();
            case ["branches", .. var b] when method == "PATCH":
            {
                if (!this.CanRenameBranches)
                    return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
                var from = String.Join('/', b);
                var to = body!["name"]!.GetValue<string>();
                branches[to] = branches[from];
                branches.Remove(from);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            case ["git", "trees", var sha] when method == "GET":
                return this.Tree(sha, query);

            case ["contents"] when method == "POST":
                return this.ChangeFiles(repo, body!);
            case ["contents", .. var p] when method == "GET":
                return this.Contents(repo, query["ref"].Single(), String.Join('/', p));
            case ["media", .. var p] when method == "GET":
            {
                var files = this.FilesAt(repo, query["ref"].Single());
                return files.TryGetValue(String.Join('/', p), out var blob) ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(blob.Bytes) } : NotFound();
            }

            case ["releases"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.ReleasesOf(repo).Select(x => (JsonNode)ReleaseJson(repo, x)).ToArray()));
            case ["releases"] when method == "POST":
            {
                var release = new Release { Id = ++this.nextId, Tag = body!["tag_name"]!.GetValue<string>(), Draft = body["draft"]!.GetValue<bool>(), Target = body["target_commitish"]?.GetValue<string>() };
                this.ReleasesOf(repo).Add(release);
                return Json(HttpStatusCode.Created, ReleaseJson(repo, release));
            }
            case ["releases", var id] when method == "DELETE":
                this.ReleasesOf(repo).RemoveAll(x => x.Id == Int64.Parse(id));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ["releases", var id, "assets"] when method == "POST":
                return await this.Upload(repo, Int64.Parse(id), query["name"].Single(), request.Content!, ct);
            case ["releases", var id, "assets", var aid] when method == "DELETE":
            {
                var r = this.ReleasesOf(repo).Single(x => x.Id == Int64.Parse(id));
                r.Assets.Remove(r.Assets.Single(x => x.Value.Id == Int64.Parse(aid)).Key);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            case ["releases", var id, "assets", var aid] when method == "PATCH":
            {
                var r = this.ReleasesOf(repo).Single(x => x.Id == Int64.Parse(id));
                var old = r.Assets.Single(x => x.Value.Id == Int64.Parse(aid));
                r.Assets.Remove(old.Key);
                var to = body!["name"]!.GetValue<string>();
                r.Assets[to] = old.Value;
                return Json(HttpStatusCode.Created, AssetJson(repo, r.Tag, to, old.Value));
            }

            case ["issues"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.Issues
                    .Where(x => x.Repo == repo && x.State == query["state"].Single() && x.IsPull == (query["type"].Single() == "pulls"))
                    .Select(x => (JsonNode)IssueJson(x)).ToArray()));
            case ["issues", var n] when method == "GET":
                return Json(HttpStatusCode.OK, IssueJson(this.IssueAt(repo, n)));
            case ["issues", var n] when method == "PATCH":
            {
                var issue = this.IssueAt(repo, n);
                issue.State = body!["state"]!.GetValue<string>();
                return Json(HttpStatusCode.Created, IssueJson(issue));
            }
            case ["issues", var n, "comments"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.IssueAt(repo, n).Comments
                    .Select((c, i) => (JsonNode)new JsonObject { ["id"] = i + 1, ["user"] = new JsonObject { ["login"] = "reviewer" }, ["body"] = c, ["created_at"] = "2026-03-02T00:00:00Z" })
                    .ToArray()));
            case ["issues", var n, "comments"] when method == "POST":
                this.IssueAt(repo, n).Comments.Add(body!["body"]!.GetValue<string>());
                return Json(HttpStatusCode.Created, new JsonObject { ["id"] = 9, ["body"] = body["body"]!.GetValue<string>(), ["created_at"] = "2026-03-02T00:00:00Z" });
            case ["pulls", var n] when n.EndsWith(".diff", StringComparison.Ordinal):
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(this.Diff) };
            case ["pulls", var n] when method == "GET":
                return Json(HttpStatusCode.OK, PullJson(this.IssueAt(repo, n)));
            case ["pulls", _, "files"]:
                return Json(HttpStatusCode.OK, JsonNode.Parse("""[{"filename":"src/a.cs","status":"modified","additions":2,"deletions":1},{"filename":"logo.png","status":"added","additions":0,"deletions":0}]""")!);
            case ["pulls", _, "reviews"] when method == "POST":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 5, ["state"] = body!["event"]!.GetValue<string>() });
            case ["pulls", var n, "merge"] when method == "POST":
            {
                var issue = this.IssueAt(repo, n);
                issue.Merged = true;
                issue.State = "closed";
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            case ["commits", _, "status"]:
                return Json(HttpStatusCode.OK, JsonNode.Parse("""{"state":"pending","statuses":[{"context":"ci/build","status":"success","target_url":"https://ci/1"},{"context":"ci/test","status":"pending"},{"context":"lint","status":"warning"}]}""")!);
            case ["actions", "runs"]:
                return this.Runs == null ? NotFound() : Json(HttpStatusCode.OK, new JsonObject { ["total_count"] = this.Runs.Count, ["workflow_runs"] = this.Runs.DeepClone() });
        }
        return NotFound();
    }

    static FakeQuery QueryOf(Uri uri)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pairs = uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2));
        foreach (var pair in pairs)
        {
            var key = Uri.UnescapeDataString(pair[0]);
            if (!result.TryGetValue(key, out var list))
                result[key] = list = [];
            list.Add(pair.Length > 1 ? Uri.UnescapeDataString(pair[1]) : String.Empty);
        }
        return new FakeQuery(result);
    }

    HttpResponseMessage CreateRepo(string owner, JsonNode body)
    {
        var name = body["name"]!.GetValue<string>();
        this.AddRepo($"{owner}/{name}", new Dictionary<string, string> { ["README.md"] = "# " + name });
        return Json(HttpStatusCode.Created, this.RepoJson($"{owner}/{name}"));
    }

    JsonArray Repos(Func<string, bool> which) => new(this.Branches.Keys.Where(which).Select(x => (JsonNode)this.RepoJson(x)).ToArray());

    JsonObject RepoJson(string fullName) => new()
    {
        ["id"] = 1,
        ["name"] = fullName.Split('/')[1],
        ["full_name"] = fullName,
        ["owner"] = new JsonObject { ["login"] = fullName.Split('/')[0] },
        ["private"] = false,
        ["archived"] = false,
        ["fork"] = false,
        ["empty"] = false,
        ["default_branch"] = this.DefaultBranch[fullName],
        ["updated_at"] = "2026-01-02T03:04:05Z"
    };

    JsonObject BranchJson(string name, string sha) => new()
    {
        ["name"] = name,
        ["commit"] = new JsonObject { ["id"] = sha, ["message"] = this.Commits[sha].Message, ["timestamp"] = this.Commits[sha].Date.ToString("O") },
        ["protected"] = false
    };

    /// <summary>A commit's tree as the recursive API pages it: folders and files, "truncated" on every page of a big one.</summary>
    HttpResponseMessage Tree(string sha, FakeQuery query)
    {
        if (!this.Commits.TryGetValue(sha, out var commit))
            return NotFound();
        var files = commit.Files;
        var dirs = files.Keys
            .SelectMany(p => Enumerable.Range(1, p.Count(c => c == '/')).Select(n => String.Join('/', p.Split('/').Take(n))))
            .Distinct();
        var entries = dirs.Select(d => (Path: d, Node: (JsonNode)new JsonObject { ["path"] = d, ["mode"] = "040000", ["type"] = "tree", ["sha"] = "t" + d, ["size"] = 0 }))
            .Concat(files.Select(f => (Path: f.Key, Node: (JsonNode)new JsonObject { ["path"] = f.Key, ["mode"] = "100644", ["type"] = "blob", ["sha"] = f.Value.Sha, ["size"] = f.Value.Bytes.Length })))
            .OrderBy(x => x.Path, StringComparer.Ordinal)
            .Select(x => x.Node)
            .ToList();

        var perPage = Math.Min(Int32.Parse(query["per_page"].Single()), this.TreePageCap);
        var page = Int32.Parse(query["page"].Single());
        var slice = entries.Skip(perPage * (page - 1)).Take(perPage).ToArray();
        return Json(HttpStatusCode.OK, new JsonObject
        {
            ["sha"] = sha,
            ["tree"] = new JsonArray(slice),
            ["truncated"] = entries.Count > perPage,
            ["page"] = page,
            ["total_count"] = entries.Count
        });
    }

    HttpResponseMessage Contents(string repo, string branch, string path)
    {
        var files = this.FilesAt(repo, branch);
        if (files.TryGetValue(path, out var file))
            return Json(HttpStatusCode.OK, new JsonObject { ["name"] = path.Split('/')[^1], ["path"] = path, ["type"] = "file", ["sha"] = file.Sha, ["size"] = file.Bytes.Length });

        var prefix = path.Length == 0 ? String.Empty : path + "/";
        var under = files.Where(x => x.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        if (under.Count == 0)
            return NotFound();
        var children = under
            .Select(x => x.Key[prefix.Length..])
            .Select(x => x.Contains('/') ? (Name: x[..x.IndexOf('/')], Dir: true) : (Name: x, Dir: false))
            .Distinct()
            .Select(x => (JsonNode)new JsonObject
            {
                ["name"] = x.Name,
                ["path"] = prefix + x.Name,
                ["type"] = x.Dir ? "dir" : "file",
                ["sha"] = x.Dir ? "t" + prefix + x.Name : files[prefix + x.Name].Sha,
                ["size"] = x.Dir ? 0 : files[prefix + x.Name].Bytes.Length
            })
            .ToArray();
        return Json(HttpStatusCode.OK, new JsonArray(children));
    }

    /// <summary>POST /contents: every operation checked the way Gitea does (shas must match), then one commit.</summary>
    HttpResponseMessage ChangeFiles(string repo, JsonNode body)
    {
        this.BeforeChange?.Invoke();
        this.BeforeChange = null;

        var branch = body["branch"]!.GetValue<string>();
        var head = this.Branches[repo][branch];
        var files = new Dictionary<string, Blob>(this.Commits[head].Files);
        foreach (var op in body["files"]!.AsArray())
        {
            var operation = op!["operation"]!.GetValue<string>();
            var path = op["path"]!.GetValue<string>();
            var sha = op["sha"]?.GetValue<string>();
            var from = op["from_path"]?.GetValue<string>() ?? path;
            var content = Convert.FromBase64String(op["content"]?.GetValue<string>() ?? String.Empty);
            switch (operation)
            {
                case "create":
                    if (files.ContainsKey(path))
                        return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = $"repository file already exists [path: {path}]" });
                    files[path] = NewBlob(content);
                    break;
                case "update":
                    if (!files.TryGetValue(from, out var old))
                        return NotFound();
                    if (sha != old.Sha)
                        return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = $"sha does not match [given: {sha}, expected: {old.Sha}]" });
                    if (from != path && files.ContainsKey(path))
                        return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = $"repository file already exists [path: {path}]" });
                    files.Remove(from);
                    files[path] = NewBlob(content);
                    break;
                case "delete":
                    if (!files.TryGetValue(path, out var gone))
                        return NotFound();
                    if (sha != gone.Sha)
                        return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = "sha does not match" });
                    files.Remove(path);
                    break;
                default:
                    return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = $"unknown operation {operation}" });
            }
        }
        var commit = this.NewCommit(new Commit(files, head, body["message"]!.GetValue<string>(), DateTime.UtcNow));
        this.Branches[repo][branch] = commit;
        return Json(HttpStatusCode.Created, new JsonObject { ["commit"] = new JsonObject { ["sha"] = commit } });
    }

    List<Release> ReleasesOf(string repo) => this.Releases.TryGetValue(repo, out var list) ? list : this.Releases[repo] = [];

    static JsonObject ReleaseJson(string repo, Release r) => new()
    {
        ["id"] = r.Id,
        ["tag_name"] = r.Tag,
        ["name"] = r.Tag,
        ["draft"] = r.Draft,
        ["prerelease"] = false,
        ["created_at"] = "2026-02-03T04:05:06Z",
        ["assets"] = new JsonArray(r.Assets.Select(x => (JsonNode)AssetJson(repo, r.Tag, x.Key, x.Value)).ToArray())
    };

    /// <summary>browser_download_url as a server with a stale ROOT_URL builds it - the client must not follow it.</summary>
    static JsonObject AssetJson(string repo, string tag, string name, (long Id, byte[] Bytes) a) => new()
    {
        ["id"] = a.Id,
        ["name"] = name,
        ["size"] = a.Bytes.Length,
        ["created_at"] = "2026-02-03T04:05:06Z",
        ["browser_download_url"] = $"http://localhost:3000/{repo}/releases/download/{tag}/{name}"
    };

    HttpResponseMessage WebDownload(string[] seg)
    {
        // /owner/repo/releases/download/tag/name
        if (seg is not [var owner, var name, "releases", "download", var tag, var file])
            return NotFound();
        var release = this.ReleasesOf($"{owner}/{name}").SingleOrDefault(x => x.Tag == tag);
        return release != null && release.Assets.TryGetValue(file, out var asset)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(asset.Bytes) }
            : NotFound();
    }

    async Task<HttpResponseMessage> Upload(string repo, long id, string name, HttpContent content, CancellationToken ct)
    {
        var form = (MultipartFormDataContent)content;
        var part = form.Single(x => x.Headers.ContentDisposition?.Name?.Trim('"') == "attachment");
        var release = this.ReleasesOf(repo).Single(x => x.Id == id);
        var asset = (++this.nextId, await part.ReadAsByteArrayAsync(ct));
        release.Assets[name] = asset;
        return Json(HttpStatusCode.Created, AssetJson(repo, release.Tag, name, asset));
    }

    IEnumerable<Issue> Search(FakeQuery query)
    {
        var pulls = query["type"].Single() == "pulls";
        var owner = query["owner"].SingleOrDefault();
        bool Flag(string name) => query[name].SingleOrDefault() == "true";
        return this.Issues.Where(x =>
            x.IsPull == pulls
            && x.State == query["state"].Single()
            && (owner == null || x.Repo.StartsWith(owner + "/", StringComparison.OrdinalIgnoreCase))
            && ((Flag("review_requested") && x.ReviewRequested) || (Flag("created") && x.Created) || (Flag("assigned") && x.Assigned) || (Flag("mentioned") && x.Mentioned)));
    }

    Issue IssueAt(string repo, string number) => this.Issues.Single(x => x.Repo == repo && x.Number == Int32.Parse(number));

    static JsonObject IssueJson(Issue i)
    {
        var json = new JsonObject
        {
            ["id"] = i.Number + 1000,
            ["number"] = i.Number,
            ["title"] = i.Title,
            ["state"] = i.State,
            ["user"] = new JsonObject { ["login"] = i.Author },
            ["html_url"] = $"https://{Host}/{i.Repo}/{(i.IsPull ? "pulls" : "issues")}/{i.Number}",
            ["created_at"] = "2026-02-01T00:00:00Z",
            ["updated_at"] = i.Updated.ToString("O"),
            ["comments"] = i.Comments.Count,
            ["body"] = "the description",
            ["repository"] = new JsonObject { ["id"] = 1, ["name"] = i.Repo.Split('/')[1], ["owner"] = i.Repo.Split('/')[0], ["full_name"] = i.Repo }
        };
        if (i.IsPull)
            json["pull_request"] = new JsonObject { ["merged"] = i.Merged, ["merged_at"] = i.Merged ? "2026-03-03T00:00:00Z" : null };
        return json;
    }

    static JsonObject PullJson(Issue i) => new()
    {
        ["number"] = i.Number,
        ["title"] = i.Title,
        ["state"] = i.State,
        ["body"] = "the description",
        ["user"] = new JsonObject { ["login"] = i.Author },
        ["head"] = new JsonObject { ["ref"] = "feature/x", ["sha"] = "abc123", ["label"] = "feature/x" },
        ["base"] = new JsonObject { ["ref"] = "main", ["sha"] = "def456", ["label"] = "main" },
        ["merged"] = i.Merged,
        ["mergeable"] = true,
        ["html_url"] = $"https://{Host}/{i.Repo}/pulls/{i.Number}",
        ["created_at"] = "2026-02-01T00:00:00Z"
    };

    static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, new JsonObject { ["message"] = "Not Found" });

    static HttpResponseMessage Json(HttpStatusCode status, JsonNode node) => new(status)
    {
        Content = new StringContent(node.ToJsonString(new JsonSerializerOptions()), Encoding.UTF8, "application/json")
    };
}

/// <summary>A request's query string: each key's values, an empty list for a key that isn't there.</summary>
sealed class FakeQuery(Dictionary<string, List<string>> values)
{
    public List<string> this[string key] => values.TryGetValue(key, out var list) ? list : [];
}
