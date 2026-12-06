using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ShinyCommander.Core.Tests;

/// <summary>
/// Enough of GitLab's REST (v4) API, in memory, to drive <c>GitLabFileSystem</c>: one user, some groups (nested
/// ones too) and projects whose branches point at commits over flat file maps. The review side answers from
/// <see cref="Canned"/>. Requests are logged so tests can check queries, and every non-GET body is kept.
/// </summary>
sealed class FakeGitLab : HttpMessageHandler
{
    public const string Token = "glpat-test";
    public const string Login = "alice";

    public sealed record Commit(Dictionary<string, byte[]> Files, string? Parent, string Message, DateTime Date);

    public sealed class Project
    {
        public long Id;
        public required string FullPath;
        public string DefaultBranch = "main";
        /// <summary>branch -> commit id.</summary>
        public Dictionary<string, string> Branches = new();
    }

    public static readonly DateTime InitDate = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    public readonly Dictionary<string, Commit> Commits = new();
    public readonly Dictionary<string, Project> Projects = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Groups = ["acme", "acme/tools"];
    public readonly List<string> Log = [];
    /// <summary>Non-GET requests ("POST projects/acme/app/repository/commits") and their JSON bodies.</summary>
    public readonly List<(string Request, JsonNode? Body)> Sent = [];
    /// <summary>"GET merge_requests" -> its answer, for the review side (the path unescaped, no query).</summary>
    public readonly Dictionary<string, JsonNode> Canned = new();
    /// <summary>"GET projects/acme/app/jobs/7/trace" -> a plain text answer.</summary>
    public readonly Dictionary<string, string> Texts = new();

    /// <summary>Small, so listing a tree takes several pages.</summary>
    public int TreePageSize { get; set; } = 2;

    int next;
    long nextId = 100;
    string NewSha() => (++this.next).ToString("x40");

    public void AddProject(string fullPath, Dictionary<string, string> files, string branch = "main")
    {
        var commit = this.NewSha();
        this.Commits[commit] = new Commit(files.ToDictionary(x => x.Key, x => Encoding.UTF8.GetBytes(x.Value)), null, "init", InitDate);
        this.Projects[fullPath] = new Project { Id = ++this.nextId, FullPath = fullPath, DefaultBranch = branch, Branches = { [branch] = commit } };
    }

    public string? Read(string project, string branch, string path)
        => this.Commits[this.Projects[project].Branches[branch]].Files.TryGetValue(path, out var bytes) ? Encoding.UTF8.GetString(bytes) : null;

    public int CommitCount(string project, string branch)
    {
        var count = 0;
        for (string? c = this.Projects[project].Branches[branch]; c != null; c = this.Commits[c].Parent)
            count++;
        return count;
    }

    /// <summary>The bodies of every commit made through the commits API.</summary>
    public List<JsonNode> CommitBodies => this.Sent.Where(x => x.Request.EndsWith("/repository/commits", StringComparison.Ordinal)).Select(x => x.Body!).ToList();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var raw = uri.AbsolutePath.TrimStart('/');
        if (raw.StartsWith("api/v4/", StringComparison.Ordinal))
            raw = raw["api/v4/".Length..];
        // each raw segment unescaped on its own, so "acme%2Ftools%2Fcli" stays one segment
        var seg = raw.Split('/').Select(Uri.UnescapeDataString).ToArray();
        var method = request.Method.Method;
        var key = $"{method} {String.Join('/', seg)}";
        this.Log.Add($"{method} {raw}{uri.Query}");

        var token = request.Headers.TryGetValues("PRIVATE-TOKEN", out var values) ? values.FirstOrDefault() : null;
        if (token != Token)
            return Json(HttpStatusCode.Unauthorized, new JsonObject { ["message"] = "401 Unauthorized" });

        var body = request.Content == null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        if (method != "GET" && method != "HEAD")
            this.Sent.Add((key, body));

        if (this.Canned.TryGetValue(key, out var canned))
            return Json(HttpStatusCode.OK, canned.DeepClone());
        if (this.Texts.TryGetValue(key, out var text))
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(text) };

        var answer = this.Route(method, seg, uri, body);
        // the review side's actions (approve, merge, retry...) answer with an empty object
        return answer ?? (method is "GET" or "HEAD" ? NotFound() : Json(HttpStatusCode.Created, new JsonObject()));
    }

    HttpResponseMessage? Route(string method, string[] seg, Uri uri, JsonNode? body)
    {
        switch (seg)
        {
            case ["user"]:
                return Json(HttpStatusCode.OK, new JsonObject { ["id"] = 1, ["username"] = Login, ["name"] = "Alice" });
            case ["namespaces"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.Namespaces().Select(x => (JsonNode)x).ToArray()));
            case ["namespaces", var ns]:
                var found = this.Namespaces().FirstOrDefault(x => String.Equals(x["full_path"]!.GetValue<string>(), ns, StringComparison.OrdinalIgnoreCase));
                return found == null ? null : Json(HttpStatusCode.OK, found);
            case ["groups", var group, "projects"]:
                return this.Groups.Contains(group) ? Json(HttpStatusCode.OK, this.ProjectsIn(group)) : null;
            case ["users", var user, "projects"]:
                return user == Login ? Json(HttpStatusCode.OK, this.ProjectsIn(user)) : null;
            case ["projects"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(this.Projects.Values.DistinctBy(x => x.Id).Select(x => (JsonNode)this.ProjectJson(x)).ToArray()));
            case ["projects"] when method == "POST":
            {
                var nsId = body!["namespace_id"]!.GetValue<long>();
                var ns = this.Namespaces().Single(x => x["id"]!.GetValue<long>() == nsId)["full_path"]!.GetValue<string>();
                var full = $"{ns}/{body["path"]!.GetValue<string>()}";
                this.AddProject(full, new Dictionary<string, string> { ["README.md"] = "# " + body["name"]!.GetValue<string>() });
                return Json(HttpStatusCode.Created, this.ProjectJson(this.Projects[full]));
            }
            case ["projects", var id, .. var rest]:
                return this.Projects.TryGetValue(id, out var project) ? this.ProjectRoute(method, project, rest, uri, body) : null;
        }
        return null;
    }

    HttpResponseMessage? ProjectRoute(string method, Project project, string[] rest, Uri uri, JsonNode? body)
    {
        switch (rest)
        {
            case [] when method == "GET":
                return Json(HttpStatusCode.OK, this.ProjectJson(project));
            case [] when method == "PUT":
            {
                var ns = project.FullPath[..project.FullPath.LastIndexOf('/')];
                this.Projects.Remove(project.FullPath);
                project.FullPath = $"{ns}/{body!["path"]!.GetValue<string>()}";
                this.Projects[project.FullPath] = project;
                return Json(HttpStatusCode.OK, this.ProjectJson(project));
            }
            case ["repository", "branches"] when method == "GET":
                return Json(HttpStatusCode.OK, new JsonArray(project.Branches.Select(x => (JsonNode)this.BranchJson(project, x.Key)).ToArray()));
            case ["repository", "branches"] when method == "POST":
            {
                var name = Query(uri, "branch")!;
                if (project.Branches.ContainsKey(name))
                    return Json(HttpStatusCode.BadRequest, new JsonObject { ["message"] = "Branch already exists" });
                project.Branches[name] = this.Resolve(project, Query(uri, "ref")!)!;
                return Json(HttpStatusCode.Created, this.BranchJson(project, name));
            }
            case ["repository", "branches", var b] when method == "GET":
                return project.Branches.ContainsKey(b) ? Json(HttpStatusCode.OK, this.BranchJson(project, b)) : null;
            case ["repository", "branches", var b] when method == "DELETE":
                return project.Branches.Remove(b) ? new HttpResponseMessage(HttpStatusCode.NoContent) : null;
            case ["repository", "tree"]:
                return this.Tree(project, uri);
            case ["repository", "files", var file] when method == "HEAD":
            {
                var commit = this.Resolve(project, Query(uri, "ref") ?? String.Empty);
                if (commit == null || !this.Commits[commit].Files.TryGetValue(file, out var bytes))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                response.Headers.TryAddWithoutValidation("X-Gitlab-Size", bytes.Length.ToString());
                return response;
            }
            case ["repository", "files", var file, "raw"]:
            {
                var commit = this.Resolve(project, Query(uri, "ref") ?? String.Empty);
                return commit != null && this.Commits[commit].Files.TryGetValue(file, out var bytes)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                    : null;
            }
            case ["repository", "commits"] when method == "POST":
                return this.MakeCommit(project, body!);
        }
        return null;
    }

    /// <summary>A branch name or a commit id, as the API's "ref" takes either.</summary>
    string? Resolve(Project project, string reference)
        => project.Branches.TryGetValue(reference, out var commit) ? commit : this.Commits.ContainsKey(reference) ? reference : null;

    HttpResponseMessage MakeCommit(Project project, JsonNode body)
    {
        var branch = body["branch"]!.GetValue<string>();
        if (!project.Branches.TryGetValue(branch, out var head))
            return Json(HttpStatusCode.BadRequest, new JsonObject { ["message"] = "You can only create or edit files when you are on a branch" });

        var files = new Dictionary<string, byte[]>(this.Commits[head].Files);
        foreach (var action in body["actions"]!.AsArray())
        {
            var kind = action!["action"]!.GetValue<string>();
            var path = action["file_path"]!.GetValue<string>();
            var content = action["content"]?.GetValue<string>();
            var bytes = content == null ? null : action["encoding"]?.GetValue<string>() == "base64" ? Convert.FromBase64String(content) : Encoding.UTF8.GetBytes(content);
            var error = kind switch
            {
                "create" when files.ContainsKey(path) => "A file with this name already exists",
                "update" or "delete" when !files.ContainsKey(path) => "A file with this name doesn't exist",
                "move" when files.ContainsKey(path) || !files.ContainsKey(action["previous_path"]!.GetValue<string>()) => "Can't move there",
                _ => null
            };
            if (error != null)
                return Json(HttpStatusCode.BadRequest, new JsonObject { ["message"] = error });

            switch (kind)
            {
                case "create" or "update":
                    files[path] = bytes ?? [];
                    break;
                case "delete":
                    files.Remove(path);
                    break;
                case "move":
                    var from = action["previous_path"]!.GetValue<string>();
                    files[path] = bytes ?? files[from];
                    files.Remove(from);
                    break;
            }
        }

        var sha = this.NewSha();
        this.Commits[sha] = new Commit(files, head, body["commit_message"]!.GetValue<string>(), DateTime.UtcNow);
        project.Branches[branch] = sha;
        return Json(HttpStatusCode.Created, new JsonObject { ["id"] = sha });
    }

    /// <summary>The recursive tree, a page at a time with X-Next-Page (the offset style - keyset is ignored).</summary>
    HttpResponseMessage? Tree(Project project, Uri uri)
    {
        var commit = this.Resolve(project, Query(uri, "ref") ?? String.Empty);
        if (commit == null)
            return null;

        var files = this.Commits[commit].Files.Keys;
        var dirs = files
            .SelectMany(p => Enumerable.Range(1, p.Count(c => c == '/')).Select(n => String.Join('/', p.Split('/').Take(n))))
            .Distinct();
        var entries = dirs.Select(d => Entry(d, "tree", "040000"))
            .Concat(files.Select(f => Entry(f, "blob", "100644")))
            .ToList();

        var page = Int32.TryParse(Query(uri, "page"), out var p) ? p : 1;
        var slice = entries.Skip((page - 1) * this.TreePageSize).Take(this.TreePageSize).ToArray();
        var response = Json(HttpStatusCode.OK, new JsonArray(slice));
        var more = page * this.TreePageSize < entries.Count;
        response.Headers.TryAddWithoutValidation("X-Next-Page", more ? (page + 1).ToString() : String.Empty);
        return response;
    }

    static JsonNode Entry(string path, string type, string mode) => new JsonObject
    {
        ["id"] = "x" + path.GetHashCode().ToString("x"),
        ["name"] = path[(path.LastIndexOf('/') + 1)..],
        ["type"] = type,
        ["path"] = path,
        ["mode"] = mode
    };

    List<JsonObject> Namespaces()
    {
        var list = new List<JsonObject> { new() { ["id"] = 1L, ["name"] = Login, ["path"] = Login, ["kind"] = "user", ["full_path"] = Login } };
        list.AddRange(this.Groups.Select((g, i) => new JsonObject { ["id"] = 10L + i, ["name"] = g, ["path"] = g.Split('/')[^1], ["kind"] = "group", ["full_path"] = g }));
        return list;
    }

    JsonArray ProjectsIn(string ns) => new(this.Projects.Values
        .Where(x => String.Equals(x.FullPath[..x.FullPath.LastIndexOf('/')], ns, StringComparison.OrdinalIgnoreCase))
        .Select(x => (JsonNode)this.ProjectJson(x))
        .ToArray());

    JsonObject ProjectJson(Project p) => new()
    {
        ["id"] = p.Id,
        ["name"] = p.FullPath.Split('/')[^1],
        ["path"] = p.FullPath.Split('/')[^1],
        ["path_with_namespace"] = p.FullPath,
        ["default_branch"] = p.DefaultBranch,
        ["last_activity_at"] = "2026-01-02T03:04:05.000Z",
        ["web_url"] = "https://gitlab.com/" + p.FullPath
    };

    JsonObject BranchJson(Project p, string name) => new()
    {
        ["name"] = name,
        ["default"] = name == p.DefaultBranch,
        ["protected"] = false,
        ["commit"] = new JsonObject { ["id"] = p.Branches[name], ["committed_date"] = this.Commits[p.Branches[name]].Date.ToString("O") }
    };

    static string? Query(Uri uri, string name) => uri.Query.TrimStart('?')
        .Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x.Split('=', 2))
        .Where(x => x[0] == name)
        .Select(x => Uri.UnescapeDataString(x.Length > 1 ? x[1] : String.Empty))
        .LastOrDefault();

    static HttpResponseMessage NotFound() => Json(HttpStatusCode.NotFound, new JsonObject { ["message"] = "404 Not Found" });

    static HttpResponseMessage Json(HttpStatusCode status, JsonNode node) => new(status)
    {
        Content = new StringContent(node.ToJsonString(new JsonSerializerOptions()), Encoding.UTF8, "application/json")
    };
}
