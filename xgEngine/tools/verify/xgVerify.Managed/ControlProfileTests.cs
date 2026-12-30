// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.math;

internal static partial class Program
{
    private enum TestControlID
    {
        Navigate,
        Jump,
        Attack,
        Charge,
    }

    private static unsafe void SetAxis(ref InputStateData state, GamepadAxis axis, float value)
    {
        state.Gamepad0.DeviceId = 7;
        state.GamepadCount = 1;
        fixed (float* axes = state.Gamepad0.Axes)
            axes[(int)axis] = value;
    }

    private static ControlProfileData TestProfileData()
    {
        ControlProfileData data = new() { EnumName = "Tests.TestControlID" };
        ControlBinding stick = ControlBinding.FromPath("Gamepad/LeftStick");
        stick.Processors = "Deadzone(0.2)";
        data.GetOrAdd("Navigate").Bindings.AddRange(new[] { ControlBinding.FromPath("Composite/WASD"), stick });
        data.GetOrAdd("Jump").Bindings.AddRange(new[] { ControlBinding.FromPath("Keyboard/Space"), ControlBinding.FromPath("Gamepad/RightTrigger") });
        ControlBinding hold = ControlBinding.FromPath("Keyboard/E");
        hold.Interaction = ControlInteraction.Hold;
        data.GetOrAdd("Charge").Bindings.Add(hold);
        return data;
    }

    private static void TestControlPaths()
    {
        Check(ControlPath.TryParse("Keyboard/Space", out ControlPath space) && space.Type == ControlBindingType.Button && space.ToString() == "Keyboard/Space", "keyboard path");
        Check(ControlPath.InferType("Gamepad/LeftStick") == ControlBindingType.Axis2D, "stick is 2D");
        Check(ControlPath.InferType("Gamepad/RightTrigger") == ControlBindingType.Axis1D, "trigger is 1D");
        Check(ControlPath.InferType("Mouse/Delta") == ControlBindingType.Axis2D && ControlPath.InferType("Mouse/Left") == ControlBindingType.Button, "mouse paths");
        Check(ControlPath.InferType("Composite/WASD") == ControlBindingType.Composite2D, "composite shortcut");
        Check(!ControlPath.TryParse("Keyboard/Nope", out _) && !ControlPath.TryParse("Space", out _) && !ControlPath.TryParse("Joystick/A", out _), "bad paths");
        foreach (string path in ControlPath.All())
            Check(ControlPath.TryParse(path, out ControlPath parsed) && parsed.ToString().Equals(path, StringComparison.OrdinalIgnoreCase), $"round trip {path}");
        Check(ControlBindingRuntime.ValidateProcessors("Deadzone(0.1), InvertY") is null && ControlBindingRuntime.ValidateProcessors("Wobble") is not null, "processor validation");
    }

    private static void TestControlProfileData()
    {
        ControlProfileData data = TestProfileData();
        string text = data.ToJSON().ToJsonString();
        ControlProfileData? back = ControlProfileData.Parse(text);
        Check(back is not null && back.EnumName == data.EnumName && back.Controls.Count == 3, "data round trip");
        ControlBinding? wasd = back?.Find("Navigate")?.Bindings[0];
        Check(wasd is { Type: ControlBindingType.Composite2D, Name: "WASD" } && wasd.Parts[0] == "Keyboard/W" && wasd.Parts[3] == "Keyboard/D", "composite parts survive");
        Check(back?.Find("Navigate")?.Bindings[1].Processors == "Deadzone(0.2)" && back.Find("Charge")?.Bindings[0].Interaction == ControlInteraction.Hold, "options survive");
        Check(back?.Find("Jump")?.Bindings[1].Scheme == ControlScheme.Gamepad, "scheme inferred from the path");
        Check(ControlProfileData.Parse("not json") is null, "bad text gives null");
    }

    private static void TestControlProfile()
    {
        ControlSystem.Clear();
        ControlProfile<TestControlID> controls = new(TestProfileData());
        controls.Push(ControlMode.Exclusive);
        InputStateData state = new() { Size = (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<InputStateData>() };
        float time = 0.0f;
        int pressed = 0, released = 0;
        List<ControlActionState> actions = new();
        List<ControlActionState> axes = new();
        controls.BindPressed(TestControlID.Jump, () => pressed++);
        controls.BindReleased(TestControlID.Jump, () => released++);
        controls.BindAction(TestControlID.Jump, ctx => actions.Add(ctx.State));
        ControlSubscription axisSub = controls.BindAxis(TestControlID.Navigate, ctx => axes.Add(ctx.State));

        void Step(Action<InputStateData>? change = null)
        {
            state.NextFrame();
            change?.Invoke(state);
            time += 0.1f;
            Input.SetTestState(state);
            ControlSystem.Evaluate(state, time);
        }

        Step(s => { });
        Check(!controls.Down(TestControlID.Jump) && controls.Axis2(TestControlID.Navigate).Length() == 0.0f, "idle");
        state.SetKey(InputKey.Space, true);
        Step();
        Check(controls.Pressed(TestControlID.Jump) && controls.Down(TestControlID.Jump) && pressed == 1, "space presses jump");
        Step();
        Check(!controls.Pressed(TestControlID.Jump) && controls.Down(TestControlID.Jump), "held is not pressed again");
        state.SetKey(InputKey.Space, false);
        Step();
        Check(controls.Released(TestControlID.Jump) && released == 1, "released");
        Check(actions.SequenceEqual(new[] { ControlActionState.OnDown, ControlActionState.OnHeld, ControlActionState.OnUp }), "action states");

        SetAxis(ref state, GamepadAxis.RightTrigger, 0.3f);
        Step();
        Check(!controls.Down(TestControlID.Jump) && MathF.Abs(controls.Axis1(TestControlID.Jump) - 0.3f) < 1e-4f, "light trigger reads as an axis but isn't pressed");
        SetAxis(ref state, GamepadAxis.RightTrigger, 0.8f);
        Step();
        Check(controls.Pressed(TestControlID.Jump) && controls.Value(TestControlID.Jump).Binding == 1, "trigger past the threshold presses jump");
        SetAxis(ref state, GamepadAxis.RightTrigger, 0.0f);
        Step();

        state.SetKey(InputKey.W, true);
        state.SetKey(InputKey.D, true);
        Step();
        Vector2 diagonal = controls.Axis2(TestControlID.Navigate);
        Check(MathF.Abs(diagonal.Length() - 1.0f) < 1e-4f && diagonal.x > 0.0f && diagonal.y > 0.0f, "WASD diagonal is normalized, up is +Y");
        state.SetKey(InputKey.W, false);
        state.SetKey(InputKey.D, false);
        SetAxis(ref state, GamepadAxis.LeftX, 0.1f);
        Step();
        Check(controls.Axis2(TestControlID.Navigate).Length() == 0.0f, "deadzone eats a small stick push");
        SetAxis(ref state, GamepadAxis.LeftX, 0.0f);
        SetAxis(ref state, GamepadAxis.LeftY, -1.0f);
        Step();
        Check(controls.Axis2(TestControlID.Navigate).y > 0.99f, "stick up is +Y");
        SetAxis(ref state, GamepadAxis.LeftY, 0.0f);
        Step();
        Check(axes.Count > 0 && axes[^1] == ControlActionState.OnUp && axes.Count(a => a == ControlActionState.OnDown) == 2, "axis callbacks start and end");
        axisSub.Dispose();
        int before = axes.Count;
        state.SetKey(InputKey.A, true);
        Step();
        state.SetKey(InputKey.A, false);
        Step();
        Check(axes.Count == before, "disposed subscription stops");

        state.SetKey(InputKey.E, true);
        Step();
        Check(!controls.Down(TestControlID.Charge), "hold isn't down at once");
        for (int i = 0; i < 4; i++)
            Step();
        Check(controls.Down(TestControlID.Charge), "hold is down after the hold time");
        state.SetKey(InputKey.E, false);
        Step();

        ControlProfile<TestControlID> menu = new(TestProfileData());
        state.SetKey(InputKey.Space, true);
        using (menu.Push(ControlMode.Exclusive))
        {
            Step();
            Check(menu.Down(TestControlID.Jump) && !controls.Down(TestControlID.Jump), "exclusive profile on top hides the one below");
        }
        Step();
        Check(!controls.Down(TestControlID.Jump) && !menu.IsActive, "a button held while the profile above goes away doesn't count");
        state.SetKey(InputKey.Space, false);
        Step();
        state.SetKey(InputKey.Space, true);
        Step();
        Check(controls.Pressed(TestControlID.Jump), "until it was released");
        using (menu.Push(ControlMode.Shared))
        {
            Step();
            Check(!menu.Down(TestControlID.Jump) && controls.Down(TestControlID.Jump), "nor one that was down before the profile came");
            state.SetKey(InputKey.Space, false);
            Step();
            state.SetKey(InputKey.Space, true);
            Step();
            Check(menu.Down(TestControlID.Jump) && controls.Down(TestControlID.Jump), "shared profile lets the one below read");
        }
        state.SetKey(InputKey.Space, false);
        state.Flags = InputStateFlags.GameBlocked;
        state.SetKey(InputKey.Space, true);
        Step();
        Check(!controls.Down(TestControlID.Jump), "blocked game input reads as released");
        state.Flags = InputStateFlags.None;
        Check(ControlProfile<TestControlID>.IndexOf(TestControlID.Charge) == 3, "enum index");

        state.SetKey(InputKey.Space, false);
        Step();
        ControlProfile named = new(TestProfileData());
        int presses = 0;
        named.BindPressed("Jump", () => presses++);
        using (named.Push(ControlMode.Exclusive))
        {
            Step();
            state.SetKey(InputKey.Space, true);
            Step();
            Check(named.IsPressed("Jump") && ControlSystem.IsPressed("Jump") && !named.IsPressed("Nothing") && presses == 1, "a profile by names, without its enum");
            Step();
            Check(named.IsDown("Jump") && !ControlSystem.IsPressed("Jump") && presses == 1, "pressed for one frame");
        }

        ControlSystem.Clear();
        Input.ClearTestState();
    }
    private static void TestControlProfileAsset()
    {
        xg.editor.ControlMember[] members =
        {
            new("Navigate", Array.Empty<string>(), new[] { "Composite/WASD", "Gamepad/LeftStick" }),
            new("Jump", Array.Empty<string>(), new[] { "Keyboard/Space" }),
            new("Fire", new[] { "Attack" }, new[] { "Mouse/Left" }),
            new("Dash", Array.Empty<string>(), Array.Empty<string>()),
        };
        xg.editor.ControlProfileAsset asset = new() { Meta = new System.Text.Json.Nodes.JsonObject { ["guid"] = "0123456789abcdef0123456789abcdef" } };
        asset.Data.EnumName = "Tests.TestControlID";
        xg.editor.ControlSyncResult first = xg.editor.ControlProfileAsset.Sync(asset.Data, members);
        Check(first.Added.Count == 4 && asset.Data.Find("Navigate")?.Bindings.Count == 2 && asset.Data.Find("Navigate")!.Bindings[0].Type == ControlBindingType.Composite2D, "sync seeds defaults");
        Check(xg.editor.ControlProfileAsset.Problems(asset.Data, members).SequenceEqual(new[] { "Dash has no bindings" }), "unbound id is a problem");

        string json = asset.ToJSON();
        xg.editor.ControlProfileAsset back = xg.editor.ControlProfileAsset.Parse(json);
        Check(back.SameAs(asset) && back.Meta?["guid"]?.GetValue<string>() == "0123456789abcdef0123456789abcdef" && back.Data.EnumName == "Tests.TestControlID", "asset round trip");
        Check(!asset.RuntimeJSON().Contains("guid") && ControlProfileData.Parse(asset.RuntimeJSON())?.Controls.Count == 4, "runtime JSON has no meta");
        back.Meta!["tags"] = new System.Text.Json.Nodes.JsonArray("a");
        Check(back.ContentJSON() == asset.ContentJSON(), "meta edits leave the content alone");

        ControlProfileData old = new() { EnumName = "Tests.TestControlID" };
        old.GetOrAdd("Attack").Bindings.Add(ControlBinding.FromPath("Gamepad/RightTrigger"));
        old.GetOrAdd("Gone").Bindings.Add(ControlBinding.FromPath("Keyboard/G"));
        old.GetOrAdd("Jump").Bindings.Add(ControlBinding.FromPath("Gamepad/South"));
        xg.editor.ControlSyncResult second = xg.editor.ControlProfileAsset.Sync(old, members);
        Check(second.Renamed.SequenceEqual(new[] { ("Attack", "Fire") }) && old.Find("Fire")?.Bindings[0].Path == "Gamepad/RightTrigger", "former name renames and keeps bindings");
        Check(old.Find("Jump")?.Bindings.Count == 1 && old.Find("Jump")!.Bindings[0].Path == "Gamepad/South", "existing entries keep their bindings");
        Check(second.Orphans.SequenceEqual(new[] { "Gone" }) && old.Find("Gone") is not null, "orphans are kept");
        Check(xg.editor.ControlProfileAsset.Problems(old, members).Contains("Gone is not in TestControlID"), "orphan is a problem");
        bool threw = false;
        try { xg.editor.ControlProfileAsset.Parse("{\"version\": 99}"); } catch (InvalidDataException) { threw = true; }
        Check(threw, "newer version refused");

        string root = Path.Combine(Path.GetTempPath(), "xge-controls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const string guid = "0123456789abcdef0123456789abcdef";
            string source = Path.Combine(root, "Player.xck");
            File.WriteAllText(source, json);
            xg.editor.AssetMeta meta = new() { Guid = guid };
            xg.editor.AssetPipeline pipeline = new(Path.Combine(root, "data"));
            xg.editor.PrimitiveAssets.Register(pipeline);
            xg.editor.MeshAssets.Register(pipeline);
            xg.editor.ControlProfileAssets.Register(pipeline);
            xg.editor.AssetBuildRequest request = new(guid, source, null, meta.ImportSettings, meta.ProcessSettings, meta.Items, items =>
            {
                xg.editor.AssetItemUpdate update = xg.editor.AssetItemTable.Update(meta.Items, items);
                meta.Items = update.Items;
                return update;
            });
            xg.editor.AssetBuildResult result = pipeline.Build(request);
            Check(result.Status == xg.editor.AssetBuildStatus.Imported, $"a .xck builds ({result.Status} {result.Error})");
            string? built = pipeline.FindFile(guid, xg.editor.ControlProfileAssets.ProcessedExtension);
            Check(built is not null && Path.GetFileName(Path.GetDirectoryName(built)) == "Controls", "the profile data goes in the Controls folder");
            Check(built is not null && Resources.ValidateChunkFile(File.ReadAllBytes(built)) == ChunkFileStatus.Valid, "the profile data is valid for the native reader");
            Check(meta.Items.Count == 1 && meta.Items[0].Kind == xg.editor.ControlProfileAssets.ItemKind, "one controls item");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
    private static unsafe InputGamepadData TestPad(int deviceId, float leftX = 0.0f, float rightTrigger = 0.0f)
    {
        InputGamepadData pad = new() { DeviceId = deviceId };
        pad.Axes[(int)GamepadAxis.LeftX] = leftX;
        pad.Axes[(int)GamepadAxis.RightTrigger] = rightTrigger;
        return pad;
    }

    private static void TestControlProfileGamepads()
    {
        ControlSystem.Clear();
        ControlProfile<TestControlID> one = new(TestProfileData()) { Gamepad = 0 };
        ControlProfile<TestControlID> two = new(TestProfileData()) { Gamepad = 1, UseKeyboardMouse = false };
        ControlProfile<TestControlID> any = new(TestProfileData());
        one.Push(ControlMode.Shared);
        two.Push(ControlMode.Shared);
        any.Push(ControlMode.Shared);
        InputStateData state = new() { Size = (uint)System.Runtime.CompilerServices.Unsafe.SizeOf<InputStateData>() };
        float time = 0.0f;
        void Step()
        {
            time += 0.1f;
            Input.SetTestState(state);
            ControlSystem.Evaluate(state, time);
            state.NextFrame();
        }

        state.SetGamepad(0, TestPad(11, leftX: -1.0f));
        state.SetGamepad(1, TestPad(12, leftX: 0.5f, rightTrigger: 1.0f));
        Step();
        Check(one.Axis2(TestControlID.Navigate).x < -0.9f && two.Axis2(TestControlID.Navigate).x > 0.3f, "each profile reads its own stick");
        Check(!one.Down(TestControlID.Jump) && two.Pressed(TestControlID.Jump), "only pad 1 pulled its trigger");
        Check(any.Axis2(TestControlID.Navigate).x < -0.9f && any.Down(TestControlID.Jump), "slot -1 still reads every pad");

        state.SetKey(InputKey.Space, true);
        Step();
        Check(one.Down(TestControlID.Jump) && two.Down(TestControlID.Jump), "keyboard reaches player one; player two holds its trigger");
        state.SetGamepad(1, TestPad(12));
        Step();
        Check(one.Down(TestControlID.Jump) && !two.Down(TestControlID.Jump), "player two ignores the keyboard");

        state.SetGamepad(1, default);
        Step();
        Check(Input.GamepadConnected(0) && !Input.GamepadConnected(1) && !two.GamepadConnected && one.GamepadConnected, "a disconnected pad");
        Check(two.Axis2(TestControlID.Navigate).Length() == 0.0f, "a profile whose pad left reads nothing");

        InputGamepadData press = TestPad(13);
        press.Buttons = 1u << (int)GamepadButton.South;
        state.SetGamepad(2, press);
        Input.SetTestState(state);
        Check(Input.JoinPressed(stackalloc int[] { 0 }) == 2 && Input.JoinPressed(stackalloc int[] { 2 }) == -1, "join finds the pad that pressed a button");
        bool threw = false;
        try { one.Gamepad = 4; } catch (ArgumentOutOfRangeException) { threw = true; }
        Check(threw && one.Gamepad == 0, "slots are -1 to 3");
        ControlSystem.Clear();
        Input.ClearTestState();
    }
}
