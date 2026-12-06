using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// Enough of the Azure DevOps REST API, in memory, to drive <c>AzureDevOpsFileSystem</c> and <c>AzureDevOpsForge</c>:
/// one organisation ("contoso") with projects and git repositories whose branches point at commits holding flat file
/// maps. Pull requests, work items and builds are canned JSON. Requests are logged so tests can count pushes.
/// </summary>
sealed class FakeAzureDevOps : HttpMessageHandler
{
    public const string Org = "contoso";
    public const string Token = "pat_test";
    /// <summary>A token the server answers with 203 and its HTML sign-in page.</summary>
    public const string SignInPageToken = "expired";
    public const string UserId = "user-1";
    public const string Account = "me@contoso.com";
    public const string ZeroId = "0000000000000000000000000000000000000000";

    public sealed record Commit(Dictionary<string, byte[]> Files, string? Parent, string Comment, DateTime Date);

    public sealed class Repo
    {
        public required string Id;
        public required string Name;
        public required string Project;
        public string? DefaultBranch;
        /// <summary>branch -> commit id.</summary>
        public Dictionary<string, string> Refs = new();
    }

    public readonly Dictionary<string, string> Projects = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<Repo> Repos = [];
    public readonly Dictionary<string, Commit> Commits = new();
    public readonly Dictionary<string, byte[]> Blobs = new();
    public readonly List<string> Log = [];
    /// <summary>Requests without an api-version.</summary>
    public readonly List<string> Unversioned = [];
    public readonly List<JsonNode> Pushes = [];
    /// <summary>Every request with a body: "METHOD path" and the body.</summary>
    public readonly List<(string Request, string? MediaType, JsonNode? Body)> Sent = [];

    public readonly List<JsonObject> PullRequests = [];
    public readonly Dictionary<int, JsonArray> Threads = new();
    public readonly Dictionary<int, JsonArray> IterationChanges = new();
    public readonly Dictionary<int, JsonArray> Statuses = new();
    public readonly Dictionary<int, JsonObject> WorkItems = new();
    public readonly Dictionary<int, JsonArray> WorkItemComments = new();
    public readonly List<string> Wiql = [];
    public readonly List<JsonObject> Builds = [];

    /// <summary>Runs (once) just before the next push lands, as if someone else pushed first.</summary>
    public Action? BeforePush { get; set; }

    int next;
    public string NewId() => (++this.next).ToString("x40");

    public void AddProject(string name) => this.Projects[name] = "p-" + name.Replace(' ', '-').ToLowerInvariant();

    public Repo AddRepo(string project, string name, Dictionary<string, string> files, string branch = "main")
    {
        if (!this.Projects.ContainsKey(project))
            this.AddProject(project);
        var commit = this.NewId();
        this.Commits[commit] = new Commit(files.ToDictionary(x => x.Key, x => Encoding.UTF8.GetBytes(x.Value)), null, "init", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var repo = new Repo { Id = "r-" + name, Name = name, Project = project, DefaultBranch = "refs/heads/" + branch };
        repo.Refs[branch] = commit;
        this.Repos.Add(repo);
        return repo;
    }

    public Repo RepoNamed(string project, string name) => this.Repos.Single(x => x.Project.Equals(project, StringComparison.OrdinalIgnoreCase) && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A file's text at a branch head, or null.</summary>
    public string? Read(string project, string repo, string branch, string path)
    {
        var files = this.Commits[this.RepoNamed(project, repo).Refs[branch]].Files;
        return files.TryGetValue(path, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;
    }

    public int CommitCount(string project, string repo, string branch)
    {
        var count = 0;
        for (string? c = this.RepoNamed(project, repo).Refs[branch]; c != null; c = this.Commits[c].Parent)
            count++;
        return count;
    }

    static string BlobId(byte[] bytes) => Convert.ToHexString(SHA1.HashData(bytes)).ToLowerInvariant();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var method = request.Method.Method;
        this.Log.Add($"{method} {uri.AbsolutePath}{uri.Query}");
        var query = HttpUtility.ParseQueryString(uri.Query);
        if (query["api-version"] == null)
            this.Unversioned.Add(uri.PathAndQuery);

        var auth = request.Headers.Authorization;
        var token = auth?.Scheme == "Basic" ? Encoding.UTF8.GetString(Convert.FromBase64String(auth.Parameter!)).TrimStart(':') : null;
        if (token == SignInPageToken)
            return new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation) { Content = new StringContent("<html><body>Sign in</body></html>", Encoding.UTF8, "text/html") };
        if (token != Token)
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);

        var text = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
        var body = String.IsNullOrEmpty(text) ? null : JsonNode.Parse(text);
        var all = uri.AbsolutePath.Trim('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (all.Length == 0 || all[0] != Org)
            return NotFound("no such organisation");
        var seg = all[1..];
        var low = seg.Select(x => x.ToLowerInvariant()).ToArray();
        if (body != null)
            this.Sent.Add(($"{method} {String.Join('/', seg)}", request.Content!.Headers.ContentType?.MediaType, body));

        switch (low)
        {
            case ["_apis", "connectiondata"]:
                return Json(HttpStatusCode.OK, new JsonObject
                {
                    ["authenticatedUser"] = new JsonObject
                    {
                        ["id"] = UserId,
                        ["providerDisplayName"] = "Me Myself",
                        ["properties"] = new JsonObject { ["Account"] = new JsonObject { ["$type"] = "System.String", ["$value"] = Account } }
                    }
                });
            case ["_apis", "projects"]:
                return List(this.Projects.Select(x => (JsonNode)ProjectJson(x.Key, x.Value)));
            case ["_apis", "projects", _]:
                return this.Projects.TryGetValue(seg[2], out var pid) ? Json(HttpStatusCode.OK, ProjectJson(this.Projects.Keys.First(x => x.Equals(seg[2], StringComparison.OrdinalIgnoreCase)), pid)) : NotFound("TF200016: project not found");
            case ["_apis", "git", "pullrequests"]:
                return this.PullList(query, null, null);
            case ["_apis", "wit", "wiql"] when method == "POST":
            case [_, "_apis", "wit", "wiql"] when method == "POST":
                return this.RunWiql(body!["query"]!.GetValue<string>());
            case ["_apis", "wit", "workitems"]:
            {
                var ids = query["ids"]!.Split(',').Select(Int32.Parse);
                // the batch answers in its own order (reversed here) - the client has to put it back
                return List(ids.Reverse().Where(this.WorkItems.ContainsKey).Select(x => (JsonNode)this.WorkItemJson(x)));
            }
            case ["_apis", "wit", "workitems", var id] when method == "GET":
                return Json(HttpStatusCode.OK, this.WorkItemJson(Int32.Parse(id)));
            case ["_apis", "wit", "workitems", var id] when method == "PATCH":
            {
                foreach (var op in body!.AsArray())
                    this.WorkItems[Int32.Parse(id)][op!["path"]!.GetValue<string>()["/fields/".Length..]] = op["value"]!.GetValue<string>();
                return Json(HttpStatusCode.OK, this.WorkItemJson(Int32.Parse(id)));
            }
            case [_, "_apis", "wit", "workitems", var id, "comments"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonObject { ["comments"] = this.WorkItemComments.TryGetValue(Int32.Parse(id), out var c) ? c.DeepClone() : new JsonArray() });
            case [_, "_apis", "wit", "workitems", _, "comments"] when method == "POST":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 1 });
            case ["_apis", "git", "repositories"] when method == "GET":
                return List(this.Repos.Select(x => (JsonNode)this.RepoJson(x)));
            case [_, "_apis", "git", "repositories"] when method == "GET":
                return this.Projects.ContainsKey(seg[0])
                    ? List(this.Repos.Where(x => x.Project.Equals(seg[0], StringComparison.OrdinalIgnoreCase)).Select(x => (JsonNode)this.RepoJson(x)))
                    : NotFound("TF200016: project not found");
            case [_, "_apis", "git", "repositories"] when method == "POST":
            {
                var name = body!["name"]!.GetValue<string>();
                if (body["project"]?["id"]?.GetValue<string>() != this.Projects[seg[0]])
                    return Json(HttpStatusCode.BadRequest, Error("project id missing"));
                var repo = new Repo { Id = "r-" + name, Name = name, Project = this.Projects.Keys.First(x => x.Equals(seg[0], StringComparison.OrdinalIgnoreCase)) };
                this.Repos.Add(repo);
                return Json(HttpStatusCode.Created, this.RepoJson(repo));
            }
            case [_, "_apis", "git", "pullrequests"]:
                return this.PullList(query, seg[0], null);
            case [_, "_apis", "git", "repositories", _, ..]:
                return this.RepoRoute(method, seg[0], seg[4], low[5..], seg[5..], query, body);
            case [_, "_apis", "build", "builds"] when method == "GET":
                return List(this.Builds.Where(x => x["repository"]!["id"]!.GetValue<string>() == query["repositoryId"] && query["repositoryType"] == "TfsGit").Select(x => x.DeepClone()));
            case [_, "_apis", "build", "builds"] when method == "POST":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 999 });
            case [_, "_apis", "build", "builds", var id] when method == "GET":
                return Json(HttpStatusCode.OK, this.Builds.Single(x => x["id"]!.GetValue<int>() == Int32.Parse(id)).DeepClone());
            case [_, "_apis", "build", "builds", _] when method == "PATCH":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 1 });
            case [_, "_apis", "build", "builds", _, "logs"] when query["$format"] == "zip":
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("PK\u0003\u0004"u8.ToArray()) { Headers = { ContentType = new("application/zip") } } };
        }
        return NotFound("no route");
    }

    HttpResponseMessage RepoRoute(string method, string project, string repoName, string[] rest, string[] raw, System.Collections.Specialized.NameValueCollection query, JsonNode? body)
    {
        var repo = this.Repos.FirstOrDefault(x => x.Project.Equals(project, StringComparison.OrdinalIgnoreCase)
            && (x.Name.Equals(repoName, StringComparison.OrdinalIgnoreCase) || x.Id == repoName));
        if (repo == null)
            return NotFound("TF401019: repository not found");

        switch (rest)
        {
            case [] when method == "GET":
                return Json(HttpStatusCode.OK, this.RepoJson(repo));
            case [] when method == "PATCH":
                repo.Name = body!["name"]!.GetValue<string>();
                return Json(HttpStatusCode.OK, this.RepoJson(repo));
            case ["refs"] when method == "GET":
            {
                var filter = "refs/" + (query["filter"] ?? String.Empty);
                return List(repo.Refs
                    .Where(x => ("refs/heads/" + x.Key).StartsWith(filter, StringComparison.Ordinal))
                    .Select(x => (JsonNode)new JsonObject { ["name"] = "refs/heads/" + x.Key, ["objectId"] = x.Value }));
            }
            case ["refs"] when method == "POST":
            {
                var results = new JsonArray();
                foreach (var update in body!.AsArray())
                {
                    var name = update!["name"]!.GetValue<string>()["refs/heads/".Length..];
                    var old = update["oldObjectId"]!.GetValue<string>();
                    var now = update["newObjectId"]!.GetValue<string>();
                    var current = repo.Refs.TryGetValue(name, out var c) ? c : ZeroId;
                    var ok = current == old;
                    if (ok && now == ZeroId)
                        repo.Refs.Remove(name);
                    else if (ok)
                        repo.Refs[name] = now;
                    results.Add(new JsonObject { ["name"] = "refs/heads/" + name, ["success"] = ok, ["updateStatus"] = ok ? "succeeded" : "staleOldObjectId" });
                }
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = results, ["count"] = results.Count });
            }
            case ["commits", var id]:
                return this.Commits.TryGetValue(id, out var commit)
                    ? Json(HttpStatusCode.OK, new JsonObject { ["commitId"] = id, ["comment"] = commit.Comment, ["committer"] = new JsonObject { ["name"] = "x", ["date"] = commit.Date.ToString("O") } })
                    : NotFound("no commit");
            case ["items"] when query["scopePath"] != null:
                return this.ItemList(repo, query);
            case ["items"]:
            {
                var files = this.FilesAt(repo, query);
                if (files == null || query["$format"] != "octetStream")
                    return NotFound("bad version");
                var path = query["path"]!.TrimStart('/');
                return files.TryGetValue(path, out var bytes)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new("application/octet-stream") } } }
                    : NotFound("TF401174: item not found");
            }
            case ["blobs", var id]:
                return this.Blobs.TryGetValue(id, out var blob) ? Json(HttpStatusCode.OK, new JsonObject { ["objectId"] = id, ["size"] = blob.Length }) : NotFound("no blob");
            case ["pushes"] when method == "POST":
                return this.Push(repo, body!);
            case ["pullrequests"]:
                return this.PullList(query, repo.Project, repo.Name);
            case ["pullrequests", var id] when method == "GET":
                return Json(HttpStatusCode.OK, this.PullRequests.Single(x => x["pullRequestId"]!.GetValue<int>() == Int32.Parse(id)).DeepClone());
            case ["pullrequests", var id] when method == "PATCH":
            {
                var pull = this.PullRequests.Single(x => x["pullRequestId"]!.GetValue<int>() == Int32.Parse(id));
                pull["status"] = body!["status"]!.GetValue<string>();
                return Json(HttpStatusCode.OK, pull.DeepClone());
            }
            case ["pullrequests", var id, "threads"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = this.Threads.TryGetValue(Int32.Parse(id), out var t) ? t.DeepClone() : new JsonArray() });
            case ["pullrequests", _, "threads"] when method == "POST":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 1 });
            case ["pullrequests", _, "iterations"]:
                return List([new JsonObject { ["id"] = 1 }, new JsonObject { ["id"] = 2 }]);
            case ["pullrequests", var id, "iterations", "2", "changes"]:
                return Json(HttpStatusCode.OK, new JsonObject { ["changeEntries"] = this.IterationChanges.TryGetValue(Int32.Parse(id), out var ch) ? ch.DeepClone() : new JsonArray() });
            case ["pullrequests", var id, "statuses"]:
                return Json(HttpStatusCode.OK, new JsonObject { ["value"] = this.Statuses.TryGetValue(Int32.Parse(id), out var s) ? s.DeepClone() : new JsonArray() });
            case ["pullrequests", _, "reviewers", _] when method == "PUT":
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = raw[3], ["vote"] = body!["vote"]!.GetValue<int>() });
        }
        return NotFound("no repo route");
    }

    Dictionary<string, byte[]>? FilesAt(Repo repo, System.Collections.Specialized.NameValueCollection query)
    {
        var version = query["versionDescriptor.version"]!;
        var commit = query["versionDescriptor.versionType"] switch
        {
            "commit" => this.Commits.ContainsKey(version) ? version : null,
            "branch" => repo.Refs.TryGetValue(version, out var c) ? c : null,
            _ => null
        };
        return commit == null ? null : this.Commits[commit].Files;
    }

    /// <summary>A recursive listing as the API returns it: the root, every folder and every file, paths from "/".</summary>
    HttpResponseMessage ItemList(Repo repo, System.Collections.Specialized.NameValueCollection query)
    {
        var files = this.FilesAt(repo, query);
        if (files == null || query["recursionLevel"] != "Full")
            return NotFound("TF401175: version could not be resolved");
        var dirs = files.Keys
            .SelectMany(p => Enumerable.Range(1, p.Count(c => c == '/')).Select(n => String.Join('/', p.Split('/').Take(n))))
            .Distinct();
        var items = new List<JsonNode> { new JsonObject { ["objectId"] = "root", ["gitObjectType"] = "tree", ["path"] = "/", ["isFolder"] = true } };
        items.AddRange(dirs.Select(d => (JsonNode)new JsonObject { ["objectId"] = "t" + d, ["gitObjectType"] = "tree", ["path"] = "/" + d, ["isFolder"] = true }));
        foreach (var f in files)
        {
            var id = BlobId(f.Value);
            this.Blobs[id] = f.Value;
            items.Add(new JsonObject { ["objectId"] = id, ["gitObjectType"] = "blob", ["path"] = "/" + f.Key });
        }
        return List(items);
    }

    HttpResponseMessage Push(Repo repo, JsonNode body)
    {
        this.BeforePush?.Invoke();
        this.BeforePush = null;
        this.Pushes.Add(body.DeepClone());

        var update = body["refUpdates"]![0]!;
        var branch = update["name"]!.GetValue<string>()["refs/heads/".Length..];
        var old = update["oldObjectId"]!.GetValue<string>();
        var current = repo.Refs.TryGetValue(branch, out var c) ? c : ZeroId;
        if (current != old)
            return Json(HttpStatusCode.Conflict, Error($"TF401028: The reference 'refs/heads/{branch}' has already been updated by another client, so you cannot update it. Please try again.", "GitReferenceStaleException"));

        var commit = body["commits"]![0]!;
        var files = old == ZeroId ? new Dictionary<string, byte[]>() : new Dictionary<string, byte[]>(this.Commits[old].Files);
        foreach (var change in commit["changes"]!.AsArray())
        {
            var type = change!["changeType"]!.GetValue<string>();
            var path = change["item"]!["path"]!.GetValue<string>().TrimStart('/');
            var exists = files.ContainsKey(path);
            var bad = type switch
            {
                "add" => exists,
                "edit" or "delete" => !exists,
                "rename" => exists || !files.ContainsKey(change["sourceServerItem"]!.GetValue<string>().TrimStart('/')),
                _ => true
            };
            if (bad)
                return Json(HttpStatusCode.BadRequest, Error($"bad {type} of {path}"));

            if (type == "delete")
            {
                files.Remove(path);
            }
            else if (type == "rename")
            {
                var from = change["sourceServerItem"]!.GetValue<string>().TrimStart('/');
                files[path] = files[from];
                files.Remove(from);
            }
            else
            {
                var content = change["newContent"]!;
                if (content["contentType"]!.GetValue<string>() != "base64encoded")
                    return Json(HttpStatusCode.BadRequest, Error("expected base64"));
                files[path] = Convert.FromBase64String(content["content"]!.GetValue<string>());
            }
        }

        var id = this.NewId();
        this.Commits[id] = new Commit(files, old == ZeroId ? null : old, commit["comment"]!.GetValue<string>(), DateTime.UtcNow);
        repo.Refs[branch] = id;
        repo.DefaultBranch ??= "refs/heads/" + branch;
        return Json(HttpStatusCode.Created, new JsonObject { ["pushId"] = this.Pushes.Count });
    }

    HttpResponseMessage PullList(System.Collections.Specialized.NameValueCollection query, string? project, string? repo)
    {
        var reviewer = query["searchCriteria.reviewerId"];
        var creator = query["searchCriteria.creatorId"];
        var status = query["searchCriteria.status"];
        var found = this.PullRequests
            .Where(x => status == null || x["status"]!.GetValue<string>() == status)
            .Where(x => project == null || x["repository"]!["project"]!["name"]!.GetValue<string>().Equals(project, StringComparison.OrdinalIgnoreCase))
            .Where(x => repo == null || x["repository"]!["name"]!.GetValue<string>().Equals(repo, StringComparison.OrdinalIgnoreCase))
            .Where(x => creator == null || x["createdBy"]!["id"]!.GetValue<string>() == creator)
            .Where(x => reviewer == null || (x["reviewers"]?.AsArray() ?? []).Any(r => r!["id"]!.GetValue<string>() == reviewer))
            .Select(x => x.DeepClone());
        return List(found);
    }

    HttpResponseMessage RunWiql(string wiql)
    {
        this.Wiql.Add(wiql);
        // enough WIQL for the tests: "@Me" filters by assignee or creator, closed states drop out
        var ids = this.WorkItems
            .Where(x => !new[] { "Closed", "Done", "Removed", "Resolved" }.Contains(x.Value["System.State"]!.GetValue<string>()))
            .Where(x => !wiql.Contains("[System.AssignedTo] = @Me") || x.Value["System.AssignedTo"]?.GetValue<string>() == Account)
            .OrderByDescending(x => x.Value["System.ChangedDate"]!.GetValue<string>())
            .Select(x => (JsonNode)new JsonObject { ["id"] = x.Key });
        return Json(HttpStatusCode.OK, new JsonObject { ["workItems"] = new JsonArray(ids.ToArray()) });
    }

    JsonObject WorkItemJson(int id)
    {
        var fields = (JsonObject)this.WorkItems[id].DeepClone();
        fields["System.CreatedBy"] = new JsonObject { ["displayName"] = fields["System.CreatedBy"]!.GetValue<string>() };
        return new JsonObject { ["id"] = id, ["fields"] = fields };
    }

    static JsonObject ProjectJson(string name, string id) => new() { ["id"] = id, ["name"] = name, ["lastUpdateTime"] = "2026-01-02T03:04:05Z" };

    JsonObject RepoJson(Repo r)
    {
        var json = new JsonObject { ["id"] = r.Id, ["name"] = r.Name, ["project"] = new JsonObject { ["id"] = this.Projects[r.Project], ["name"] = r.Project } };
        if (r.DefaultBranch != null)
            json["defaultBranch"] = r.DefaultBranch;
        return json;
    }

    static JsonObject Error(string message, string typeKey = "InvalidArgumentValueException")
        => new() { ["$id"] = "1", ["message"] = message, ["typeKey"] = typeKey, ["errorCode"] = 0 };

    static HttpResponseMessage NotFound(string message) => Json(HttpStatusCode.NotFound, Error(message));

    static HttpResponseMessage List(IEnumerable<JsonNode?> items)
    {
        var array = new JsonArray(items.ToArray());
        return Json(HttpStatusCode.OK, new JsonObject { ["count"] = array.Count, ["value"] = array });
    }

    static HttpResponseMessage Json(HttpStatusCode status, JsonNode node) => new(status)
    {
        Content = new StringContent(node.ToJsonString(new JsonSerializerOptions()), Encoding.UTF8, "application/json")
    };
}
