// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;

namespace xg
{
    // The editor's door to the plays and Steps of another module, which has its own copy of this kit. Only .NET's own types
    // cross it: text, numbers, types and delegates. A game never calls it.
    public static class ChoreoBridge
    {
        private static readonly Dictionary<string, HashSet<string>> _breakpoints = new();
        private static bool _breakNext;

        // Called with the play and node id when a breakpoint holds the plays.
        public static Action<int, string>? OnBreak;

        public static int CatalogVersion
        {
            get
            {
                StepCatalog.Refresh();
                return StepCatalog.Version;
            }
        }

        public static void RefreshCatalog() => StepCatalog.Refresh(true);

        // {steps, conditions: [...], signals: [{key, name, values}], problems}
        public static string Catalog()
        {
            JsonArray Infos(IEnumerable<StepInfo> infos) => new(infos.OrderBy(i => i.Category, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
                .Select(info => (JsonNode)new JsonObject
                {
                    ["key"] = info.Key,
                    ["title"] = info.Title,
                    ["category"] = info.Category,
                    ["note"] = info.Note,
                    ["tooltip"] = info.Tooltip,
                    ["icon"] = info.Icon,
                    ["preview"] = info.Preview,
                    ["duration"] = info.Duration,
                    ["givesActor"] = info.GivesActor,
                    ["function"] = info.IsFunction,
                    ["slotType"] = info.SlotKey,
                    ["usesSlot"] = info.UsesSlot,
                    ["sendsSignals"] = info.SendsSignals,
                    ["former"] = new JsonArray(info.FormerKeys.Select(k => (JsonNode?)k).ToArray()),
                    ["params"] = new JsonArray(info.Params.Select(param => (JsonNode)new JsonObject
                    {
                        ["name"] = param.Name,
                        ["label"] = param.Label,
                        ["type"] = param.Type.FullName,
                        ["valueType"] = ChoreoValues.NameOf(param.Type),
                        ["slot"] = param.IsSlot,
                        ["slotType"] = param.SlotType is null ? string.Empty : StepCatalog.KeyOf(param.SlotType),
                        ["default"] = param.IsSlot ? null : ChoreoValues.WriteField(param.Default, param.Type),
                        ["former"] = new JsonArray(param.FormerNames.Select(k => (JsonNode?)k).ToArray()),
                    }).ToArray()),
                }).ToArray());
            return new JsonObject
            {
                ["steps"] = Infos(StepCatalog.Steps),
                ["conditions"] = Infos(StepCatalog.Conditions),
                ["signals"] = new JsonArray(StepCatalog.Signals.Select(type => (JsonNode)new JsonObject
                {
                    ["key"] = StepCatalog.KeyOf(type),
                    ["name"] = type.Name,
                    ["former"] = new JsonArray(type.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => (JsonNode?)a.FullName).ToArray()),
                    ["values"] = new JsonArray(type.GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (JsonNode)new JsonObject
                    {
                        ["name"] = field.Name,
                        ["former"] = new JsonArray(field.GetCustomAttributes<FormerlyNamedAttribute>(false).Select(a => (JsonNode?)a.FullName).ToArray()),
                    }).ToArray()),
                }).ToArray()),
                ["problems"] = new JsonArray(StepCatalog.Problems.Select(p => (JsonNode?)p).ToArray()),
            }.ToJsonString();
        }

        // The type and attributes of a Step's or condition's parameter, for drawing its field.
        public static (Type Type, ICustomAttributeProvider Attributes)? Param(string key, string name, bool condition)
        {
            StepInfo? info = condition ? StepCatalog.FindCondition(key) : StepCatalog.FindStep(key);
            return info?.Param(name) is { } param ? (param.Type, param.Attributes) : null;
        }

        public static Type? ValueType(string name) => ChoreoValues.TypeOf(name);

        public static object? ReadValue(string? json, Type type) =>
            ChoreoValues.Read(json is null ? null : JsonNode.Parse(json), type, SerializedValues.Is(type) ? Activator.CreateInstance(type) : ChoreoValues.Default(type));

        public static string? WriteValue(object? value, Type type) => value is null ? null : ReloadState.WriteValue(value, type, 0)?.ToJsonString();

        // Whether a component type exists here.
        public static bool HasType(string key) => ActorRegistry.FindOwnType(key, false) is not null;

        // The asset as it is being edited; null goes back to the built file.
        public static void SetEdited(string guid, string? json)
        {
            if (json is null)
                ChoreoFiles.Edited.Remove(guid);
            else
                ChoreoFiles.Edited[guid] = json;
            ChoreoGraph.ClearCache();
        }

        public static void SetRecording(bool on)
        {
            ChoreoSystem.Recording = on;
            if (!on)
                ChoreoSystem.ClearShown();
        }

        // ------------------------------------------------------------
        // Plays
        // ------------------------------------------------------------

        // The plays of a graph, running and just ended: [{id, actor, name, state, preview, time}].
        public static string Plays(string graph)
        {
            JsonArray plays = new();
            foreach (ChoreoPlay play in ChoreoSystem.Shown)
                if (play.Graph.Guid.ToString() == graph)
                    plays.Add(new JsonObject
                    {
                        ["id"] = play.Id,
                        ["actor"] = (ulong)play.Self.ID,
                        ["name"] = play.Self.IsValid ? play.Self.Name : "(destroyed)",
                        ["state"] = StateOf(play),
                        ["preview"] = play.IsPreview,
                        ["time"] = play.Time,
                    });
            return plays.ToJsonString();
        }

        private static string StateOf(ChoreoPlay play) =>
            !play.IsPlaying ? play.Outcome.ToString().ToLowerInvariant()
            : ChoreoSystem.IsBroken ? "paused"
            : play.IsStopping ? "winding down"
            : play.IsSuspended ? "suspended"
            : "playing";

        private static ChoreoPlay? Find(int play)
        {
            foreach (ChoreoPlay candidate in ChoreoSystem.Shown)
                if (candidate.Id == play)
                    return candidate;
            return null;
        }

        // Everything the panel shows of a play. The log starts at entry logFrom.
        public static string? Snapshot(int id, int logFrom)
        {
            if (Find(id) is not { Trace: { } trace } play)
                return null;
            JsonObject nodes = new();
            foreach (ChoreoGraph.Node node in play.Source.Nodes)
            {
                ChoreoTrace.NodeTrace traced = trace.Nodes[node.Index];
                ChoreoNodeRun? running = null;
                foreach (ChoreoNodeRun run in play.Runs)
                    if (run.Node == node && run.Open > 0)
                        running = run;
                ChoreoGroup? group = null;
                foreach (ChoreoGroup candidate in play.Groups)
                    if (candidate.Node == node)
                        group = candidate;
                bool held = play.HeldAt == node;
                if (traced.Starts == 0 && traced.Signals.Count == 0 && running is null && group is null && !held && play.JoinArrivals(node.Index) is not { Count: > 0 })
                    continue;
                JsonObject saved = new() { ["starts"] = traced.Starts, ["updates"] = traced.Updates, ["result"] = traced.Result };
                List<(string Name, string Value)> inputs = traced.Inputs;
                if (held && node.Step is { } bound)
                    ChoreoTrace.Fill(inputs = new(), play, node, bound.Slot, play.SlotActors(bound.Slot).ToArray());
                if (running is not null)
                {
                    ChoreoStepRun? part = running.Parts.Find(p => !p.IsOver) ?? running.Parts.LastOrDefault();
                    saved["state"] = part is null ? "running" : part.IsEnding ? "winding down" : play.IsSuspended ? "suspended" : "running";
                    saved["elapsed"] = part?.Elapsed ?? 0.0f;
                    saved["duration"] = Duration(node, part);
                    saved["actedOut"] = part?.ActedOut ?? false;
                    if (part?.Step is { } step && step is not FunctionStep)
                        inputs = new(inputs.Concat(LiveValues(step)));
                }
                else if (group is not null)
                {
                    saved["state"] = play.IsSuspended ? "suspended" : "running";
                    saved["elapsed"] = play.Time - group.Started;
                    saved["progress"] = Progress(group);
                }
                else if (play.JoinArrivals(node.Index) is { Count: > 0 } arrived)
                {
                    saved["state"] = "waiting";
                    saved["progress"] = $"{arrived.Count} of {node.WiresIn} arrived";
                }
                if (held)
                    saved["state"] = "held";
                saved["inputs"] = new JsonArray(inputs.Select(i => (JsonNode)new JsonArray(i.Name, i.Value)).ToArray());
                saved["signals"] = new JsonArray(traced.Signals.Select(s => (JsonNode)new JsonArray(s.Name, s.About)).ToArray());
                nodes[node.Data.Id] = saved;
            }
            JsonObject wires = new();
            foreach (ChoreoGraph.Wire wire in play.Source.Wires)
                if (trace.Wires[wire.Index] is { Count: > 0 } passed)
                    wires[wire.Data.Id] = new JsonArray(passed.Count, passed.Last, passed.About);
            JsonArray log = new();
            for (int i = Math.Max(logFrom, 0); i < trace.Log.Count; i++)
            {
                ChoreoRecord record = trace.Log[i];
                log.Add(new JsonArray(record.Kind.ToString(), record.Time, record.Node, record.Run, record.Detail));
            }
            JsonObject slots = new();
            for (int i = 0; i < play.Source.Slots.Length; i++)
                slots[play.Source.Slots[i].Data.Id] = string.Join(", ", play.SlotActors(i).Where(a => a.IsValid).Select(a => a.Name));
            JsonObject values = new();
            foreach (Blackboard.Cell cell in play.Blackboard.Cells)
                values[cell.Id] = ChoreoValues.Display(cell.Boxed);
            return new JsonObject
            {
                ["id"] = play.Id,
                ["state"] = StateOf(play),
                ["muted"] = play.IsMuted,
                ["suspended"] = play.IsSuspended,
                ["preview"] = play.IsPreview,
                ["time"] = play.Time,
                ["held"] = play.HeldAt?.Data.Id,
                ["nodes"] = nodes,
                ["wires"] = wires,
                ["log"] = log,
                ["logCount"] = trace.Log.Count,
                ["slots"] = slots,
                ["values"] = values,
                ["flows"] = Flows(play),
            }.ToJsonString();
        }

        private static float Duration(ChoreoGraph.Node node, ChoreoStepRun? part)
        {
            if (part is { ActedOut: true })
                return part.ActedFor;
            if (part?.Step is WaitStep wait)
                return wait.Seconds;
            return node.Step?.Info.Duration ?? 0.0f;
        }

        private static string Progress(ChoreoGroup group) => group.Node.Data.Kind switch
        {
            ChoreoNodeKind.Repeat => group.Node.Data.Count > 0 ? $"round {group.Index + 1} of {group.Node.Data.Count}" : $"round {group.Index + 1}",
            ChoreoNodeKind.Parallel => $"waits for {group.Open} of {group.Node.Branches.Length} branches",
            ChoreoNodeKind.Terminus => "waits for its subpage",
            _ => $"branch {group.Index + 1} of {group.Node.Branches.Length}",
        };

        // The [LiveValue] fields and properties of a running Step.
        private static IEnumerable<(string Name, string Value)> LiveValues(IStep step)
        {
            foreach (MemberInfo member in step.GetType().GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (!member.IsDefined(typeof(LiveValueAttribute), true))
                    continue;
                string text;
                try
                {
                    text = ChoreoValues.Display(member is FieldInfo field ? field.GetValue(step) : (member as PropertyInfo)?.GetValue(step));
                }
                catch (Exception e)
                {
                    text = $"threw {(e.InnerException ?? e).GetType().Name}";
                }
                yield return (StepCatalog.Nicify(member.Name), text);
            }
        }

        // What is active, in the order of a tree: [[depth, node, state, elapsed, branch]].
        private static JsonArray Flows(ChoreoPlay play)
        {
            JsonArray rows = new();
            void Under(ChoreoGroup? owner, int depth)
            {
                foreach (ChoreoGroup group in play.Groups)
                    if (group.Outer.Owner == owner)
                    {
                        rows.Add(new JsonArray(depth, group.Node.Data.Id, Progress(group), play.Time - group.Started, BranchOf(group.Outer)));
                        Under(group, depth + 1);
                    }
                foreach (ChoreoNodeRun run in play.Runs)
                    if (run.Open > 0 && run.Scope.Owner == owner)
                    {
                        ChoreoStepRun? part = run.Parts.Find(p => !p.IsOver);
                        string state = part?.IsEnding == true ? "winding down" : ChoreoSystem.IsBroken ? "held by the pause" : play.IsSuspended ? "suspended" : "running";
                        rows.Add(new JsonArray(depth, run.Node.Data.Id, state, part?.Elapsed ?? 0.0f, BranchOf(run.Scope)));
                    }
            }
            Under(null, 0);
            if (play.HeldAt is { } held)
                rows.Add(new JsonArray(0, held.Data.Id, "paused before it starts", 0.0f, string.Empty));
            return rows;
        }

        private static string BranchOf(ChoreoScope scope) => scope.Owner is { } owner && owner.Node.Data.Kind is not (ChoreoNodeKind.Repeat or ChoreoNodeKind.Terminus) ? $"branch {scope.Branch + 1}" : string.Empty;

        // suspend, resume, mute, unmute, stop or stopnow.
        public static bool Command(int id, string command)
        {
            if (Find(id) is not { IsPlaying: true } play)
                return false;
            switch (command)
            {
                case "suspend": play.Suspend(); break;
                case "resume": play.Resume(); break;
                case "mute": play.Mute(); break;
                case "unmute": play.Unmute(); break;
                case "stop": play.Stop(); break;
                case "stopnow":
                    play.StopNow();
                    if (ChoreoSystem.IsBroken)
                        ChoreoSystem.Continue();
                    break;
                default: return false;
            }
            return true;
        }

        // Stops every play at once, when the game stops.
        public static void StopAll()
        {
            foreach (ChoreoPlay play in ChoreoSystem.Plays.ToArray())
                play.StopNow();
            if (ChoreoSystem.IsBroken)
                ChoreoSystem.Continue();
            foreach (ChoreoDriver driver in ChoreoSystem.Drivers)
                driver.ResetStart();
        }

        // Stops the plays of a graph at once, because it is edited.
        public static void StopGraph(string graph)
        {
            foreach (ChoreoPlay play in ChoreoSystem.Plays.ToArray())
                if (play.Graph.Guid.ToString() == graph)
                    play.StopNow();
            if (ChoreoSystem.IsBroken)
                ChoreoSystem.Continue();
        }

        // ------------------------------------------------------------
        // Breakpoints
        // ------------------------------------------------------------

        public static void SetBreakpoints(string graph, string[] nodes)
        {
            if (nodes.Length == 0)
                _breakpoints.Remove(graph);
            else
                _breakpoints[graph] = new HashSet<string>(nodes);
            Hook();
        }

        private static void Hook() => ChoreoSystem.BeforeNode = _breakpoints.Count > 0 || _breakNext ? BeforeNode : null;

        private static bool BeforeNode(ChoreoPlay play, ChoreoGraph.Node node)
        {
            if (!_breakNext && !(_breakpoints.TryGetValue(play.Graph.Guid.ToString(), out HashSet<string>? nodes) && nodes.Contains(node.Data.Id)))
                return false;
            _breakNext = false;
            Hook();
            OnBreak?.Invoke(play.Id, node.Data.Id);
            return true;
        }

        public static bool IsBroken => ChoreoSystem.IsBroken;

        // Plays on. With next, it pauses again at the next node any flow reaches.
        public static void Continue(bool next)
        {
            _breakNext = next;
            Hook();
            ChoreoSystem.Continue();
        }

        // ------------------------------------------------------------
        // Preview
        // ------------------------------------------------------------

        // Previews the graph of the actor's Choreo Driver. Returns the play's id, 0 when it can't start.
        public static int StartPreview(ulong actor, string graph)
        {
            foreach (ChoreoDriver driver in ChoreoSystem.Drivers)
                if (driver.IsAttached && (ulong)driver.ActorID == actor && driver.Graph.Guid.ToString() == graph)
                    return driver.Start(Array.Empty<(string, object?)>(), true, null).Play?.Id ?? 0;
            return 0;
        }

        // Opens a UI Document into a view and plays its graph there. Returns the play's id, 0 when it can't start.
        public static int StartUIPreview(string document, ulong view, float scale) => xg.ui.UIRuntime.StartPreview(document, view, scale)?.Play?.Id ?? 0;
        public static void UIPreviewInput(float x, float y, float wheel, bool down, bool inside, int command) => xg.ui.UIRuntime.PreviewInput(x, y, wheel, down, inside, command);

        // The actors with a Choreo Driver for the graph.
        public static ulong[] DriversOf(string graph) =>
            ChoreoSystem.Drivers.Where(p => p.IsAttached && p.Graph.Guid.ToString() == graph).Select(p => (ulong)p.ActorID).ToArray();

        public static void UpdatePreviews(float deltaTime)
        {
            xg.ui.UIRuntime.BeginPreviews();
            ChoreoSystem.Update(deltaTime, true);
            ChoreoSystem.LateUpdate(deltaTime, true);
            xg.ui.UIRuntime.EndPreviews();
        }

        public static bool StopPreviews()
        {
            bool any = false;
            xg.ui.UIRuntime.StopPreviews();
            foreach (ChoreoPlay play in ChoreoSystem.Plays.ToArray())
                if (play.IsPreview)
                {
                    play.StopNow();
                    any = true;
                }
            if (any && ChoreoSystem.IsBroken)
                ChoreoSystem.Continue();
            return any;
        }
    }
}
