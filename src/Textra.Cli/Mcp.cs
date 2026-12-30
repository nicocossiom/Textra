using System.Text.Json;
using System.Text.Json.Nodes;
using Textra.Engine;

/// <summary>MCP server over standard input and output: one JSON-RPC message per line.</summary>
static class Mcp
{
    private static readonly (string Name, string Description, (string Name, string Description)[] Parameters)[] Tools =
    [
        ("list_manuals", "Lists the manuals of the project.", []),
        ("list_topics", "Lists the topics of a manual, in reading order: path and title, separated by a tab.",
            [("manual", "Name of the manual (a folder under manuals/).")]),
        ("read_topic", "Returns the whole Markdown of a topic, header included.",
            [("manual", "Name of the manual."), ("topic", "Path of the topic, as list_topics gives it.")]),
        ("write_topic", "Replaces the Markdown of an existing topic, header included, and returns the problems the topic has after the change.",
            [("manual", "Name of the manual."), ("topic", "Path of the topic, as list_topics gives it."), ("text", "The whole new Markdown of the topic.")]),
        ("new_topic", "Creates a topic at the end of a parent topic and returns its path.",
            [("manual", "Name of the manual."), ("parent", "Path of the parent topic; empty to create a chapter at the root."), ("title", "Title of the new topic.")]),
        ("check", "Lists the problems of a manual: links, figures, images, variables, style.",
            [("manual", "Name of the manual.")]),
        ("build", "Generates the HTML help and the PDF of a manual and returns their paths.",
            [("manual", "Name of the manual.")]),
    ];

    /// <summary>
    /// Serves the project that holds <paramref name="folder"/>, if any: started by a plugin, the assistant may be working
    /// anywhere, so the server always starts and each tool also takes the project folder.
    /// </summary>
    public static void Serve(string folder)
    {
        var start = Project.Search(folder);
        // the app shows the assistants connected: this process says so in a file while it runs
        var pid = Environment.ProcessId;
        var session = new McpSession(pid, "", "", start, DateTimeOffset.Now);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => McpSessions.Remove(pid);
        try { Loop(); }
        finally { McpSessions.Remove(pid); }

        void Loop()
        {
        while (Console.ReadLine() is { } line)
        {
            if (JsonNode.Parse(line) is not JsonObject request || request["id"] is not { } id) continue; // notifications get no answer
            var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone() };
            var method = (string?)request["method"];
            if (method == "initialize")
            {
                session = session with
                {
                    Client = (string?)request["params"]?["clientInfo"]?["name"] ?? "",
                    ClientVersion = (string?)request["params"]?["clientInfo"]?["version"] ?? "",
                };
                McpSessions.Save(session);
            }
            if (method == "initialize")
                response["result"] = new JsonObject
                {
                    ["protocolVersion"] = request["params"]?["protocolVersion"]?.DeepClone() ?? "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "textra", ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3) ?? "0.0.0" },
                    ["instructions"] = start != null
                        ? $"Textra project at {start}."
                        : "No Textra project in the folder the server started in: pass 'project', the folder with project.yml, to each tool.",
                };
            else if (method == "ping") response["result"] = new JsonObject();
            else if (method == "tools/list")
                response["result"] = new JsonObject { ["tools"] = new JsonArray(Tools.Select(Describe).ToArray()) };
            else if (method == "tools/call")
            {
                string text;
                var error = false;
                session = session with
                {
                    LastTool = (string?)request["params"]?["name"],
                    LastCall = DateTimeOffset.Now,
                    Project = (string?)(request["params"]?["arguments"] as JsonObject)?["project"] is { Length: > 0 } p ? Project.Search(p) ?? session.Project : session.Project,
                };
                McpSessions.Save(session);
                try { text = Call(start, (string)request["params"]!["name"]!, request["params"]!["arguments"] as JsonObject ?? []); }
                catch (Exception e) { text = e.Message; error = true; }
                response["result"] = new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                    ["isError"] = error,
                };
            }
            else response["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Unknown method" };
            Console.WriteLine(response.ToJsonString());
        }
        }
    }

    private static JsonNode Describe((string Name, string Description, (string Name, string Description)[] Parameters) t) => new JsonObject
    {
        ["name"] = t.Name,
        ["description"] = t.Description,
        ["inputSchema"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject(t.Parameters.Append(ProjectParameter).Select(p => KeyValuePair.Create(p.Name,
                (JsonNode?)new JsonObject { ["type"] = "string", ["description"] = p.Description }))),
            ["required"] = new JsonArray(t.Parameters.Where(p => p.Name is not ("parent" or "project")).Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray()),
        },
    };

    private static readonly (string Name, string Description) ProjectParameter =
        ("project", "Folder of the project (the one with project.yml, or one inside it). Optional when the server started in the project.");

    private static readonly Dictionary<string, Project> Opened = new(StringComparer.OrdinalIgnoreCase);

    private static string Call(string? start, string name, JsonObject a)
    {
        string Arg(string key) => (string?)a[key] ?? throw new ArgumentException($"Missing '{key}'.");
        var root = (string?)a["project"] is { Length: > 0 } given
            ? Project.Search(given) ?? throw new ArgumentException($"No project.yml in {given} or above it.")
            : start ?? throw new ArgumentException("No project here: pass 'project', the folder with project.yml.");
        if (!Opened.TryGetValue(root, out var project)) Opened[root] = project = Project.Open(root);
        if (name == "list_manuals") return string.Join('\n', project.ManualNames());

        // only manuals and topics that exist: that way no path leaves the project
        var manual = Arg("manual");
        if (!project.ManualNames().Contains(manual)) throw new ArgumentException($"There is no manual '{manual}'.");
        var m = project.Load(manual);
        Topic Existing(string path) => m.Topic(path) ?? throw new ArgumentException($"There is no topic '{path}'.");
        switch (name)
        {
            case "list_topics": return string.Join('\n', m.Topics.Select(t => $"{t.RelativePath}\t{t.Title}"));
            case "read_topic": return Text.Read(m.FilePath(Existing(Arg("topic")).RelativePath));
            case "write_topic":
                var target = Existing(Arg("topic")).RelativePath;
                Text.Write(m.FilePath(target), Arg("text"));
                return "Saved.\n" + Problems(project.Load(manual), target);
            case "new_topic":
                var parent = (string?)a["parent"];
                return Editing.NewTopic(m, string.IsNullOrEmpty(parent) ? null : Existing(parent).RelativePath, Arg("title"));
            case "check": return Problems(m, null);
            case "build": return Html.Build(m) + "\n" + Typst.Build(m);
            default: throw new ArgumentException($"Unknown tool: {name}");
        }
    }

    private static string Problems(Manual m, string? topic)
    {
        var list = m.Check().Where(p => topic == null || p.Topic == topic)
            .Select(p => $"{p.Severity} {p.Topic}:{p.Line + 1} {p.Message}").ToList();
        return list.Count == 0 ? "No problems." : string.Join('\n', list);
    }
}
