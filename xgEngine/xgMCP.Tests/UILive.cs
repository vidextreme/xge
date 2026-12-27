// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json.Nodes;

// The game UI tools, called for real on a running editor. The assets go into Assets/UILiveTest, which mustn't exist and is
// deleted at the end; the open scene gets two actors, which are destroyed again.
internal sealed class UILive
{
    private const string Folder = "Assets/UILiveTest";
    private const string Page = Folder + "/Page.xui";
    private const string Look = Folder + "/Look.xut";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private readonly string _url;
    private readonly string _token;
    private readonly string _project;
    private readonly Action<bool, string> _check;

    public UILive(string settingsFile, string connection, Action<bool, string> check)
    {
        JsonObject settings = (JsonObject)JsonNode.Parse(File.ReadAllText(settingsFile))!;
        _token = settings["connections"]!.AsArray().First(c => (string?)c!["id"] == connection || (string?)c["name"] == connection)!["token"]!.GetValue<string>();
        _url = $"http://127.0.0.1:{settings["port"]}/mcp";
        _project = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(settingsFile)))!;
        _check = check;
    }

    public async Task Run()
    {
        string folder = Path.Combine(_project, Folder);
        if (Directory.Exists(folder))
        {
            _check(false, $"{folder} exists already; remove it first");
            return;
        }
        List<string> actors = new();
        try
        {
            await Settled();
            await Catalog();
            await Documents();
            await Designer();
            await Looks();
            await Component(actors);
            await Play();
            await Data(actors);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _check(false, "the live run stopped: " + e.Message);
        }
        finally
        {
            if (((string?)(await Call("project_info", "{}")).Data?["play"] ?? "Edit") != "Edit")
            {
                await Call("play", """{"action":"stop"}""");
                await Until(async () => (string?)(await Call("project_info", "{}")).Data!["play"] == "Edit");
            }
            foreach (string actor in actors)
                await Scene($$$"""{"op":"destroy","actor":"{{{actor}}}"}""");
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
            if (_scripts)
                await Build();
        }
    }

    private async Task Catalog()
    {
        JsonNode types = await Get("type_find", """{"source":"ui"}""");
        _check((int?)types["total"] == 16, "type_find lists the elements");
        JsonNode button = (await Get("type_find", """{"source":"ui","text":"Button"}"""))["types"]!.AsArray().First(t => (string?)t!["name"] == "Button")!;
        _check((string?)button["properties"]?["AnchorX"]?["type"] == "Start|Center|End|Stretch", "type_find tells a property's choices");
    }

    private async Task Documents()
    {
        await Edit($$$"""{"op":"folder","path":"{{{Folder}}}"}""",
            $$$"""{"op":"create","path":"{{{Look}}}"}""",
            $$$"""{"op":"ui_token","path":"{{{Look}}}","token":"Big","type":"Number","value":40}""",
            $$$"""{"op":"ui_style","path":"{{{Look}}}","style":"Button.Live","basedOn":"Button.Main","values":{"FontSize":"$Big"},"states":{"Hover":{"Fill":"#ffffff"}} }""",
            $$$"""{"op":"create","path":"{{{Page}}}"}""",
            $$$"""{"op":"ui_document","path":"{{{Page}}}","theme":"{{{Look}}}","modal":true,"pointer":true}""",
            $$$"""{"op":"ui_slot","path":"{{{Page}}}","slot":"Door","description":"What the page is about"}""",
            Add("Column", "Panel", null, """{"AnchorX":"Center","AnchorY":"Center","WidthMode":"Fixed","Width":500,"Gap":16}"""),
            Add("Button", "First", "Panel", """{"Text":"First","WidthMode":"Fill"}""", "Button.Live"),
            Add("Button", "Second", "Panel", """{"Text":"Second","WidthMode":"Fill"}"""),
            Add("Toggle", "Sound", "Panel", """{"Text":"Sound","WidthMode":"Fill"}"""),
            Add("Slider", "Volume", "Panel", """{"WidthMode":"Fill","Value":0.5}"""),
            Add("Input", "Who", "Panel", """{"WidthMode":"Fill"}"""),
            Add("Button", "Off", "Panel", """{"Text":"Off","WidthMode":"Fill","Enabled":false}"""));
        JsonNode page = await Get("asset_find", $$$"""{"path":"{{{Page}}}"}""");
        _check(Element(page["elements"], "name", "First") is { } first && (string?)first["style"] == "Button.Live" && (string?)page["theme"] == Look, "asset_find reads the document back");
        foreach ((string what, string operation) in new[]
        {
            ("an unknown element type", Add("Nope", "X", null, "{}")),
            ("an unknown property", $$$"""{"op":"ui_element_set","path":"{{{Page}}}","element":"First","values":{"Nope":1}}"""),
            ("a value of the wrong kind", $$$"""{"op":"ui_element_set","path":"{{{Page}}}","element":"First","values":{"FontSize":"big"}}"""),
            ("an unknown token", $$$"""{"op":"ui_element_set","path":"{{{Page}}}","element":"First","values":{"Color":"$Nope"}}"""),
            ("a name twice", Add("Text", "First", null, "{}")),
            ("a parent inside its child", $$$"""{"op":"ui_element_move","path":"{{{Page}}}","element":"Panel","parent":"Panel"}"""),
        })
            _check((await Call("asset_edit", $$$"""{"operations":[{{{operation}}}]}""")).Error, "asset_edit refuses " + what);
        await Settled();
        (bool error, _, bool image) = await Call("view_capture", $$$"""{"ui":"{{{Page}}}","width":640,"height":360,"state":{"First":"Hover"}}""");
        _check(!error && image, "view_capture draws the document");
    }

    // What the UI Designer edits: slots, bindings, events, Follow, nested documents and the types they can name.
    private async Task Designer()
    {
        const string card = Folder + "/Card.xui";
        JsonNode can = await Get("type_find", """{"source":"ui","type":"Transform"}""");
        _check(can["values"]!.AsArray().Any(v => ((string?)v)!.StartsWith("Position")) && ((string?)can["binding"])!.Contains("Transform"), "type_find lists what a binding can read: " + can.ToJsonString()[..Math.Min(can.ToJsonString().Length, 300)]);
        _check((await Call("type_find", """{"source":"ui","type":"NoSuchThing"}""")).Error, "an unknown component is an error");
        await Edit($$$"""{"op":"create","path":"{{{card}}}"}""",
            $$$"""{"op":"ui_slot","path":"{{{card}}}","slot":"Shown"}""",
            $$$"""{"op":"ui_element_add","path":"{{{card}}}","type":"Text","name":"Caption","values":{"Text":"{Shown > Transform.Position.x:0}"} }""");
        await Edit(Add("Document", "Nested", null, """{"Width":300,"Height":80}"""),
            $$$"""{"op":"ui_element_set","path":"{{{Page}}}","element":"Nested","document":"{{{card}}}","slots":{"Shown":"Door"},"overrides":{"Caption":{"FontSize":30} } }""",
            Add("Text", "Where", null, "{}"),
            $$$"""{"op":"ui_element_set","path":"{{{Page}}}","element":"Where","bindings":{"Text":{"from":"Door > Transform.Position.x","fallback":"none","preview":"5"} },"follow":{"slot":"Door","offset":[0,2,0],"hideBehind":true} }""");
        JsonNode where = await Find("Where"), nested = await Find("Nested");
        _check(where["bindings"]?["Text"]?.ToJsonString().Contains("Transform.Position.x") == true && (string?)where["follow"]?["slot"] == "Door", "a binding and Follow read back: " + where.ToJsonString());
        _check((string?)nested["slots"]?["Shown"] == "Door" && nested["overrides"]?.ToJsonString().Contains("30") == true, "a nested document with an override reads back: " + nested.ToJsonString());
        await Edit($$$"""{"op":"ui_slot","path":"{{{Page}}}","slot":"Door","name":"Gate"}""");
        _check((await Find("Where"))["bindings"]!.ToJsonString().Contains("Gate") && (string?)(await Find("Nested"))["slots"]?["Shown"] == "Gate", "renaming a slot keeps its uses");
        await Edit($$$"""{"op":"ui_slot","path":"{{{Page}}}","slot":"Gate","name":"Door"}""");
        foreach ((string what, string set) in new[]
        {
            ("a binding to a slot that isn't there", """ "bindings":{"Text":"Nobody > Transform.Position.x"} """),
            ("an event it doesn't have", """ "events":{"Click":"Door > Transform.Nope"} """),
            ("an override of an element that isn't there", """ "overrides":{"Nope":{"FontSize":30} } """),
        })
            _check((await Call("asset_edit", $$$"""{"operations":[{"op":"ui_element_set","path":"{{{Page}}}","element":"Where",{{{set}}} }]}""")).Error, "asset_edit refuses " + what);
    }

    // What the UI Theme Editor edits: renames keep their uses, states of its own, transitions.
    private async Task Looks()
    {
        await Edit($$$"""{"op":"ui_token","path":"{{{Look}}}","token":"Big","name":"Huge"}""",
            $$$"""{"op":"ui_style","path":"{{{Look}}}","style":"Button.Live","states":{"Low":{"Color":"#ff0000"} },"transition":{"seconds":0.2,"ease":"OutCubic"} }""");
        string text = (await Get("asset_find", $$$"""{"path":"{{{Look}}}"}""")).ToJsonString();
        _check(text.Contains("$Huge") && !text.Contains("$Big"), "renaming a token keeps its uses");
        _check(text.Contains("\"Low\"") && text.Contains("OutCubic"), "a state of its own and a transition read back");
        _check((await Call("asset_edit", $$$"""{"operations":[{"op":"ui_style","path":"{{{Look}}}","style":"Button.Live","values":{"Text":"no"} }]}""")).Error, "a style takes no text");
        _check((await Call("asset_edit", $$$"""{"operations":[{"op":"ui_style","path":"{{{Look}}}","style":"Button.Live","basedOn":"Button.Live"}]}""")).Error, "a style isn't based on itself");
        await Edit($$$"""{"op":"ui_token","path":"{{{Look}}}","token":"Huge","value":44}""");
        await Settled();
    }

    private async Task<JsonNode> Find(string name) => Element((await Get("asset_find", $$$"""{"path":"{{{Page}}}"}"""))["elements"], "name", name)
        ?? throw new InvalidOperationException("the document has no element " + name);

    private async Task Component(List<string> actors)
    {
        JsonNode done = await Scene("""{"op":"create","name":"UILive Door","as":"door"}""",
            """{"op":"create","name":"UILive Page","as":"page"}""",
            $$$"""{"op":"component_add","actor":"$page","component":"UIDocument","fields":{"Document":"{{{Page}}}","Order":900,"Slots":{"Door":"$door"} } }""");
        foreach (string name in new[] { "UILive Door", "UILive Page" })
            actors.Add((await Get("scene_get", $$$"""{"name":"{{{name}}}"}"""))["actors"]!.AsArray().First()!["id"]!.ToString());
        _check(actors.Count == 2, "scene_edit makes the actors " + done.ToJsonString());
        JsonNode? fields = (await Get("scene_get", $$$"""{"actor":"{{{actors[1]}}}"}"""))["components"]!.AsArray().FirstOrDefault(c => ((string?)c!["type"])!.StartsWith("xg.ui.UIDocument"))?["fields"];
        _check((string?)fields?["Document"] == Page && fields!["Slots"]?["Door"]?.ToString() == actors[0], "scene_get shows the document and its slot: " + fields?.ToJsonString());
        _check((await Get("scene_edit", $$$"""{"operations":[{"op":"set","actor":"{{{actors[1]}}}","component":"UIDocument","fields":{"Document":"{{{Look}}}"}}]}"""))["failed"] is not null, "a theme isn't a document");
        await Until(async () => await Id() is not null);
        _check((await Get("ui_get", "{}"))["open"]!.AsArray().Any(d => (string?)d!["asset"] == Page && (bool?)d["preview"] == true), "outside play the Game view shows it as a preview");
        _check((await Call("ui_input", """{"action":"next"}""")).Error, "ui_input needs a running game");
        _check((await Call("play", """{"timeScale":2}""")).Error, "timeScale needs a running game");
    }

    private async Task Play()
    {
        await Get("play", """{"action":"play","timeScale":0.5}""");
        await Until(async () => (await Get("ui_get", "{}"))["open"]!.AsArray().Any(d => (string?)d!["asset"] == Page && (bool?)d["preview"] == false));
        JsonNode status = await Get("ui_get", "{}");
        _check((string?)status["play"] == "Playing" && (double?)status["timeScale"] == 0.5, "play starts with a time scale: " + status.ToJsonString());
        _check((string?)status["cursor"] == "Normal", "a document that wants the pointer frees the cursor");
        JsonNode sound = (await Live("Sound"))!;
        JsonArray rect = sound["rect"]!.AsArray();
        JsonNode at = await Get("ui_get", $$$"""{"document":"{{{Page}}}","at":[{{{(double)rect[0]! + 5}}},{{{(double)rect[1]! + 5}}}]}""");
        _check(((string?)at["element"])?.StartsWith("Sound") == true, "ui_get names the element at a point: " + at.ToJsonString());

        await Send("press", "Sound");
        _check(await Until(async () => (double?)(await Live("Sound"))!["value"] == 1.0), "pressing a Toggle turns it on");
        await Send("press", "Sound");
        _check(await Until(async () => (double?)(await Live("Sound"))!["value"] == 0.0), "and off again");
        await Send("focus", "First");
        _check(await Until(async () => await Focus() == "First"), "focus");
        await Send("down");
        _check(await Until(async () => await Focus() == "Second"), "down goes to the next button");
        await Send("up");
        _check(await Until(async () => await Focus() == "First"), "up goes back");
        await Send("previous", "First");
        _check(await Until(async () => await Focus() is { } last && last != "First" && last != "Off"), "previous wraps around past what is disabled");
        double before = (double)(await Live("Volume"))!["value"]!;
        await Send("right", "Volume");
        _check(await Until(async () => (double)(await Live("Volume"))!["value"]! > before), "right moves a Slider");
        await Send("text", "Who", "Zoë");
        _check(await Until(async () => (string?)(await Live("Who"))!["text"] == "Zoë"), "text goes into an Input");
        _check((bool?)(await Get("ui_get", "{}"))["typing"] == true, "the game knows the player is typing");
        _check((await Call("ui_input", $$$"""{"document":"{{{Page}}}","action":"press","element":"Off"}""")).Error, "a disabled button can't be pressed");
        _check((await Call("ui_input", $$$"""{"document":"{{{Page}}}","action":"press","element":"Nope"}""")).Error, "an unknown element is an error");
        await Get("play", """{"timeScale":0}""");
        _check(await Until(async () => (double?)(await Get("ui_get", "{}"))["timeScale"] == 0.0), "the time scale changes while playing");
        await Send("press", "Sound");
        _check(await Until(async () => (double?)(await Live("Sound"))!["value"] == 1.0), "the UI goes on while the game stands still");
        await Get("play", """{"action":"stop"}""");
        await Until(async () => (string?)(await Get("ui_get", "{}"))["play"] == "Edit");
        _check((double?)(await Get("ui_get", "{}"))["timeScale"] == 1.0, "stop sets the time scale back");
    }

    // A component of the project behind a page: a long list, a two-way value, an event, a text, Follow, and assets that change
    // while the game runs.
    private async Task Data(List<string> actors)
    {
        const string bag = Folder + "/Bag.xui", row = Folder + "/Row.xui";
        File.WriteAllText(Path.Combine(_project, Folder, "UILiveBag.cs"), """
            using System.Collections.Generic;
            using System.Linq;
            using xg;

            public sealed class UILiveItem
            {
                public string Name = string.Empty;
                public int Count;
            }

            [RequireComponent(typeof(Transform))]
            public sealed class UILiveBag : Component
            {
                public List<UILiveItem> Items => _items;
                public float Level = 0.25f;
                public int Pressed;
                public bool Low => Level < 0.5f;
                private readonly List<UILiveItem> _items = Enumerable.Range(0, 500).Select(i => new UILiveItem { Name = $"Item {i}", Count = i }).ToList();

                public void Press()
                {
                    Pressed++;
                    Actor!.GetComponent<Transform>()!.LocalPosition = new xg.math.Vector3(1.0f, 0.0f, 0.0f);
                }
                public void Take(UILiveItem item) => _items.Remove(item);
            }
            """);
        _scripts = true;
        await Build();
        string Bag(string type, string name, string rest) => $$$"""{"op":"ui_element_add","path":"{{{bag}}}","type":"{{{type}}}","name":"{{{name}}}",{{{rest}}} }""";
        await Edit($$$"""{"op":"create","path":"{{{row}}}"}""",
            $$$"""{"op":"ui_slot","path":"{{{row}}}","slot":"Item","kind":"item","type":"UILiveItem"}""",
            $$$"""{"op":"ui_element_add","path":"{{{row}}}","type":"Text","name":"Line","values":{"Text":"{Item > Name} x{Item > Count}"} }""",
            $$$"""{"op":"create","path":"{{{bag}}}"}""");
        await Edit(Bag("List", "Rows", $$$""" "document":"{{{row}}}","values":{"X":20,"Y":20,"Width":400,"Height":300,"ItemSize":30},"bindings":{"Items":"Self > UILiveBag.Items"} """),
            Bag("Slider", "Level", """ "values":{"X":500,"Y":20,"Width":300,"Height":30},"bindings":{"Value":{"from":"Self > UILiveBag.Level","twoWay":true},"State.Low":"Self > UILiveBag.Low"} """),
            Bag("Button", "Press", """ "values":{"X":500,"Y":80,"Width":300,"Height":50,"Text":"Pressed {Self > UILiveBag.Pressed}"},"events":{"Click":"Self > UILiveBag.Press"} """),
            Bag("Text", "Tag", """ "values":{"Text":"Over it"},"follow":{"slot":"Self","offset":[0,1,0]} """));
        await Scene("""{"op":"create","name":"UILive Bag","as":"bag"}""",
            """{"op":"component_add","actor":"$bag","component":"UILiveBag"}""",
            $$$"""{"op":"component_add","actor":"$bag","component":"UIDocument","fields":{"Document":"{{{bag}}}","Order":950} }""");
        actors.Add((await Get("scene_get", """{"name":"UILive Bag"}"""))["actors"]!.AsArray().First()!["id"]!.ToString());
        await Settled();
        await Get("play", """{"action":"play"}""");
        async Task<JsonArray> Shown() => (await Get("ui_get", $$$"""{"document":"{{{bag}}}","limit":500}"""))["elements"]!.AsArray();
        async Task<JsonNode> One(string name) => (await Shown()).First(e => (string?)e!["path"] == name)!;
        await Until(async () => (await Get("ui_get", "{}"))["open"]!.AsArray().Any(d => (string?)d!["asset"] == bag && (bool?)d["preview"] == false));
        async Task<string[]> Lines() => (await Shown()).Where(e => ((string?)e!["path"])!.EndsWith("/Line")).Select(e => (string?)e!["text"] ?? string.Empty).ToArray();
        _check(await Until(async () => (await Lines()).Contains("Item 0 x0")), "a list shows its items");
        _check((int?)(await One("Rows"))["items"] == 500 && (await Lines()).Length is > 9 and < 20, $"only the rows in view are made: {(await Lines()).Length}");
        await Get("ui_input", $$$"""{"document":"{{{bag}}}","action":"scroll","element":"Rows","to":[0,6000]}""");
        _check(await Until(async () => (await Lines()).Contains("Item 205 x205") && !(await Lines()).Contains("Item 0 x0")), "scrolling makes other rows: " + string.Join(", ", await Lines()));
        _check(await Until(async () => (await Lines()).Length < 20 && (double)(await One("Rows"))["scroll"]![1]! == 6000.0), $"and drops the ones out of view: {(await Lines()).Length}, " + (await One("Rows")).ToJsonString());
        _check((double)(await One("Level"))["value"]! == 0.25, "a slider shows the value it is bound to");
        await Get("ui_input", $$$"""{"document":"{{{bag}}}","action":"right","element":"Level"}""");
        _check(await Until(async () => (double)(await One("Level"))["value"]! > 0.25) && await Until(async () => (double?)Field(await Get("scene_get", $$$"""{"actor":"{{{actors[^1]}}}"}"""), "UILiveBag", "Level") > 0.25), "and writes back what the player sets");
        JsonArray before = (await One("Tag"))["rect"]!.AsArray();
        await Get("ui_input", $$$"""{"document":"{{{bag}}}","action":"press","element":"Press"}""");
        _check(await Until(async () => (string?)(await One("Press"))["text"] == "Pressed 1"), "a click calls the method and the text follows: " + (string?)(await One("Press"))["text"]);
        _check(await Until(async () => (double)(await One("Tag"))["rect"]![0]! != (double)before[0]!), "Follow moves with the actor: " + before.ToJsonString() + " " + (await One("Tag"))["rect"]!.ToJsonString());

        double width = (double)(await One("Press"))["rect"]![2]!;
        await Edit($$$"""{"op":"ui_element_set","path":"{{{bag}}}","element":"Press","values":{"Width":360} }""");
        _check(await Until(async () => (double)(await One("Press"))["rect"]![2]! == width + 60.0, 10.0), "a changed document shows in the running game");
        _check((string?)(await One("Press"))["text"] == "Pressed 1", "and keeps its values");
        await Get("play", """{"action":"stop"}""");
        await Until(async () => (string?)(await Get("ui_get", "{}"))["play"] == "Edit");
    }

    private bool _scripts;

    private static JsonNode? Field(JsonNode actor, string component, string field) =>
        actor["components"]!.AsArray().FirstOrDefault(c => ((string?)c!["type"])!.StartsWith(component))?["fields"]?[field];

    private async Task Build()
    {
        await Settled();
        JsonNode job = await Get("scripts_build", """{"force":true}""");
        JsonNode? state = null;
        await Until(async () => (string?)(state = await Get("job_status", $$$"""{"job":{{{job["job"]}}} }"""))["state"] is "Done" or "Failed", 60.0);
        _check((string?)state!["state"] == "Done" && (int?)state["errors"] is null or 0, "the scripts build: " + (string?)state["message"]);
        await Settled();
    }

    private static string Add(string type, string name, string? parent, string values, string? style = null)
    {
        JsonObject operation = new() { ["op"] = "ui_element_add", ["path"] = Page, ["type"] = type, ["name"] = name, ["values"] = JsonNode.Parse(values) };
        if (parent is not null)
            operation["parent"] = parent;
        if (style is not null)
            operation["style"] = style;
        return operation.ToJsonString();
    }

    private static JsonNode? Element(JsonNode? list, string key, string name) => list?.AsArray().FirstOrDefault(e => (string?)e![key] == name);

    private async Task<string?> Id() => (await Get("ui_get", "{}"))["open"]!.AsArray().FirstOrDefault(d => (string?)d!["asset"] == Page)?["id"]?.ToString();

    private async Task<JsonNode?> Live(string name) =>
        (await Get("ui_get", $$$"""{"document":"{{{Page}}}"}"""))["elements"]!.AsArray().FirstOrDefault(e => ((string?)e!["path"])!.Split('/')[^1] == name);

    private async Task<string?> Focus() => (string?)(await Get("ui_get", "{}"))["focus"]?["name"];

    private async Task Send(string action, string? element = null, string? text = null)
    {
        JsonObject arguments = new() { ["document"] = Page, ["action"] = action };
        if (element is not null)
            arguments["element"] = element;
        if (text is not null)
            arguments["text"] = text;
        await Get("ui_input", arguments.ToJsonString());
    }

    private async Task<JsonNode> Edit(params string[] operations)
    {
        JsonNode result = await Get("asset_edit", $$$"""{"operations":[{{{string.Join(",", operations)}}}]}""");
        _check((int?)result["done"] == operations.Length && result["issues"] is null, "asset_edit: " + result.ToJsonString());
        return result;
    }

    private Task<JsonNode> Scene(params string[] operations) => Get("scene_edit", $$$"""{"operations":[{{{string.Join(",", operations)}}}]}""");

    private async Task<JsonNode> Get(string tool, string arguments)
    {
        (bool error, JsonNode? data, _) = await Call(tool, arguments);
        return !error && data is not null ? data : throw new InvalidOperationException($"{tool} {arguments}: {data?.ToJsonString()}");
    }

    private async Task Settled()
    {
        if (!await Until(async () => (int?)(await Get("project_info", "{}"))["buildsPending"] is null or 0, 40.0))
            throw new InvalidOperationException("the project never finished building");
    }

    private static async Task<bool> Until(Func<Task<bool>> done, double seconds = 5.0)
    {
        for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end; await Task.Delay(50))
            if (await done())
                return true;
        return false;
    }

    private async Task<(bool Error, JsonNode? Data, bool Image)> Call(string tool, string arguments)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, _url);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _token);
        request.Content = new StringContent($$$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"{{{tool}}}","arguments":{{{arguments}}}}}""", Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await _http.SendAsync(request);
        JsonNode? result = JsonNode.Parse(await response.Content.ReadAsStringAsync())?["result"];
        if (result?["content"] is not JsonArray content)
            return (true, null, false);
        string text = content.Select(c => (string?)c!["text"]).FirstOrDefault(t => t is not null) ?? "{}";
        JsonNode? data;
        try
        {
            data = JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            data = JsonValue.Create(text);
        }
        return ((bool?)result["isError"] == true, data, content.Any(c => (string?)c!["type"] == "image"));
    }
}
