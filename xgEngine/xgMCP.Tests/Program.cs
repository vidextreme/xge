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
    TestWork();
    TestModules();
    TestActivity();
    TestApproval();
    TestPanelApprovals();
    TestConnections();
    TestScale();
    TestAgent();
    TestConversation();
    TestPlan();
    TestPromptContext();
    TestSettingsDraft();
    TestArrange();
    await TestHTTP();
    if (args is ["client", ..])
        await Client(args);
    if (args is ["ui", _, _, ..])
        await new UILive(args[1], args[2], Check).Run();
}
finally
{
    Directory.Delete(root, true);
}
Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

void TestArrange()
{
    bool Near(double[] values, params double[] expected) => values.Length == expected.Length && values.Zip(expected, (a, b) => Math.Abs(a - b) < 1e-9).All(x => x);
    (double, double)[] spans = [(0, 2), (5, 6), (20, 24)];
    Check(Near(Arrange.Align(spans, 0.0, 0.0), 0, -5, -20), "align min");
    Check(Near(Arrange.Align(spans, 0.5, 1.0), 0, -4.5, -21), "align center");
    Check(Near(Arrange.Align(spans, 1.0, 2.0), 0, -4, -22), "align max");
    Check(Near(Arrange.Distribute(spans, 1.0), 0, -2, -15), "distribute with a gap, in order");
    Check(Near(Arrange.Distribute([(5, 6), (0, 2)], 1.0), 0, 7), "a gap follows the listed order");
    Check(Near(Arrange.Distribute(spans, null), 0, 5.5, 0), "distribute evenly keeps the outermost");
    Check(Near(Arrange.Distribute([(20, 24), (5, 6), (0, 2)], null), 0, 5.5, 0), "even gaps don't depend on the order");
    Check(Near(Arrange.Distribute([(3, 4)], null), 0), "one thing stays");
    Check(Arrange.Grid(5, 2, 3.0, 4.0).SequenceEqual([(0.0, 0.0), (3.0, 0.0), (0.0, 4.0), (3.0, 4.0), (0.0, 8.0)]), "grid rows along X, then Z");
    var points = Arrange.Scatter(40, [-10, 0, -10], [10, 1, 10], 1.5, 7) ?? [];
    Check(points.Length == 40 && points.All(p => p.X is >= -10 and <= 10 && p.Y is >= 0 and <= 1 && p.Z is >= -10 and <= 10 && p.Turn is >= 0 and < 360), "scatter stays in the box");
    Check(points.SelectMany((a, i) => points.Skip(i + 1).Select(b => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Z - b.Z) * (a.Z - b.Z)))).All(d => d >= 1.5), "scatter keeps the distance");
    Check(Arrange.Scatter(40, [-10, 0, -10], [10, 1, 10], 1.5, 7)!.SequenceEqual(points) && !Arrange.Scatter(40, [-10, 0, -10], [10, 1, 10], 1.5, 8)!.SequenceEqual(points), "the seed decides");
    Check(Arrange.Scatter(50, [0, 0, 0], [1, 0, 1], 1.0, 1) is null, "too many for the box");
}

void TestSettingsDraft()
{
    JsonObject file = JsonNode.Parse("""
        {
          "version": 1, "owner": "me", "port": 47000, "future": { "x": 1 },
          "profiles": [ { "name": "Builder", "permissions": { "read": "allow", "scriptBuild": "allow" }, "note": "kept" } ],
          "connections": [
            { "id": "a1", "name": "One", "autoConnect": false, "profile": "Builder", "token": "0123456789abcdef0123456789abcdef", "created": "2026-01-01T00:00:00Z", "client": "x" },
            { "id": "b2", "name": "Two", "permissions": { "read": "allow", "sceneEdit": "ask" }, "token": "fedcba9876543210fedcba9876543210" }
          ]
        }
        """)!.AsObject();
    MCPSettingsDraft draft = MCPSettingsDraft.Parse(file);
    Check(draft.Port == 47000 && draft.Owner == "me" && draft.Profiles.Count == 1 && draft.Connections.Count == 2, "settings parsed");
    Check(!draft.Connections[0].AutoConnect && draft.Connections[0].Profile == "Builder" && draft.Connections[1].Profile == MCPSettingsDraft.Custom
        && draft.Connections[1].Permissions[1] == Permission.Ask, "connection profiles and custom permissions");
    Check(draft.PermissionsOf(draft.Connections[0])[4] == Permission.Allow && draft.PermissionsOf(draft.Connections[0])[1] == Permission.Deny, "profile permissions resolve");
    JsonObject written = draft.ToJSON();
    Check(written["future"]?["x"]?.GetValue<int>() == 1 && written["profiles"]![0]!["note"]?.GetValue<string>() == "kept"
        && written["connections"]![0]!["client"]?.GetValue<string>() == "x", "unknown keys kept");
    Check(written["connections"]![1]!["permissions"] is JsonObject && written["connections"]![1]!["profile"] is null
        && written["connections"]![0]!["profile"]?.GetValue<string>() == "Builder", "custom permissions written as their own set");
    MCPSettingsDraft clone = draft.Clone();
    Check(clone.ConnectionsText == draft.ConnectionsText && clone.ProfilesText == draft.ProfilesText && clone.ServerText == draft.ServerText, "a clone matches");
    clone.Port = 80;
    Check(clone.PortError() is not null && draft.PortError() is null && clone.ServerText != draft.ServerText, "port range checked");
    Check(draft.ConnectionNameError(draft.Connections[0], " two ") is not null && draft.ConnectionNameError(draft.Connections[0], "One") is null
        && draft.ConnectionNameError(draft.Connections[0], "  ") is not null, "connection names unique and not empty");
    Check(draft.ProfileNameError(null, "Editor") is not null && draft.ProfileNameError(null, "custom") is not null
        && draft.ProfileNameError(null, "builder") is not null && draft.ProfileNameError(null, "Reviewer") is null, "profile names");
    Check(!draft.RemoveProfile(draft.Profiles[0]) && draft.Profiles.Count == 1, "a profile in use stays");
    draft.Connections[0].Profile = "Editor";
    Check(draft.RemoveProfile(draft.Profiles[0]) && draft.Profiles.Count == 0 && draft.ProfileError(draft.Connections[0]) is null, "an unused profile goes");
    draft.Connections[1].Profile = "Gone";
    Check(draft.ProfileError(draft.Connections[1]) is not null, "a missing profile is an error");
    MCPSettingsDraft.Connection added = draft.AddConnection("  Three ", new DateTime(2026, 2, 3, 4, 5, 6, DateTimeKind.Utc));
    Check(added.Name == "Three" && added.Token.Length == 64 && added.Id.Length == 12 && added.Created == "2026-02-03T04:05:06Z" && added.AutoConnect
        && added.Profile == MCPProfiles.Default, "added connection");
    MCPSettingsDraft.Profile profile = draft.AddProfile("Reviewer");
    Check(profile.Permissions.SequenceEqual(MCPProfiles.BuiltIn(MCPProfiles.Default)!) && !ReferenceEquals(profile.Permissions, MCPProfiles.BuiltIn(MCPProfiles.Default)), "added profile copies Ask First");
    string path = Path.Combine(root, "settings-draft.json");
    xg.editor.JSONFile.Write(path, draft.ToJSON());
    MCPConnections connections = new(root, _ => { });
    File.Move(path, Path.Combine(root, MCPConnections.FileName), true);
    connections.Reload();
    Check(connections.Port == 47000 && connections.Callers.Any(c => c.Name == "Three" && c.Permissions.SequenceEqual(MCPProfiles.BuiltIn(MCPProfiles.Default)!)),
        "the server reads what the pages write");
    File.Delete(Path.Combine(root, MCPConnections.FileName));
}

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

void TestActivity()
{
    JsonObject Parse(string json) => (JsonObject)JsonNode.Parse(json)!;
    CommandHost host = new() { ApprovalTimeout = TimeSpan.FromMinutes(5) };
    host.Add(Tool("read", CommandKind.Read, _ => new JsonObject { ["ok"] = true }));
    host.Add(Tool("edit", CommandKind.SceneEdit, _ => new JsonObject()));
    host.Add(Tool("fails", CommandKind.Read, _ => throw new MCPException("no such actor")));
    host.Add(new MCPTool("slow", "slow", CommandKind.Read, Schema(), MCPWork (_) => new Steps(2, null)));
    ActivityLog log = new();
    log.Attach(host);
    MCPCaller outside = new("c1", "Client") { Permissions = [Permission.Allow, Permission.Ask, Permission.Deny, Permission.Deny, Permission.Deny, Permission.Deny] };
    MCPCaller panel = Caller("panel", outside.Permissions);
    ActivityEntry Last() => log.Entries[^1];
    MCPCall Call(MCPCaller caller, string tool, string json = "{}")
    {
        MCPCall call = host.Submit(caller, host.Find(tool)!, Parse(json));
        host.Update(1000);
        return call;
    }

    Call(outside, "read", "{\"text\":\"hi\",\"count\":2}");
    Check(Last() is { State: ActivityState.Done, External: true, Caller: "Client", Tool: "read", Summary: "text hi, count 2", Ended: true } && Last().Milliseconds >= 0.0, "a call that ran");
    Check(Last().Result.Contains("\"ok\": true") && Last().Arguments.Contains("\"text\": \"hi\""), "pretty texts: " + Last().Result);
    Call(panel, "fails");
    Check(Last() is { State: ActivityState.Failed, External: false, Result: "no such actor", Arguments: "", Summary: "" }, "a call that failed, from the panel");

    Call(outside, "edit");
    Check(Last().State == ActivityState.NotAllowed, "nobody can approve: " + Last().State);
    long asked = 0;
    host.Approver = c => asked = c.Id;
    Call(outside, "edit");
    ActivityEntry waiting = Last();
    Check(waiting is { State: ActivityState.Waiting, Ended: false } && waiting.Deadline > DateTime.UtcNow.AddMinutes(4) && waiting.Milliseconds < 0.0, "waiting for approval");
    host.Answer(asked, true);
    host.Update(1000);
    Check(waiting.State == ActivityState.Done && log.Entries.Count == 4, "approved call stays one entry");
    Call(outside, "edit");
    host.Answer(asked, false);
    Check(Last().State == ActivityState.Denied, "denied by the user");
    host.ApprovalTimeout = TimeSpan.Zero;
    MCPCall late = Call(outside, "edit");
    host.Update(1000);
    Check(Last().State == ActivityState.TimedOut && late.Result.Result.Text.Contains("in time"), "timed out: " + Last().State);
    host.ApprovalTimeout = TimeSpan.FromMinutes(5);
    MCPCaller reader = new("c2", "Reader");
    Call(reader, "edit");
    Check(Last().State == ActivityState.NotAllowed, "denied by the policy");

    Call(outside, "slow");
    Check(Last().State == ActivityState.Running, "running");
    int version = log.Version;
    log.Clear();
    Check(log.Entries.Count == 1 && log.Version != version && Last().Tool == "slow", "clear keeps running calls");
    host.Update(1000);
    host.Update(1000);
    Check(Last() is { State: ActivityState.Done, ImageBytes: 3 }, "finished with an image");
    Call(outside, "edit");
    host.Cancel(outside, "disconnected");
    Check(Last() is { State: ActivityState.Canceled, Result: "disconnected" }, "canceled");
    Check(log.Entries.Count(e => ActivityLog.Matches(e, ActivityFilter.External)) == 2 && log.Entries.Count(e => ActivityLog.Matches(e, ActivityFilter.Panel)) == 0
        && log.Entries.Count(e => ActivityLog.Matches(e, ActivityFilter.All)) == 2, "filters");

    Call(outside, "slow");
    long running = Last().Call;
    for (int i = 0; i < ActivityLog.MaxEntries + 20; i++)
    {
        MCPCall call = host.Submit(panel, host.Find("read")!, null);
        host.Update(0);
        if (i == 0)
            host.Find("read");
        _ = call;
    }
    Check(log.Entries.Count == ActivityLog.MaxEntries, "bounded: " + log.Entries.Count);
    Check(running > 0 && log.Entries.Select(e => e.Call).Distinct().Count() == log.Entries.Count, "no duplicates");

    log.Detach();
    int count = log.Entries.Count;
    Call(outside, "read");
    Check(log.Entries.Count == count && log.Entries[^1].Tool != "x", "detached");

    Check(ActivityLog.Summarize(Parse("{\"operations\":[{\"op\":\"create\"},{\"op\":\"create\"},{\"op\":\"select\"}]}")) == "create x2, select", "operations summary");
    Check(ActivityLog.Summarize(Parse("{\"frames\":2,\"action\":\"step\"}")) == "step, frames 2", "the action comes first");
    Check(ActivityLog.Summarize(Parse("{\"text\":\"" + new string('x', 5000) + "\"}")).Length < 210 && ActivityLog.Summarize(Parse("{\"text\":\"a\\nb\"}")) == "text a b", "long and multi-line summaries");
    List<string> targets = ActivityLog.TargetsOf(Parse("{\"operations\":[{\"actor\":\"123\",\"asset\":\"Assets/a.xco\"},{\"actors\":[\"123\",\"df22b20624f14083998bce24e4253a56\",\"$label\"],\"name\":\"456\"}]}"));
    Check(string.Join(",", targets) == "123,Assets/a.xco,df22b20624f14083998bce24e4253a56", "targets: " + string.Join(",", targets));
    Check(ActivityLog.TargetsOf(Parse("{\"actors\":[" + string.Join(",", Enumerable.Range(1, 50).Select(i => $"\"{i}\"")) + "]}")).Count == 8, "targets are bounded");
}

void TestAgent()
{
    Check(string.Join("|", AgentCommandLine.Split("-p --a \"b c\" --tools \"\" x\\\"y")) == "-p|--a|b c|--tools||x\"y", "command line split");
    Dictionary<string, string> values = new() { ["mcpConfig"] = @"C:\a b\c.json", ["session"] = "" };
    List<string> fresh = AgentCommandLine.Build("--mcp-config {mcpConfig}", "--resume {session}", values);
    Check(fresh.Count == 2 && fresh[1] == @"C:\a b\c.json", "placeholders keep spaces in one argument");
    values["session"] = "s1";
    Check(string.Join("|", AgentCommandLine.Build("-p", "--resume {session}", values)) == "-p|--resume|s1", "resume arguments only with a session");
    Check(JsonNode.Parse(AgentCommandLine.UserMessage("hi \"x\"\nok"))!["message"]!["content"]![0]!["text"]!.GetValue<string>() == "hi \"x\"\nok", "user message line");

    StreamJSONParser parser = new();
    List<AgentEvent> events = new();
    foreach (string line in SampleTurn())
        parser.Parse(line, events);
    parser.Parse("not json", events);
    parser.Parse("{\"type\":\"rate_limit\"}", events);
    string kinds = string.Join(",", events.Select(e => e.Kind));
    Check(kinds == "Started,Error,Text,Text,ToolUse,ToolResult,Text,TurnEnded", "event kinds: " + kinds);
    Check(events[0].Session == "s1" && events[0].Text == "m", "started");
    Check(events[1].Text.Contains("failed"), "failed server reported");
    Check(events[2] is { Text: "Hel", Final: false, MessageId: "a1", Block: 0 } && events[3].Text == "lo", "streamed text");
    Check(events[4] is { ToolName: "mcp__xge__scene_get", ToolId: "t1", Input: "{\"actor\":\"Cube\"}" }, "tool use (streamed text not repeated)");
    Check(events[5] is { ToolId: "t1", Text: "ok\n[image]", IsError: false }, "tool result parts");
    Check(events[6] is { Text: "Done.", Final: true, MessageId: "a2" }, "whole text block of a message that didn't stream");
    Check(events[7] is { IsError: false, Text: "Done.", Cost: 0.25, Session: "s1" }, "turn ended");

    long now = 0;
    ReplayAgent replay = new(SampleTurn().Concat(["# second turn", "{\"type\":\"result\",\"result\":\"again\"}"]), () => now) { Interval = 10 };
    events.Clear();
    replay.Start();
    replay.Send("x");
    replay.Poll(events);
    Check(events.Count == 2, "replay plays one line per interval: " + events.Count);
    now = 1000;
    replay.Poll(events);
    Check(events[^1].Kind == AgentEventKind.TurnEnded && events.Count == 8, "first turn ends at its result");
    replay.Send("y");
    replay.Poll(events);
    Check(events[^1] is { Kind: AgentEventKind.TurnEnded, Text: "again" }, "second turn");
    replay.Stop();
    events.Clear();
    replay.Poll(events);
    replay.Poll(events);
    Check(events.Count == 1 && events[0].Kind == AgentEventKind.Exited, "replay exits once");

    string folder = Path.Combine(root, "agent");
    Directory.CreateDirectory(folder);
    File.WriteAllLines(Path.Combine(folder, "lines.jsonl"), SampleTurn());
    string fake = Path.Combine(folder, OperatingSystem.IsWindows() ? "fake agent.cmd" : "fake agent.sh");
    if (OperatingSystem.IsWindows())
    {
        File.WriteAllText(fake, "@echo off\r\ntype \"%~dp0lines.jsonl\"\r\necho oops 1>&2\r\nexit /b 3\r\n");
    }
    else
    {
        File.WriteAllText(fake, "#!/bin/sh\ncat \"$(dirname \"$0\")/lines.jsonl\"\necho oops >&2\nexit 3\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
    using StdioAgent stdio = new(new AgentLaunch { Program = fake, WorkingDirectory = folder });
    stdio.Start();
    events.Clear();
    DateTime until = DateTime.UtcNow.AddSeconds(10);
    while (DateTime.UtcNow < until && !events.Any(e => e.Kind == AgentEventKind.Exited))
    {
        stdio.Poll(events);
        Thread.Sleep(20);
    }
    Check(events.Count == 9 && events[^1] is { Kind: AgentEventKind.Exited, Code: 3 } && events[^1].Text.Contains("oops"), "a real process: " + string.Join(",", events.Select(e => e.Kind)));
    bool late = false;
    try
    {
        stdio.Send("late");
    }
    catch (InvalidOperationException)
    {
        late = true;
    }
    Check(late, "send after the process ended");
}

void TestPromptContext()
{
    Check(PromptContext.MentionAtEnd("move @Cub", out int start, out string query) && start == 5 && query == "Cub", "mention at the end");
    Check(PromptContext.MentionAtEnd("@", out start, out query) && start == 0 && query.Length == 0, "a bare @ opens the list");
    Check(!PromptContext.MentionAtEnd("mail me@host", out _, out _) && !PromptContext.MentionAtEnd("@Cube done", out _, out _)
        && !PromptContext.MentionAtEnd("no mention", out _, out _), "not a mention");
    Check(PromptContext.MentionAtEnd("a\n@x", out start, out _) && start == 2, "after a line break");
    Check(PromptContext.ReplaceMention("move @Cub", 5, "Cube 1") == "move Cube 1 ", "the pick replaces the mention");

    string[] names = ["Tower Ring", "Cube 10", "SampleCube", "Cube 1", "Light"];
    Check(string.Join("|", PromptContext.Rank("cube", names, n => n)) == "Cube 1|Cube 10|SampleCube", "ranking: " + string.Join("|", PromptContext.Rank("cube", names, n => n)));
    Check(string.Join("|", PromptContext.Rank("ring", names, n => n)) == "Tower Ring", "word starts");
    Check(PromptContext.Rank("", names, n => n, 2).Count == 2, "empty query keeps the order");

    List<ContextItem> items = new();
    ContextItem cube = new(ContextKind.Actor, "12", "Cube 1", "Actor \"Cube 1\" (id 12)");
    Check(PromptContext.Add(items, cube) && !PromptContext.Add(items, cube with { Label = "again" }) && items.Count == 1, "no duplicates");
    Check(PromptContext.Add(items, new ContextItem(ContextKind.Console, "7", "Error", "Error at 10:00: boom\nat Foo()")), "console item");
    for (int i = 0; i < PromptContext.MaxItems; i++)
        PromptContext.Add(items, new ContextItem(ContextKind.Asset, "Assets/" + i, "a" + i, ""));
    Check(items.Count == PromptContext.MaxItems, "at most MaxItems");
    string composed = PromptContext.Compose("Fix it", items.Take(3).ToList());
    Check(composed == "Fix it\n\nAttached context:\n- Actor \"Cube 1\" (id 12)\n- Error at 10:00: boom\n  at Foo()\n- a0", "composed: " + composed);
    Check(PromptContext.Compose("plain", null) == "plain" && PromptContext.Compose("plain", []) == "plain", "nothing attached");

    Conversation c = new();
    c.AddUser("Fix it", items.Take(2).ToList());
    Conversation loaded = Conversation.FromJSON(JsonNode.Parse(c.ToJSON().ToJsonString())!.AsObject());
    Check(loaded.Entries[0].Context.Count == 2 && loaded.Entries[0].Context[0] is { Kind: ContextKind.Actor, Key: "12", Label: "Cube 1", Detail: "" }, "attachments are saved without the detail");
    c.AddUser("again");
    Check(c.ToJSON()["entries"]![1]!["context"] is null, "no attachments, no key");
}

void TestPlan()
{
    JsonObject Update(params (string Text, string? State)[] steps)
    {
        JsonArray items = new();
        foreach ((string text, string? state) in steps)
            items.Add(state is null ? new JsonObject { ["text"] = text } : new JsonObject { ["text"] = text, ["state"] = state });
        return new JsonObject { ["title"] = "Light the room", ["steps"] = items };
    }

    (string title, List<PlanStep> steps) = AgentPlan.ParseUpdate(Update(("Find the lights", null), ("Move them\nleft", "in_progress"), ("Save", "done")));
    Check(title == "Light the room" && steps.Count == 3 && steps[0].State == PlanStepState.Pending && steps[1] is { Text: "Move them left", State: PlanStepState.Running }
        && steps[2].State == PlanStepState.Done, "plan_update arguments");
    Check(Throws(() => AgentPlan.ParseUpdate(new JsonObject())) && Throws(() => AgentPlan.ParseUpdate(Update()))
        && Throws(() => AgentPlan.ParseUpdate(Update(("x", "maybe")))) && Throws(() => AgentPlan.ParseUpdate(Update(("  ", null)))), "bad plans are refused");
    JsonArray many = new();
    for (int i = 0; i <= AgentPlan.MaxSteps; i++)
        many.Add("step " + i);
    Check(Throws(() => AgentPlan.ParseUpdate(new JsonObject { ["steps"] = many })), "too many steps");

    string reply = "Here is the plan:\n\n1. **Check** that foo.txt exists\n2) Rename it\n   - a detail\n```\n3. not a step\n```\n3. Verify\n\nAlternatives:\n1. Do nothing";
    List<PlanStep> fromText = AgentPlan.StepsOf(reply);
    Check(string.Join("|", fromText.Select(x => x.Text)) == "Check: that foo.txt exists|Rename it|Verify", "numbered list from a reply: " + string.Join("|", fromText.Select(x => x.Text)));
    Check(AgentPlan.StepsOf("1. only one").Count == 1 && !new AgentPlan().ApplyText("1. only one"), "one item isn't a plan");

    Conversation c = new();
    c.AddUser("Plan it");
    string input = Update(("A", null), ("B", null)).ToJsonString();
    c.Apply(new AgentEvent { Kind = AgentEventKind.ToolUse, ToolId = "p1", ToolName = "mcp__xge__plan_update", Input = input });
    Check(c.PlanUpdatedInTurn && c.Plan.Steps.Count == 2 && c.Plan.Title == "Light the room" && c.Plan.Status == PlanStatus.Draft && !c.Plan.FromText, "plan from plan_update");
    c.Apply(new AgentEvent { Kind = AgentEventKind.Text, MessageId = "m", Final = true, Text = "1. X\n2. Y\n3. Z" });
    Check(!c.TakePlanFromReply() && c.Plan.Steps.Count == 2, "the reported plan wins over the reply");
    c.Apply(new AgentEvent { Kind = AgentEventKind.TurnEnded });
    c.ApprovePlan();
    c.AddUser("Run it");
    c.Apply(new AgentEvent { Kind = AgentEventKind.ToolUse, ToolId = "p2", ToolName = "mcp__xge__plan_update", Input = Update(("A", "done"), ("B", "running")).ToJsonString() });
    Check(c.Plan.Status == PlanStatus.Running && c.Plan.DoneCount == 1 && c.Plan.Title == "Light the room", "progress keeps the approval");
    c.EndTurn(ToolState.Stopped);
    Check(c.Plan.Steps[1].State == PlanStepState.Pending, "stopping puts the running step back");
    Conversation loaded = Conversation.FromJSON(JsonNode.Parse(c.ToJSON().ToJsonString())!.AsObject());
    Check(loaded.Plan.Steps.Count == 2 && loaded.Plan.Approved && loaded.Plan.Steps[0].State == PlanStepState.Done && loaded.Plan.Title == "Light the room", "the plan is saved");
    Check(new Conversation().ToJSON()["plan"] is null, "no plan, no key");
    c.ClearPlan();
    c.AddUser("Plan again");
    c.Apply(new AgentEvent { Kind = AgentEventKind.Text, MessageId = "n", Final = true, Text = reply });
    Check(c.TakePlanFromReply() && c.Plan.FromText && c.Plan.Steps.Count == 3 && !c.Plan.Approved, "plan from the reply");

    CommandHost host = new();
    int runs = 0;
    host.Add(Tool("edit", CommandKind.SceneEdit, _ => { runs++; return new JsonObject(); }));
    MCPCaller panel = new("session-1", "Prompt panel") { IsPanel = true, Permissions = MCPProfiles.BuiltIn(MCPProfiles.Default)! };
    using PanelApprovals approvals = new(host);
    host.Approver = approvals.Ask;
    MCPCall waiting = host.Submit(panel, host.Find("edit")!, new JsonObject { ["count"] = 1 });
    host.Update(1000);
    approvals.PlanGate = true;
    host.Update(1000);
    Check(approvals.Waiting.Count == 0 && waiting.Refusal == CallRefusal.Plan && CommandHost.OutcomeOf(waiting)?.Text == PanelApprovals.PlanGateMessage, "the gate refuses what waits");
    approvals.Policy = EditPolicy.Allow;
    MCPCall gated = host.Submit(panel, host.Find("edit")!, new JsonObject { ["count"] = 2 });
    host.Update(1000);
    Check(gated.Refusal == CallRefusal.Plan && runs == 0, "the gate wins over Allow");
    Check(approvals.TakeRefusal("mcp__xge__edit", "{\"count\":2}") == CallRefusal.Plan, "a gated row is marked");
    approvals.PlanGate = false;
    MCPCall allowed = host.Submit(panel, host.Find("edit")!, new JsonObject { ["count"] = 3 });
    host.Update(1000);
    host.Update(1000);
    Check(allowed.State == CallState.Done && runs == 1, "after Run Plan the policy decides again");

    Dictionary<string, string> values = new() { ["session"] = "s1" };
    Check(string.Join("|", AgentCommandLine.Build("-p", "--resume {session}", values, AgentCommandLine.DefaultPlanArguments)) == "-p|--resume|s1|--permission-mode|plan", "planning arguments");
    Check(string.Join("|", AgentCommandLine.Build("-p", "--resume {session}", values, " ")) == "-p|--resume|s1", "no planning arguments");
}

void TestConversation()
{
    Conversation c = new();
    Check(c.DisplayTitle == "New conversation", "untitled");
    c.AddUser("  Make the\nscene darker please, and also move every light a bit to the left side of the room  ");
    Check(c.Busy && c.Title.Length == Conversation.MaxTitle && c.Title.StartsWith("Make the scene darker"), "title from the first message: " + c.Title);
    StreamJSONParser parser = new();
    List<AgentEvent> events = new();
    foreach (string line in SampleTurn())
        parser.Parse(line, events);
    foreach (AgentEvent e in events)
        c.Apply(e);
    string kinds = string.Join(",", c.Entries.Select(e => e.Kind));
    Check(kinds == "User,Error,Text,Tool,Text", "entries: " + kinds);
    Check(c.Entries[2].Text == "Hello" && c.Entries[3] is { State: ToolState.Done, Result: "ok\n[image]" } && !c.Busy && c.Session == "s1" && c.Cost == 0.25, "applied");
    Check(Conversation.ShortToolName("mcp__xge__scene_get") == "scene_get" && Conversation.ShortToolName("Read") == "Read", "short tool names");

    c.AddUser("again");
    c.Apply(new AgentEvent { Kind = AgentEventKind.ToolUse, ToolId = "t2", ToolName = "mcp__xge__scene_edit", Input = "{}" });
    c.Apply(new AgentEvent { Kind = AgentEventKind.Exited, Code = 1, Text = "crashed" });
    Check(c.Entries[^2].State == ToolState.Stopped && c.Entries[^1] is { Kind: ChatKind.Error } && c.Entries[^1].Text.Contains("crashed") && !c.Busy, "exit during a turn");
    c.Apply(new AgentEvent { Kind = AgentEventKind.Exited, Code = 0 });
    Check(c.Entries[^1].Text.Contains("crashed"), "exit between turns adds nothing");
    Check(c.CurrentTurn().Count() == 2, "current turn");
    Conversation failed = new();
    failed.AddUser("x");
    failed.Apply(new AgentEvent { Kind = AgentEventKind.Text, MessageId = "m", Final = true, Text = "Failed to sign in" });
    failed.Apply(new AgentEvent { Kind = AgentEventKind.TurnEnded, IsError = true, Text = "Failed to sign in" });
    Check(string.Join(",", failed.Entries.Select(e => e.Kind)) == "User,Error", "a failed turn shows its error once");

    Conversation back = Conversation.FromJSON(JsonNode.Parse(c.ToJSON().ToJsonString())!.AsObject());
    Check(back.Id == c.Id && back.Title == c.Title && back.Session == "s1" && back.Entries.Count == c.Entries.Count
        && back.Entries[3].Result == "ok\n[image]" && back.Entries[3].ToolName == "mcp__xge__scene_get", "round trip");
    JsonObject running = c.ToJSON();
    running["entries"]![3]!["state"] = "running";
    Check(Conversation.FromJSON(running).Entries[3].State == ToolState.Stopped, "a saved running tool loads as stopped");

    ConversationStore store = new(Path.Combine(root, "conversations"), _ => { });
    Check(store.List().Count == 0, "empty store");
    store.Save(new Conversation());
    Check(store.List().Count == 0, "empty conversations aren't saved");
    store.Save(c);
    Conversation old = new() { Title = "old" };
    old.AddUser("x");
    old.Updated = DateTime.UtcNow.AddDays(-40);
    store.Save(old);
    Check(store.List() is [{ Title: var t }, _] && t == c.Title, "newest first");
    Check(store.Load(c.Id)?.Entries.Count == c.Entries.Count && store.Load("../x") is null, "load");
    Check(store.Prune(30, DateTime.UtcNow) == 1 && store.List().Count == 1 && store.Prune(0, DateTime.UtcNow.AddYears(5)) == 0, "prune");
    File.WriteAllText(Path.Combine(root, "conversations", "broken.json"), "{");
    string? warned = null;
    Check(new ConversationStore(Path.Combine(root, "conversations"), w => warned = w).List().Count == 1 && warned is not null, "a broken file is skipped with a warning");
}

static string[] SampleTurn() =>
[
    "{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"s1\",\"model\":\"m\",\"mcp_servers\":[{\"name\":\"xge\",\"status\":\"connected\"},{\"name\":\"other\",\"status\":\"failed\"}]}",
    "{\"type\":\"stream_event\",\"event\":{\"type\":\"message_start\",\"message\":{\"id\":\"a1\"}}}",
    "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Hel\"}}}",
    "{\"type\":\"stream_event\",\"event\":{\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"lo\"}}}",
    "{\"type\":\"assistant\",\"message\":{\"id\":\"a1\",\"content\":[{\"type\":\"text\",\"text\":\"Hello\"},{\"type\":\"tool_use\",\"id\":\"t1\",\"name\":\"mcp__xge__scene_get\",\"input\":{\"actor\":\"Cube\"}}]}}",
    "{\"type\":\"user\",\"message\":{\"content\":[{\"type\":\"tool_result\",\"tool_use_id\":\"t1\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"},{\"type\":\"image\"}]}]}}",
    "{\"type\":\"assistant\",\"message\":{\"id\":\"a2\",\"content\":[{\"type\":\"text\",\"text\":\"Done.\"}]}}",
    "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"Done.\",\"session_id\":\"s1\",\"total_cost_usd\":0.25}",
];

void TestModules()
{
    ModuleRow Row(string id, uint number, string? parent) => new(id, number, parent, "g", false);
    ModuleTree tree = new([Row("root", 1, null), Row("editor.kernel", 2, "root"), Row("game.kernel", 3, "editor.kernel"), Row("editor", 4, "game.kernel"),
        Row("mcp", 5, "editor"), Row("game.project", 6, "game.kernel"), Row("demo", 7, "game.kernel"), Row("demo.child", 8, "demo"), Row("demo.leaf", 9, "demo.child")], "mcp");
    string Ids(IEnumerable<ModuleRow> rows) => string.Join(",", rows.Select(r => r.Id));
    string Error(Action action)
    {
        try
        {
            action();
            return "";
        }
        catch (MCPException e)
        {
            return e.Message;
        }
    }

    foreach (string id in new[] { "mcp", "editor", "game.kernel", "editor.kernel", "root" })
        Check(Error(() => tree.Changeable(id)).Contains("server runs"), id + " is protected");
    Check(Error(() => tree.Changeable("game.project")).Contains("scripts_build"), "game.project is protected");
    Check(Error(() => tree.Changeable("nope")).Contains("no module") && Error(() => tree.Changeable(null)).Contains("missing"), "unknown module");
    Check(tree.Changeable("demo").Id == "demo" && Ids(tree.Subtree("demo")) == "demo,demo.child,demo.leaf", "subtree: " + Ids(tree.Subtree("demo")));
    Check(Ids(tree.Ancestors("mcp")) == "editor,game.kernel,editor.kernel,root", "ancestors: " + Ids(tree.Ancestors("mcp")));

    Check(tree.ParentFor("new", null).Id == "game.kernel" && tree.ParentFor("new", "demo").Id == "demo", "parent for a new module");
    foreach ((string id, string? parent) in new (string, string?)[] { ("demo", null), ("", null), ("a b", null), ("a/b", null), (new string('a', 65), null), ("new", "nope"), ("new", "game.project"), ("new", "mcp") })
        Check(Error(() => tree.ParentFor(id, parent)).Length > 0, $"add refused: {id} below {parent}");

    Check(ModuleTree.FileName("GameDemoModule.dll") == "GameDemoModule.dll", "module file");
    foreach (string? file in new[] { null, "a.exe", "../a.dll", "..\\a.dll", "C:a.dll", "xgCore.dll", "XGHub.CoreCLR.dll", "SDL3.dll" })
        Check(Error(() => ModuleTree.FileName(file)).Length > 0, "file refused: " + file);

    Check(Ids(tree.Recipients("direct", "demo")) == "demo", "direct");
    Check(Ids(tree.Recipients("children", "demo")) == "demo,demo.child,demo.leaf", "children");
    Check(Ids(tree.Recipients("parents", "demo.leaf")) == "demo.child,demo,game.kernel,editor.kernel,root", "parents");
    Check(Ids(tree.Recipients("siblings", "demo")) == "editor,game.project", "siblings");
    Check(tree.Recipients("siblings", "root").Count == 0, "the root has no siblings");
    Check(tree.Recipients("all", null).Count == 8 && !Ids(tree.Recipients("all", null)).Split(',').Contains("mcp"), "all but the sender");
    Check(tree.Recipients("direct", "mcp").Count == 0, "the sender isn't a recipient");
    Check(Error(() => tree.Recipients("up", "demo")).Contains("Unknown route") && Error(() => tree.Recipients("all", "demo")).Length > 0
        && Error(() => tree.Recipients("direct", null)).Length > 0, "bad routes");

    ModuleTree loop = new([Row("a", 1, "b"), Row("b", 2, "a")], "a");
    Check(loop.Ancestors("a").Count <= 3 && loop.Subtree("a").Count == 2, "a broken tree doesn't hang");
}

void TestWork()
{
    CommandHost host = new();
    List<Steps> made = new();
    host.Add(new MCPTool("slow", "slow", CommandKind.Read, Schema(), MCPWork (a) =>
    {
        made.Add(new Steps((int)a.Integer("count", 3), a.Text("text")));
        return made[^1];
    }));
    host.Add(new MCPTool("begins", "begins", CommandKind.Read, Schema(), MCPWork (_) => throw new MCPException("can't begin")));
    MCPCaller a = Caller("a");
    MCPTool slow = host.Find("slow")!;

    MCPCall call = host.Submit(a, slow, null);
    host.Update(1000);
    Check(!call.Result.IsCompleted && call.State == CallState.Running, "work runs on");
    host.Update(1000);
    host.Update(1000);
    Check(!call.Result.IsCompleted, "work isn't done early");
    host.Update(1000);
    Check(call.Result.IsCompleted && call.Result.Result is { IsError: false, Image: [1, 2, 3] } && call.State == CallState.Done, "work result with its image");
    host.Update(1000);
    Check(made[0].Polls == 3 && made[0].Disposed == 1, "finished work is disposed once and not polled again");

    MCPCall begins = host.Submit(a, host.Find("begins")!, null);
    host.Update(1000);
    Check(begins.Result.Result is { IsError: true, Text: "can't begin" }, "work that can't begin");

    MCPCall throws = host.Submit(a, slow, new JsonObject { ["text"] = "throw", ["count"] = 1.0 });
    host.Update(1000);
    host.Update(1000);
    Check(throws.Result.Result is { IsError: true } && throws.State == CallState.Failed && made[1].Disposed == 1, "failed work is disposed");

    MCPCall huge = host.Submit(a, slow, new JsonObject { ["text"] = "huge", ["count"] = 1.0 });
    host.Update(1000);
    host.Update(1000);
    Check(huge.Result.Result is { IsError: true, Image: null } && made[2].Disposed == 1, "oversized work result refused");

    MCPCall canceled = host.Submit(a, slow, null);
    host.Update(1000);
    Check(host.Cancel(a, "stopped") == 1 && canceled.Result.Result is { IsError: true, Text: "stopped" } && made[3].Disposed == 1, "canceled work is disposed");

    MCPCall stopped = host.Submit(a, slow, null);
    host.Update(1000);
    host.Stop();
    Check(stopped.State == CallState.Canceled && made[4].Disposed == 1, "stop disposes running work");
    host.Update(1000);
    Check(made[4].Polls == 0, "stopped work isn't polled");

    CommandHost serving = new();
    serving.Add(new MCPTool("slow", "slow", CommandKind.Read, Schema(), MCPWork (_) => new Steps(1, null)));
    MCPServer server = new(serving, "1", () => "");
    Task<JsonObject?> answer = server.Handle(a, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"slow\"}}");
    for (int i = 0; i < 200 && !answer.IsCompleted; i++)
    {
        serving.Update(1000);
        Thread.Sleep(5);
    }
    JsonArray? content = answer.Result?["result"]?["content"] as JsonArray;
    Check(content?.Count == 2 && (string?)content[1]!["type"] == "image" && (string?)content[1]!["mimeType"] == "image/png" && (string?)content[1]!["data"] == "AQID",
        "image content: " + answer.Result?.ToJsonString());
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

void TestPanelApprovals()
{
    CommandHost host = new();
    int runs = 0;
    host.Add(Tool("edit", CommandKind.SceneEdit, _ => { runs++; return new JsonObject(); }));
    host.Add(Tool("assets", CommandKind.AssetEdit, _ => { runs++; return new JsonObject(); }));
    MCPTool edit = host.Find("edit")!;
    MCPTool assets = host.Find("assets")!;
    MCPCaller panel = new("session-1", "Prompt panel") { IsPanel = true, Permissions = MCPProfiles.BuiltIn(MCPProfiles.Default)! };
    using PanelApprovals approvals = new(host);
    host.Approver = approvals.Ask;

    JsonObject Args(int x) => new() { ["text"] = "move", ["count"] = x };
    MCPCall call = host.Submit(panel, edit, Args(1));
    host.Update(1000);
    Check(approvals.Waiting.Count == 1 && approvals.Waiting[0] == call && call.AskedAt > DateTime.UtcNow.AddMinutes(-1), "Ask waits in the panel");
    Check(approvals.WaitingFor("mcp__xge__edit", Args(1).ToJsonString()) == call, "a chat row finds its call");
    Check(approvals.WaitingFor("mcp__xge__edit", "{\"count\":1,\"text\":\"move\"}") == call, "key order doesn't matter");
    Check(approvals.WaitingFor("mcp__xge__edit", Args(2).ToJsonString()) is null
        && approvals.WaitingFor("mcp__xge__assets", Args(1).ToJsonString()) is null
        && approvals.WaitingFor("mcp__xge__edit", "not json") is null && approvals.WaitingFor("mcp__xge__edit", "{\"text\":\"move\",\"count\":1,\"flag\":true}") is null, "other arguments or tools don't match");
    Check(approvals.Answer(call, ApprovalAnswer.Deny) && !approvals.Answer(call, ApprovalAnswer.Allow) && approvals.Waiting.Count == 0, "one answer only");
    host.Update(1000);
    Check(call.Refusal == CallRefusal.User && runs == 0, "denied");
    Check(approvals.TakeRefusal("mcp__xge__edit", Args(1).ToJsonString()) == CallRefusal.User
        && approvals.TakeRefusal("mcp__xge__edit", Args(1).ToJsonString()) == CallRefusal.None, "the refusal marks one row");

    call = host.Submit(panel, edit, Args(2));
    host.Update(1000);
    approvals.Answer(call, ApprovalAnswer.Allow);
    host.Update(1000);
    Check(call.Result.Result is { IsError: false } && runs == 1 && !approvals.HasRefusals, "allowed once");
    call = host.Submit(panel, edit, Args(3));
    host.Update(1000);
    Check(approvals.Waiting.Count == 1, "Allow asks again next time");

    MCPCall second = host.Submit(panel, edit, Args(4));
    MCPCall other = host.Submit(panel, assets, Args(5));
    host.Update(1000);
    Check(approvals.Waiting.Count == 3, "three waiting");
    approvals.Answer(call, ApprovalAnswer.AllowForTurn);
    host.Update(1000);
    Check(runs == 3 && approvals.Waiting.Count == 1 && approvals.Waiting[0] == other && approvals.AllowedForTurn(CommandKind.SceneEdit), "Allow for This Turn takes the waiting calls of that kind");
    MCPCall more = host.Submit(panel, edit, Args(6));
    host.Update(1000);
    Check(more.Result.IsCompleted && !more.Result.Result.IsError && runs == 4, "and later ones in the turn");
    approvals.EndTurn();
    Check(!approvals.AllowedForTurn(CommandKind.SceneEdit), "the turn's allowance ends with it");
    more = host.Submit(panel, edit, Args(7));
    host.Update(1000);
    Check(approvals.Waiting.Count == 2, "the next turn asks again");

    approvals.Policy = EditPolicy.Allow;
    host.Update(1000);
    Check(approvals.Waiting.Count == 0 && runs == 6, "switching to Allow allows what waits");
    MCPCall free = host.Submit(panel, edit, Args(8));
    host.Update(1000);
    host.Update(1000);
    Check(free.Result.IsCompleted && runs == 7, "Allow doesn't ask");
    approvals.Policy = EditPolicy.Ask;

    host.ApprovalTimeout = TimeSpan.Zero;
    MCPCall late = host.Submit(panel, edit, Args(9));
    host.Update(1000);
    host.Update(1000);
    approvals.Update();
    Check(late.Refusal == CallRefusal.Timeout && approvals.Waiting.Count == 0, "a timed-out call leaves the list");
    Check(approvals.TakeRefusal("edit", Args(9).ToJsonString()) == CallRefusal.Timeout, "timed out, by its short name too");
    host.ApprovalTimeout = TimeSpan.FromMinutes(5);

    MCPCall canceled = host.Submit(panel, edit, Args(10));
    host.Update(1000);
    host.Cancel(panel, "stopped");
    Check(approvals.Waiting.Count == 0 && !approvals.HasRefusals, "a canceled call leaves the list and marks nothing");
    MCPCaller external = new("c1", "Client") { Permissions = MCPProfiles.BuiltIn(MCPProfiles.Default)! };
    MCPCall outside = host.Submit(external, edit, Args(11));
    host.Update(1000);
    approvals.Answer(outside, ApprovalAnswer.Deny);
    host.Answer(outside.Id, false);
    host.Update(1000);
    Check(!approvals.HasRefusals, "only the panel's refusals are kept");

    Conversation chat = new();
    chat.AddUser("move it");
    chat.Apply(new AgentEvent { Kind = AgentEventKind.ToolUse, ToolId = "t1", ToolName = "mcp__xge__edit", Input = "{}" });
    ChatEntry row = chat.Entries[^1];
    chat.SetToolState(row, ToolState.Denied);
    chat.Apply(new AgentEvent { Kind = AgentEventKind.ToolResult, ToolId = "t1", Text = "edit was denied by the user.", IsError = true });
    Check(row.State == ToolState.Denied && row.Result.Contains("denied"), "a denied row stays denied when its result comes");
    Check(Conversation.FromJSON(chat.ToJSON()).Entries[^1].State == ToolState.Denied, "denied is saved");
    chat.SetToolState(row, ToolState.TimedOut);
    Check(Conversation.FromJSON(chat.ToJSON()).Entries[^1].State == ToolState.TimedOut, "timed out is saved");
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

// ui <MCP.json> <connection>: checks the game UI tools against an editor that is running on that project.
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
            if ((string?)body?["result"]?["content"]?.AsArray().ElementAtOrDefault(1)?["data"] is { } image)
            {
                string file = Path.GetFullPath($"{a[i]}-{i}.png");
                File.WriteAllBytes(file, Convert.FromBase64String(image));
                Console.WriteLine($"  image: {file}");
            }
        }
        catch (Exception e)
        {
            Console.WriteLine($"> {a[i]} FAILED {e.Message}");
        }
    }
}

internal sealed class Steps(int count, string? text) : MCPWork
{
    public int Polls;
    public int Disposed;

    public override CallResult? Poll()
    {
        if (++Polls < count)
            return null;
        if (text == "throw")
            throw new InvalidOperationException("boom");
        return new CallResult(false, text == "huge" ? new string('x', CommandHost.MaxResult + 1) : "ok", [1, 2, 3]);
    }

    public override void Dispose() => Disposed++;
}

internal sealed class DenyAll : ICommandPolicy
{
    public Permission Check(MCPCall call) => Permission.Deny;
}
