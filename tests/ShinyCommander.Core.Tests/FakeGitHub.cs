using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// Enough of GitHub's REST API, in memory, to drive <c>GitHubFileSystem</c>: one account with repositories whose
/// branches point at commits over flat trees (path -> blob). Requests are logged so tests can count commits.
/// </summary>
sealed class FakeGitHub : HttpMessageHandler
{
    public const string Token = "gho_test";
    public const string Login = "octo";

    public sealed record Commit(string Tree, string? Parent, string Message, DateTime Date);

    public readonly Dictionary<string, byte[]> Blobs = new();
    public readonly Dictionary<string, Dictionary<string, (string Mode, string Sha)>> Trees = new();
    public readonly Dictionary<string, Commit> Commits = new();
    /// <summary>"owner/repo" -> branch -> commit sha.</summary>
    public readonly Dictionary<string, Dictionary<string, string>> Refs = new(StringComparer.OrdinalIgnoreCase);
    public readonly Dictionary<string, string> DefaultBranch = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Orgs = ["shinyorg"];
    public readonly List<string> Log = [];

    public sealed class Release
    {
        public long Id;
        public required string Tag;
        public bool Draft;
        public Dictionary<string, (long Id, byte[] Bytes)> Assets = new();
    }

    /// <summary>"owner/repo" -> its releases.</summary>
    public readonly Dictionary<string, List<Release>> Releases = new(StringComparer.OrdinalIgnoreCase);
    long nextId = 100;

    /// <summary>Moves the branch on before the next ref update, as if someone else pushed.</summary>
    public Action? BeforeRefUpdate { get; set; }

    int next;
    string NewSha() => (++this.next).ToString("x40");

    public void AddRepo(string fullName, Dictionary<string, string> files, string branch = "main")
    {
        var tree = this.NewTree(files.ToDictionary(x => x.Key, x => ("100644", this.AddBlob(Encoding.UTF8.GetBytes(x.Value)))));
        var commit = this.NewSha();
        this.Commits[commit] = new Commit(tree, null, "init", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        this.Refs[fullName] = new Dictionary<string, string> { [branch] = commit };
        this.DefaultBranch[fullName] = branch;
    }

    string AddBlob(byte[] bytes)
    {
        var sha = this.NewSha();
        this.Blobs[sha] = bytes;
        return sha;
    }

    string NewTree(Dictionary<string, (string Mode, string Sha)> files)
    {
        var sha = this.NewSha();
        this.Trees[sha] = files;
        return sha;
    }

    /// <summary>A file's text at a branch head, or null.</summary>
    public string? Read(string repo, string branch, string path)
    {
        var tree = this.Trees[this.Commits[this.Refs[repo][branch]].Tree];
        return tree.TryGetValue(path, out var f) ? Encoding.UTF8.GetString(this.Blobs[f.Sha]) : null;
    }

    public int CommitCount(string repo, string branch)
    {
        var count = 0;
        for (string? c = this.Refs[repo][branch]; c != null; c = this.Commits[c].Parent)
            count++;
        return count;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath.TrimStart('/');
        var isUpload = request.RequestUri.Host == "uploads.github.com";
        var query = request.RequestUri.Query;
        this.Log.Add($"{request.Method} {path}{query}");

        if (request.Headers.Authorization?.Parameter != Token)
            return Json(HttpStatusCode.Unauthorized, new JsonObject { ["message"] = "Bad credentials" });

        if (isUpload)
            return await this.Upload(request, ct);

        var body = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        var seg = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
        var method = request.Method.Method;

        if (path == "user")
            return Json(HttpStatusCode.OK, new JsonObject { ["login"] = Login });
        if (path == "user/orgs")
            return Json(HttpStatusCode.OK, new JsonArray(this.Orgs.Select(x => (JsonNode)new JsonObject { ["login"] = x }).ToArray()));
        if (path == "user/repos" && method == "GET")
            return Json(HttpStatusCode.OK, this.ReposOf(Login));
        if (path == "user/repos" && method == "POST")
        {
            var name = body!["name"]!.GetValue<string>();
            this.AddRepo($"{Login}/{name}", new Dictionary<string, string> { ["README.md"] = "# " + name });
            return Json(HttpStatusCode.Created, this.RepoJson($"{Login}/{name}"));
        }
        if (seg is ["orgs", var org, "repos"])
            return this.Orgs.Contains(org) ? Json(HttpStatusCode.OK, this.ReposOf(org)) : NotFound();
        if (seg is ["users", var user, "repos"])
            return Json(HttpStatusCode.OK, this.ReposOf(user));
        if (seg is ["users", var u])
            return Json(HttpStatusCode.OK, new JsonObject { ["login"] = u });

        if (seg.Length < 3 || seg[0] != "repos")
            return NotFound();

        var repo = $"{seg[1]}/{seg[2]}";
        if (!this.Refs.TryGetValue(repo, out var refs))
            return NotFound();
        var rest = seg[3..];

        switch (rest)
        {
            case [] when method == "GET":
                return Json(HttpStatusCode.OK, this.RepoJson(repo));
            case ["releases"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.ReleasesOf(repo).Select(x => (JsonNode)this.ReleaseJson(repo, x)).ToArray()));
            case ["releases"] when method == "POST":
            {
                var release = new Release { Id = ++this.nextId, Tag = body!["tag_name"]!.GetValue<string>(), Draft = body["draft"]!.GetValue<bool>() };
                this.ReleasesOf(repo).Add(release);
                return Json(HttpStatusCode.Created, this.ReleaseJson(repo, release));
            }
            case ["releases", "assets", var id] when method == "GET":
            {
                var asset = this.ReleasesOf(repo).SelectMany(x => x.Assets.Values).Single(x => x.Id == Int64.Parse(id));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(asset.Bytes) };
            }
            case ["releases", "assets", var id] when method == "DELETE":
                foreach (var r in this.ReleasesOf(repo))
                {
                    foreach (var name in r.Assets.Where(x => x.Value.Id == Int64.Parse(id)).Select(x => x.Key).ToList())
                        r.Assets.Remove(name);
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ["releases", "assets", var id] when method == "PATCH":
            {
                var r = this.ReleasesOf(repo).Single(x => x.Assets.Values.Any(a => a.Id == Int64.Parse(id)));
                var old = r.Assets.Single(x => x.Value.Id == Int64.Parse(id));
                r.Assets.Remove(old.Key);
                var to = body!["name"]!.GetValue<string>();
                r.Assets[to] = old.Value;
                return Json(HttpStatusCode.OK, AssetJson(to, old.Value));
            }
            case ["releases", var id] when method == "DELETE":
                this.ReleasesOf(repo).RemoveAll(x => x.Id == Int64.Parse(id));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ["branches"]:
                return Json(HttpStatusCode.OK, new JsonArray(refs.Select(x => (JsonNode)new JsonObject { ["name"] = x.Key, ["commit"] = new JsonObject { ["sha"] = x.Value } }).ToArray()));
            case ["branches", .. var b, "rename"]:
            {
                var from = String.Join('/', b);
                var to = body!["new_name"]!.GetValue<string>();
                refs[to] = refs[from];
                refs.Remove(from);
                return Json(HttpStatusCode.Created, new JsonObject { ["name"] = to, ["commit"] = new JsonObject { ["sha"] = refs[to] } });
            }
            case ["git", "ref", "heads", .. var b]:
            {
                var name = String.Join('/', b);
                return refs.TryGetValue(name, out var sha) ? Json(HttpStatusCode.OK, RefJson(name, sha)) : NotFound();
            }
            case ["git", "refs"] when method == "POST":
            {
                var name = body!["ref"]!.GetValue<string>()["refs/heads/".Length..];
                refs[name] = body["sha"]!.GetValue<string>();
                return Json(HttpStatusCode.Created, RefJson(name, refs[name]));
            }
            case ["git", "refs", "heads", .. var b] when method == "PATCH":
            {
                this.BeforeRefUpdate?.Invoke();
                this.BeforeRefUpdate = null;
                var name = String.Join('/', b);
                var sha = body!["sha"]!.GetValue<string>();
                // only fast-forwards: the new commit's parent must be the current head
                if (this.Commits[sha].Parent != refs[name])
                    return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = "Update is not a fast forward" });
                refs[name] = sha;
                return Json(HttpStatusCode.OK, RefJson(name, sha));
            }
            case ["git", "refs", "heads", .. var b] when method == "DELETE":
                refs.Remove(String.Join('/', b));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            case ["git", "commits", var sha] when method == "GET":
            {
                var c = this.Commits[sha];
                return Json(HttpStatusCode.OK, new JsonObject { ["sha"] = sha, ["tree"] = new JsonObject { ["sha"] = c.Tree }, ["committer"] = new JsonObject { ["date"] = c.Date.ToString("O") }, ["message"] = c.Message });
            }
            case ["git", "commits"] when method == "POST":
            {
                var sha = this.NewSha();
                this.Commits[sha] = new Commit(body!["tree"]!.GetValue<string>(), body["parents"]![0]!.GetValue<string>(), body["message"]!.GetValue<string>(), DateTime.UtcNow);
                return Json(HttpStatusCode.Created, new JsonObject { ["sha"] = sha, ["tree"] = new JsonObject { ["sha"] = this.Commits[sha].Tree } });
            }
            case ["git", "trees", var sha] when method == "GET":
                return Json(HttpStatusCode.OK, this.TreeJson(sha));
            case ["git", "trees"] when method == "POST":
            {
                var files = new Dictionary<string, (string Mode, string Sha)>(this.Trees[body!["base_tree"]!.GetValue<string>()]);
                foreach (var entry in body["tree"]!.AsArray())
                {
                    var p = entry!["path"]!.GetValue<string>();
                    var s = entry["sha"]?.GetValue<string>();
                    if (s == null)
                    {
                        if (!files.Remove(p))
                            return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = $"{p} not in tree" });
                    }
                    else
                    {
                        files[p] = (entry["mode"]!.GetValue<string>(), s);
                    }
                }
                return Json(HttpStatusCode.Created, this.TreeJson(this.NewTree(files)));
            }
            case ["git", "blobs"] when method == "POST":
            {
                var sha = this.AddBlob(Convert.FromBase64String(body!["content"]!.GetValue<string>()));
                return Json(HttpStatusCode.Created, new JsonObject { ["sha"] = sha });
            }
            case ["git", "blobs", var sha]:
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(this.Blobs[sha]) };
        }
        return NotFound();
    }

    List<Release> ReleasesOf(string repo) => this.Releases.TryGetValue(repo, out var list) ? list : this.Releases[repo] = [];

    JsonObject ReleaseJson(string repo, Release r) => new()
    {
        ["id"] = r.Id,
        ["tag_name"] = r.Tag,
        ["name"] = r.Tag,
        ["draft"] = r.Draft,
        ["prerelease"] = false,
        ["created_at"] = "2026-02-03T04:05:06Z",
        ["upload_url"] = $"https://uploads.github.com/repos/{repo}/releases/{r.Id}/assets{{?name,label}}",
        ["assets"] = new JsonArray(r.Assets.Select(x => (JsonNode)AssetJson(x.Key, x.Value)).ToArray())
    };

    static JsonObject AssetJson(string name, (long Id, byte[] Bytes) a) => new() { ["id"] = a.Id, ["name"] = name, ["size"] = a.Bytes.Length, ["updated_at"] = "2026-02-03T04:05:06Z" };

    async Task<HttpResponseMessage> Upload(HttpRequestMessage request, CancellationToken ct)
    {
        // https://uploads.github.com/repos/o/r/releases/{id}/assets?name=x
        var seg = request.RequestUri!.AbsolutePath.Trim('/').Split('/');
        var release = this.ReleasesOf($"{seg[1]}/{seg[2]}").Single(x => x.Id == Int64.Parse(seg[4]));
        var name = Uri.UnescapeDataString(request.RequestUri.Query["?name=".Length..]);
        if (release.Assets.ContainsKey(name))
            return Json(HttpStatusCode.UnprocessableEntity, new JsonObject { ["message"] = "already_exists" });
        var asset = (++this.nextId, await request.Content!.ReadAsByteArrayAsync(ct));
        release.Assets[name] = asset;
        return Json(HttpStatusCode.Created, AssetJson(name, asset));
    }

    JsonArray ReposOf(string owner) => new(this.Refs.Keys
        .Where(x => x.StartsWith(owner + "/", StringComparison.OrdinalIgnoreCase))
        .Select(x => (JsonNode)this.RepoJson(x))
        .ToArray());

    JsonObject RepoJson(string fullName) => new()
    {
        ["name"] = fullName.Split('/')[1],
        ["full_name"] = fullName,
        ["owner"] = new JsonObject { ["login"] = fullName.Split('/')[0] },
        ["private"] = false,
        ["archived"] = false,
        ["fork"] = false,
        ["default_branch"] = this.DefaultBranch[fullName],
        ["pushed_at"] = "2026-01-02T03:04:05Z"
    };

    static JsonObject RefJson(string name, string sha) => new() { ["ref"] = "refs/heads/" + name, ["object"] = new JsonObject { ["sha"] = sha, ["type"] = "commit" } };

    /// <summary>A flat tree as the recursive API returns it: the files plus every folder above them.</summary>
    JsonObject TreeJson(string sha)
    {
        var files = this.Trees[sha];
        var dirs = files.Keys
            .SelectMany(p => Enumerable.Range(1, p.Count(c => c == '/')).Select(n => String.Join('/', p.Split('/').Take(n))))
            .Distinct();
        var entries = dirs.Select(d => (JsonNode)new JsonObject { ["path"] = d, ["mode"] = "040000", ["type"] = "tree", ["sha"] = "t" + d })
            .Concat(files.Select(f => (JsonNode)new JsonObject { ["path"] = f.Key, ["mode"] = f.Value.Mode, ["type"] = "blob", ["sha"] = f.Value.Sha, ["size"] = this.Blobs[f.Value.Sha].Length }))
            .ToArray();
        return new JsonObject { ["sha"] = sha, ["tree"] = new JsonArray(entries), ["truncated"] = false };
    }

    static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, new JsonObject { ["message"] = "Not Found" });

    static HttpResponseMessage Json(HttpStatusCode status, JsonNode node) => new(status)
    {
        Content = new StringContent(node.ToJsonString(new JsonSerializerOptions()), Encoding.UTF8, "application/json")
    };
}
