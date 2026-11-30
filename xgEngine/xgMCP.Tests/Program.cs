// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using xg.mcp;

int passed = 0;
int failed = 0;

void Check(bool ok, string what)
{
    if (ok)
    {
        passed++;
        return;
    }
    failed++;
    Console.WriteLine($"FAILED: {what}");
}

string root = Path.Combine(Path.GetTempPath(), "xgMCP.Tests." + Environment.ProcessId);
Directory.CreateDirectory(root);
try
{
    TestArguments();
    TestPages();
    TestHost();
    TestApproval();
    TestConnections();
    TestScale();
    await TestHTTP();
    if (args is ["client", ..])
        await Client(args);
}
finally
{
    Directory.Delete(root, true);
}
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

JsonObject Schema() => MCPTool.Arguments(("text", "string", "t"), ("count", "integer", "c"), ("flag", "boolean", "f"));

MCPTool Tool(string name, CommandKind kind, Func<MCPArguments, JsonNode> run) => new(name, name, kind, Schema(), run);

MCPCaller Caller(string name, Permission[]? permissions = null) =>
    new MCPConnections(root, _ => { }).AddCaller(name, permissions ?? MCPProfiles.ReadOnly, out _);

void TestArguments()
{
    MCPArguments a = new(JsonNode.Parse("{\"text\":\" x \",\"count\":5,\"flag\":true}") as JsonObject, Schema());
    Check(a.Text("text") == "x" && a.Integer("count", 0) == 5 && a.Flag("flag") && a.Text("missing") is null, "arguments read");
    Check(new MCPArguments(JsonNode.Parse("{\"count\":500}") as JsonObject, Schema()).Range("count", 1, 0, 100) == 100, "range clamps");
    foreach (string bad in new[] { "{\"other\":1}", "{\"text\":1}", "{\"count\":1.5}", "{\"flag\":\"yes\"}", "{\"count\":1e300}" })
        Check(Throws(() => new MCPArguments(JsonNode.Parse(bad) as JsonObject, Schema())), "argument refused " + bad);
}

void TestPages()
{
    List<JsonNode> items = Enumerable.Range(0, 100).Select(i => (JsonNode)new JsonObject { ["i"] = i }).ToList();
    JsonObject first = MCPPage.Of("items", items, 0, 30);
    Check(first["items"]!.AsArray().Count == 30 && first["nextOffset"]!.GetValue<int>() == 30 && first["total"]!.GetValue<int>() == 100, "first page");
    Check(MCPPage.Of("items", items, 90, 30)["nextOffset"] is null, "last page");
    Check(MCPPage.Of("items", items, 500, 30)["items"]!.AsArray().Count == 0, "offset past the end");
    List<JsonNode> big = Enumerable.Range(0, 10).Select(_ => (JsonNode)JsonValue.Create(new string('x', 10000))!).ToList();
    Check(MCPPage.Of("items", big, 0, 10)["items"]!.AsArray().Count == 3, "page fits the character budget");
}

void TestHost()
{
    CommandHost host = new();
    List<string> order = new();
    host.Add(Tool("read", CommandKind.Read, a => { order.Add(a.Text("text") ?? ""); return new JsonObject { ["ok"] = true }; }));
    host.Add(Tool("edit", CommandKind.SceneEdit, _ => new JsonObject()));
    host.Add(Tool("throws", CommandKind.Read, _ => throw new InvalidOperationException("boom")));
    host.Add(Tool("refuses", CommandKind.Read, _ => throw new MCPException("no such actor")));
    host.Add(Tool("huge", CommandKind.Read, _ => JsonValue.Create(new string('x', CommandHost.MaxResult + 1))!));
    MCPCaller a = Caller("a");
    MCPCaller b = Caller("b");
    MCPTool read = host.Find("read")!;
    int started = 0;
    int finished = 0;
    host.Started += _ => started++;
    host.Finished += (_, _) => finished++;
    host.Finished += (_, _) => throw new Exception("handler");

    for (int i = 0; i < 3; i++)
        host.Submit(a, read, new JsonObject { ["text"] = "a" + i });
    for (int i = 0; i < 2; i++)
        host.Submit(b, read, new JsonObject { ["text"] = "b" + i });
    host.Update(1000);
    Check(string.Join(",", order) == "a0,b0,a1,b1,a2", "callers take turns: " + string.Join(",", order));
    Check(started == 5 && finished == 5, "activity events");

    CallResult Run(string tool)
    {
        MCPCall call = host.Submit(a, host.Find(tool)!, null);
        host.Update(1000);
        return call.Result.Result;
    }
    Check(Run("edit") is { IsError: true } denied && denied.Text.Contains("isn't allowed"), "Deny refuses");
    Check(Run("throws") is { IsError: true } t && t.Text.Contains("boom"), "exception becomes an error");
    Check(Run("refuses") is { IsError: true, Text: "no such actor" }, "tool error text");
    Check(Run("huge") is { IsError: true } h && h.Text.Contains("limit"), "oversized result refused");

    for (int i = 0; i < CommandHost.MaxQueuedPerCaller; i++)
        host.Submit(a, read, null);
    Check(Throws(() => host.Submit(a, read, null)), "caller's queue is full");
    MCPCall other = host.Submit(b, read, null);
    Check(host.Cancel(a, "stopped") == CommandHost.MaxQueuedPerCaller, "cancel by caller");
    host.Update(1000);
    Check(other.Result.Result is { IsError: false }, "the other caller's call still runs");

    List<MCPCaller> many = Enumerable.Range(0, 5).Select(i => Caller("m" + i)).ToList();
    int accepted = 0;
    foreach (MCPCaller caller in many)
        for (int i = 0; i < 16; i++)
            if (!Throws(() => host.Submit(caller, read, null)))
                accepted++;
    Check(accepted == CommandHost.MaxQueued, "total queue limit: " + accepted);
}

bool Throws(Action action)
{
    try
    {
        action();
        return false;
    }
    catch (MCPException)
    {
        return true;
    }
}

void TestApproval()
{
    CommandHost host = new();
    int runs = 0;
    host.Add(Tool("edit", CommandKind.SceneEdit, _ => { runs++; return new JsonObject(); }));
    MCPTool edit = host.Find("edit")!;
    MCPCaller caller = Caller("ask", MCPProfiles.BuiltIn(MCPProfiles.Default));
    MCPCall call = host.Submit(caller, edit, null);
    host.Update(1000);
    Check(call.Result.Result is { IsError: true } && runs == 0, "Ask without an approver denies");

    MCPCall? asked = null;
    host.Approver = c => asked = c;
    call = host.Submit(caller, edit, null);
    host.Update(1000);
    Check(asked == call && call.State == CallState.WaitingForApproval && runs == 0, "Ask waits");
    Check(host.Answer(call.Id, true) && !host.Answer(call.Id, true), "one answer only");
    host.Update(1000);
    Check(call.Result.Result is { IsError: false } && runs == 1, "approved call runs");

    call = host.Submit(caller, edit, null);
    host.Update(1000);
    host.Answer(call.Id, false);
    Check(call.Result.Result is { IsError: true } && runs == 1, "denied call doesn't run");

    call = host.Submit(caller, edit, null);
    host.Update(1000);
    host.Policy = new DenyAll();
    host.Answer(call.Id, true);
    host.Update(1000);
    Check(call.Result.Result is { IsError: true } && runs == 1, "the policy is checked again after approval");
    host.Policy = new ConnectionPolicy();

    host.ApprovalTimeout = TimeSpan.Zero;
    call = host.Submit(caller, edit, null);
    host.Update(1000);
    host.Update(1000);
    Check(call.Result.IsCompleted && call.Result.Result.IsError && runs == 1, "approval times out as a denial");

    host.ApprovalTimeout = TimeSpan.FromMinutes(5);
    call = host.Submit(caller, edit, null);
    host.Update(1000);
    MCPCall queued = host.Submit(caller, edit, null);
    host.Abandon(queued);
    host.Update(1000);
    Check(queued.State == CallState.Canceled && call.State == CallState.WaitingForApproval, "abandoned call doesn't run");
    Check(host.Abandon(call) && call.State == CallState.WaitingForApproval, "a call waiting for approval stays as a job");
    Check(host.Job(caller, call.Id) == call && host.Job(Caller("other"), call.Id) is null, "jobs belong to their caller");
    host.Answer(call.Id, true);
    Check(host.Abandon(call), "an approved call isn't dropped");
    host.Update(1000);
    Check(host.Job(caller, call.Id) is { State: CallState.Done } && runs == 2 && CommandHost.OutcomeOf(call) is { IsError: false }, "a job keeps its result");
    call = host.Submit(caller, edit, null);
    host.Update(1000);
    Check(host.Withdraw(call) && !host.Answer(call.Id, true) && call.State == CallState.Canceled, "a withdrawn call can't be approved");
    asked = null;
    MCPTool checkedTool = new("checked", "c", CommandKind.SceneEdit, Schema(), _ => { runs++; return new JsonObject(); }) { Preview = a => a.Text("text") ?? throw new MCPException("no text") };
    host.Add(checkedTool);
    call = host.Submit(caller, checkedTool, null);
    host.Update(1000);
    Check(asked is null && call.Result.Result is { IsError: true, Text: "no text" }, "an impossible call isn't asked about");
    call = host.Submit(caller, checkedTool, new JsonObject { ["nope"] = 1 });
    host.Update(1000);
    Check(asked is null && call.Result.Result.IsError, "a malformed call isn't asked about");
    call = host.Submit(caller, checkedTool, new JsonObject { ["text"] = "Do it" });
    host.Update(1000);
    Check(asked == call && call.Summary == "Do it", "the approval shows the summary");
    for (int i = 0; i < CommandHost.MaxJobs + 10; i++)
    {
        MCPCall extra = host.Submit(caller, edit, null);
        host.Update(1000);
        host.Answer(extra.Id, false);
    }
    Check(host.Job(caller, call.Id) == call, "a waiting job outlives finished ones");
    host.Stop();
    Check(call.Result.Result.IsError && Throws(() => host.Submit(caller, edit, null)), "stop fails waiting calls");
}

void TestConnections()
{
    string dir = Path.Combine(root, "settings");
    Directory.CreateDirectory(dir);
    string file = Path.Combine(dir, MCPConnections.FileName);
    List<string> warnings = new();
    List<string> refused = new();
    MCPConnections connections = new(dir, warnings.Add);
    connections.Refused += c => refused.Add(c.Id);
    connections.Reload();
    Check(connections.Callers.Count == 0 && connections.Port == 0, "no file, no connections");

    string one = MCPConnections.NewToken();
    string two = MCPConnections.NewToken();
    JsonObject Connection(string id, string token, string? profile, bool auto = true) =>
        new() { ["id"] = id, ["name"] = "Name " + id, ["token"] = token, ["autoConnect"] = auto, ["profile"] = profile };
    DateTime stamp = DateTime.UtcNow.AddHours(-1);
    void Write(string text)
    {
        File.WriteAllText(file, text);
        stamp = stamp.AddSeconds(5);
        File.SetLastWriteTimeUtc(file, stamp);
        connections.Reload();
    }
    JsonObject Root(params JsonObject[] list) =>
        new() { ["version"] = 1, ["owner"] = MCPConnections.Owner(), ["port"] = 47813, ["custom"] = "kept", ["connections"] = new JsonArray(list) };

    Write(Root(Connection("a", one, "Editor"), Connection("b", two, "Nope", false)).ToJsonString());
    MCPCaller a = connections.Find(one)!;
    MCPCaller b = connections.Find(two)!;
    Check(a.Id == "a" && b.Id == "b" && connections.Find("wrong") is null && connections.Port == 47813, "tokens resolve");
    Check(a.Accepted && !b.Accepted, "Auto Connect off starts disconnected");
    Check(a.Permissions[1] == Permission.Allow && b.Permissions[1] == Permission.Deny && warnings.Any(w => w.Contains("Nope")), "profiles; unknown is read only");
    Check(!warnings.Any(w => w.Contains(one) || w.Contains(two)), "warnings hold no token");

    connections.Disconnect(a);
    Check(!a.Accepted && refused.Contains("a"), "disconnect refuses");
    connections.Connect(a);
    Write(Root(Connection("a", one, "Read Only")).ToJsonString());
    Check(connections.Find(one) == a && a.Accepted && a.Permissions[1] == Permission.Deny, "a reload keeps the caller and updates permissions");
    Check(connections.Find(two) is null && refused.Contains("b"), "a removed connection is refused");

    Write("{ broken");
    Check(connections.Find(one) == a && File.ReadAllText(file) == "{ broken", "an unreadable file keeps the last state and isn't touched");

    JsonObject custom = Connection("a", one, "Team");
    JsonObject withProfile = Root(custom);
    withProfile["profiles"] = new JsonArray(new JsonObject { ["name"] = "Team", ["permissions"] = new JsonObject { ["sceneEdit"] = "allow" } });
    Write(withProfile.ToJsonString());
    Check(a.Permissions[0] == Permission.Allow && a.Permissions[1] == Permission.Allow && a.Permissions[2] == Permission.Deny, "added profile");

    JsonObject foreign = Root(Connection("a", one, "Editor"));
    foreign["owner"] = "someone else";
    Write(foreign.ToJsonString());
    string rewritten = File.ReadAllText(file);
    Check(connections.Find(one) is null && !rewritten.Contains(one) && a.Permissions[1] == Permission.Ask && rewritten.Contains("kept"), "another owner's file gets new tokens");

    Write(Root(Connection("a", "short", null), Connection("c", one, null), Connection("c", two, null)).ToJsonString());
    Check(connections.Callers.Count == 1 && connections.Find(two) is null, "short tokens and duplicate ids are skipped");

    MCPCaller session = connections.AddCaller("session", MCPProfiles.ReadOnly, out string token);
    Check(connections.Find(token) == session, "session caller");
    Write(Root(Connection("c", one, null)).ToJsonString());
    Check(connections.Find(token) == session, "a reload keeps session callers");
    connections.RemoveCaller(session);
    Check(connections.Find(token) is null && !session.Accepted && connections.Find(one) is not null, "session caller revoked alone");

    MCPCaller c = connections.Find(one)!;
    typeof(MCPCaller).GetProperty("LastCall")!.SetValue(c, DateTime.UtcNow);
    string before = File.ReadAllText(file);
    connections.SaveState(true);
    string state = Path.Combine(dir, MCPConnections.StateFileName);
    Check(File.Exists(state) && File.ReadAllText(file) == before && !File.ReadAllText(state).Contains(one), "state is separate and holds no token");
    MCPConnections again = new(dir, _ => { });
    again.Reload();
    Check(again.Find(one)!.LastCall.Ticks > 0, "state is read back");
    File.WriteAllText(state, "[[[");
    again = new MCPConnections(dir, _ => { });
    again.Reload();
    Check(again.Find(one)!.LastCall.Ticks == 0, "damaged state is ignored");

    string ignore = Path.Combine(root, "project");
    Directory.CreateDirectory(ignore);
    Check(!MCPConnections.IsIgnored(ignore), "no .gitignore");
    foreach ((string text, bool expected) in new[] { ("Library/\n", false), ("Library/\r\nUserSettings/\r\n", true), ("/UserSettings\n", true), ("UserSettings/\n!UserSettings/\n", false), ("# UserSettings/\n", false) })
    {
        File.WriteAllText(Path.Combine(ignore, ".gitignore"), text);
        Check(MCPConnections.IsIgnored(ignore) == expected, "gitignore " + text.Replace("\n", "|"));
    }
}

void TestScale()
{
    string dir = Path.Combine(root, "scale");
    Directory.CreateDirectory(dir);
    string[] tokens = Enumerable.Range(0, 200).Select(_ => MCPConnections.NewToken()).ToArray();
    JsonArray list = new(tokens.Select((t, i) => (JsonNode)new JsonObject { ["id"] = "c" + i, ["name"] = "C" + i, ["token"] = t }).ToArray());
    File.WriteAllText(Path.Combine(dir, MCPConnections.FileName), new JsonObject { ["owner"] = MCPConnections.Owner(), ["connections"] = list }.ToJsonString());
    MCPConnections connections = new(dir, _ => { });
    Stopwatch clock = Stopwatch.StartNew();
    connections.Reload();
    double load = clock.Elapsed.TotalMilliseconds;
    clock.Restart();
    bool all = tokens.Select((t, i) => connections.Find(t)?.Id == "c" + i).All(x => x);
    Check(all && load < 500 && clock.Elapsed.TotalMilliseconds < 200, $"200 connections: load {load:F0} ms, lookup {clock.Elapsed.TotalMilliseconds:F0} ms");
}

int FreePort()
{
    TcpListener probe = new(IPAddress.Loopback, 0);
    probe.Start();
    int port = ((IPEndPoint)probe.LocalEndpoint).Port;
    probe.Stop();
    return port;
}

async Task TestHTTP()
{
    MCPConnections connections = new(Path.Combine(root, "http"), _ => { });
    MCPCaller caller = connections.AddCaller("one", MCPProfiles.ReadOnly, out string token);
    MCPCaller second = connections.AddCaller("two", MCPProfiles.ReadOnly, out string token2);
    CommandHost host = new();
    host.Add(Tool("echo", CommandKind.Read, a => new JsonObject { ["text"] = a.Text("text") }));
    MCPServer server = new(host, "1.2.3", () => "hello") { CallTimeout = TimeSpan.FromMilliseconds(400) };
    int port = FreePort();
    List<string> log = new();
    HTTPTransport transport = new(server, connections, port, log.Add);
    transport.Start();
    bool pumping = true;
    bool running = true;
    Thread pump = new(() =>
    {
        while (running)
        {
            if (pumping)
                host.Update(4);
            Thread.Sleep(1);
        }
    });
    pump.Start();
    using HttpClient http = new();
    string url = $"http://127.0.0.1:{port}/mcp";

    async Task<(int Status, JsonObject? Body)> Send(string body, string? bearer = null, Action<HttpRequestMessage>? edit = null, HttpMethod? method = null)
    {
        using HttpRequestMessage request = new(method ?? HttpMethod.Post, url);
        if (method is null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (bearer ?? token));
        edit?.Invoke(request);
        using HttpResponseMessage response = await http.SendAsync(request);
        string text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text) as JsonObject);
    }
    string Request(string method, string parameters = "{}") => $"{{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"{method}\",\"params\":{parameters}}}";

    foreach (string version in MCPServer.Versions)
    {
        (int status, JsonObject? body) = await Send(Request("initialize", $"{{\"protocolVersion\":\"{version}\",\"clientInfo\":{{\"name\":\"t\\u0007est\",\"version\":\"9\"}}}}"));
        Check(status == 200 && (string?)body!["result"]!["protocolVersion"] == version && (int)body["id"]! == 7, "initialize " + version);
    }
    Check(caller.Client == "test 9" && second.Client.Length == 0, "client info belongs to its caller");
    Check((string?)(await Send(Request("initialize", "{\"protocolVersion\":\"1999-01-01\"}"))).Body!["result"]!["protocolVersion"] == MCPServer.Versions[0], "unknown version negotiates the latest");
    Check((await Send("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}")) is (202, null), "notification gets 202");
    Check((await Send("{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}")).Status == 202, "response gets 202");
    Check((await Send(Request("ping"))).Status == 200, "ping");
    (int listStatus, JsonObject? list) = await Send(Request("tools/list"));
    Check(listStatus == 200 && (bool)list!["result"]!["tools"]![0]!["annotations"]!["readOnlyHint"]!, "tools/list");
    JsonObject echo = (await Send(Request("tools/call", "{\"name\":\"echo\",\"arguments\":{\"text\":\"h\\u00e9llo \\ud83d\\ude00\"}}"))).Body!;
    Check(!(bool)echo["result"]!["isError"]! && ((string)echo["result"]!["content"]![0]!["text"]!).Contains("héllo"), "tools/call");
    Check((bool)(await Send(Request("tools/call", "{\"name\":\"echo\",\"arguments\":{\"nope\":1}}"))).Body!["result"]!["isError"]!, "bad argument is a tool error");
    Check((int)(await Send(Request("tools/call", "{\"name\":\"none\"}"))).Body!["error"]!["code"]! == JSONRPC.InvalidParams, "unknown tool");
    Check((int)(await Send(Request("nothing"))).Body!["error"]!["code"]! == JSONRPC.MethodNotFound, "unknown method");
    Check((await Send("{nope")).Status == 400, "bad JSON");
    Check((await Send("[]")).Status == 400, "batches refused");
    Check((await Send(Request("ping"), "wrong")).Status == 401, "bad token");
    Check((await Send(Request("ping"), edit: r => r.Headers.Remove("Authorization"))).Status == 401, "no token");
    Check((await Send(Request("ping"), edit: r => r.Headers.Add("Origin", "http://evil.example"))).Status == 403, "foreign Origin");
    Check((await Send(Request("ping"), edit: r => r.Headers.Add("Origin", "null"))).Status == 403, "null Origin");
    Check((await Send(Request("ping"), edit: r => r.Headers.Host = "evil.example")).Status is 403 or 404 or 400, "foreign Host");
    Check((await Send(Request("ping"), edit: r => r.Headers.Add("MCP-Protocol-Version", "1999-01-01"))).Status == 400, "unsupported version header");
    Check((await Send(Request("ping"), edit: r => r.Headers.Add("MCP-Protocol-Version", "2025-06-18"))).Status == 200, "supported version header");
    Check((await Send("", method: HttpMethod.Get)).Status == 405, "GET");
    Check((await Send("", method: HttpMethod.Delete)).Status == 405, "DELETE");
    Check((await Send("", "wrong", method: HttpMethod.Get)).Status == 401, "GET without a token");
    Check((await Send(Request("ping"), edit: r => r.Content = new StringContent(Request("ping"), Encoding.UTF8, "text/plain"))).Status == 415, "wrong content type");
    Check((await Send(new string(' ', HTTPTransport.MaxRequest + 1))).Status == 413, "oversized request");
    connections.Disconnect(second);
    Check((await Send(Request("ping"), token2)).Status == 401 && (await Send(Request("ping"))).Status == 200, "a disconnected caller is refused alone");
    connections.Connect(second);
    Check((await Send(Request("ping"), token2)).Status == 200, "connected again");
    (int Status, JsonObject? Body)[] parallel = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Send(Request("tools/call", $"{{\"name\":\"echo\",\"arguments\":{{\"text\":\"{i}\"}}}}"))));
    Check(parallel.Select((r, i) => ((string)r.Body!["result"]!["content"]![0]!["text"]!).Contains($"\"{i}\"")).All(x => x), "parallel calls keep their answers");

    host.Add(Tool("edit", CommandKind.SceneEdit, _ => new JsonObject { ["done"] = true }));
    MCPCall? asked = null;
    host.Approver = c => asked = c;
    caller.GetType().GetProperty("Permissions")!.SetValue(caller, MCPProfiles.BuiltIn(MCPProfiles.Default));
    string waitingText = (string)(await Send(Request("tools/call", "{\"name\":\"edit\"}"))).Body!["result"]!["content"]![0]!["text"]!;
    Check(waitingText.Contains("job_status") && asked is not null && !asked.Result.IsCompleted, "a call waiting for approval returns a job");
    Task<(int, JsonObject? Body)> quick = Send(Request("tools/call", "{\"name\":\"edit\"}"));
    MCPCall first = asked!;
    for (int i = 0; i < 200 && asked == first; i++)
        await Task.Delay(1);
    host.Answer(asked!.Id, true);
    Check(((string)(await quick).Body!["result"]!["content"]![0]!["text"]!).Contains("done"), "a quick approval answers the call itself");
    host.Answer(first.Id, false);
    host.Approver = null;
    pumping = false;
    Thread.Sleep(20);
    server.CallTimeout = TimeSpan.FromMilliseconds(400);
    JsonObject late = (await Send(Request("tools/call", "{\"name\":\"echo\"}"))).Body!;
    Check((bool)late["result"]!["isError"]!, "a call nobody runs times out");
    server.CallTimeout = TimeSpan.FromSeconds(30);
    Task<(int, JsonObject? Body)> waiting = Send(Request("tools/call", "{\"name\":\"echo\"}"));
    Thread.Sleep(200);
    Stopwatch clock = Stopwatch.StartNew();
    host.Stop();
    transport.Stop(TimeSpan.FromSeconds(2));
    Check(((string)(await waiting).Body!["result"]!["content"]![0]!["text"]!).Contains("closing") && clock.ElapsedMilliseconds < 2000, "stop answers a waiting request");
    running = false;
    pump.Join();
    HTTPTransport again = new(server, connections, port, log.Add);
    again.Start();
    HTTPTransport taken = new(server, connections, port, log.Add);
    bool refused = false;
    try
    {
        taken.Start();
    }
    catch (HttpListenerException)
    {
        refused = true;
    }
    Check(refused, "a taken port is an error");
    again.Dispose();
    Check(!log.Any(l => l.Contains(token)), "the log holds no token");
}

// client <url> <token file json> <connection id> <tool> [arguments json]: one real call, for scripts. The token stays out
// of the command line.
async Task Client(string[] a)
{
    JsonObject settings = (JsonObject)JsonNode.Parse(File.ReadAllText(a[1]))!;
    string token = settings["connections"]!.AsArray().First(c => (string?)c!["id"] == a[2] || (string?)c["name"] == a[2])!["token"]!.GetValue<string>();
    using HttpClient http = new();
    for (int i = 3; i + 1 < a.Length; i += 2)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, $"http://127.0.0.1:{settings["port"]}/mcp");
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        request.Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"{a[i]}\",\"arguments\":{a[i + 1]}}}}}", Encoding.UTF8, "application/json");
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request);
            JsonNode? body = JsonNode.Parse(await response.Content.ReadAsStringAsync());
            Console.WriteLine($"> {a[i]} {a[i + 1]} [{(int)response.StatusCode}{((bool?)body?["result"]?["isError"] == true ? " ERROR" : "")}]");
            Console.WriteLine((string?)body?["result"]?["content"]?[0]?["text"] ?? body?.ToJsonString());
        }
        catch (Exception e)
        {
            Console.WriteLine($"> {a[i]} FAILED {e.Message}");
        }
    }
}

internal sealed class DenyAll : ICommandPolicy
{
    public Permission Check(MCPCall call) => Permission.Deny;
}
