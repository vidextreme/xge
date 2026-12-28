// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.Loader;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The editor's door to Choreo Graphs where they play: the project's scripts have their own copy of the shared kit, so
    // their Steps, plays and Choreo Drivers are reached through that copy's xg.ChoreoBridge. Without scripts it is the
    // editor's own copy. Drop lets go of everything before the scripts unload.
    public static class ChoreoScripts
    {
        private sealed class Door
        {
            public Type Bridge = null!;
            public Func<int> CatalogVersion = null!;
            public Func<string> Catalog = null!;
            public Func<string, Type?> ValueType = null!;
            public Func<string?, Type, object?> ReadValue = null!;
            public Func<object?, Type, string?> WriteValue = null!;
            public Action<string, string?> SetEdited = null!;
            public Action<bool> SetRecording = null!;
            public Func<string, string> Plays = null!;
            public Func<int, int, string?> Snapshot = null!;
            public Func<int, string, bool> Command = null!;
            public Action<string> StopGraph = null!;
            public Action StopAll = null!;
            public Action<string, string[]> SetBreakpoints = null!;
            public Func<bool> IsBroken = null!;
            public Action<bool> Continue = null!;
            public Func<ulong, string, int> StartPreview = null!;
            public Func<string, ulong, float, int> StartUIPreview = null!;
            public Action<float, float, float, bool, bool, int> UIPreviewInput = null!;
            public Func<string, ulong[]> DriversOf = null!;
            public Action<float> UpdatePreviews = null!;
            public Func<bool> StopPreviews = null!;
        }

        private static Door? _door;
        private static ChoreoCatalog? _catalog;
        private static int _catalogVersion = -1;

        // Changes when the scripts were loaded again: whatever was sent through the door has to be sent again.
        public static int Generation { get; private set; }

        // A breakpoint holds the plays: the play and the node.
        public static event Action<int, string>? Broke;

        public static ChoreoCatalog Catalog
        {
            get
            {
                Door door = Open();
                int version = door.CatalogVersion();
                if (_catalog is null || version != _catalogVersion)
                {
                    _catalogVersion = version;
                    _catalog = ChoreoCatalog.Parse(door.Catalog());
                    CatalogChanges++;
                }
                return _catalog;
            }
        }

        // Goes up each time Catalog holds something new.
        public static int CatalogChanges { get; private set; }

        // Before the scripts unload.
        public static void Drop()
        {
            if (_door is not null)
                _door.Bridge.GetField("OnBreak")!.SetValue(null, null);
            _door = null;
            _catalog = null;
            _catalogVersion = -1;
            Generation++;
        }

        private static Door Open()
        {
            if (_door is not null)
                return _door;
            Assembly own = typeof(ChoreoBridge).Assembly;
            Assembly kit = ProjectService.ScriptContext?.Assemblies.FirstOrDefault(a => a.GetName().Name == own.GetName().Name) ?? own;
            Type bridge = kit.GetType(typeof(ChoreoBridge).FullName!, true)!;
            T Get<T>(string name) where T : Delegate => bridge.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!.CreateDelegate<T>();
            _door = new Door
            {
                Bridge = bridge,
                CatalogVersion = bridge.GetProperty(nameof(ChoreoBridge.CatalogVersion))!.GetMethod!.CreateDelegate<Func<int>>(),
                Catalog = Get<Func<string>>(nameof(ChoreoBridge.Catalog)),
                ValueType = Get<Func<string, Type?>>(nameof(ChoreoBridge.ValueType)),
                ReadValue = Get<Func<string?, Type, object?>>(nameof(ChoreoBridge.ReadValue)),
                WriteValue = Get<Func<object?, Type, string?>>(nameof(ChoreoBridge.WriteValue)),
                SetEdited = Get<Action<string, string?>>(nameof(ChoreoBridge.SetEdited)),
                SetRecording = Get<Action<bool>>(nameof(ChoreoBridge.SetRecording)),
                Plays = Get<Func<string, string>>(nameof(ChoreoBridge.Plays)),
                Snapshot = Get<Func<int, int, string?>>(nameof(ChoreoBridge.Snapshot)),
                Command = Get<Func<int, string, bool>>(nameof(ChoreoBridge.Command)),
                StopAll = Get<Action>(nameof(ChoreoBridge.StopAll)),
                StopGraph = Get<Action<string>>(nameof(ChoreoBridge.StopGraph)),
                SetBreakpoints = Get<Action<string, string[]>>(nameof(ChoreoBridge.SetBreakpoints)),
                IsBroken = bridge.GetProperty(nameof(ChoreoBridge.IsBroken))!.GetMethod!.CreateDelegate<Func<bool>>(),
                Continue = Get<Action<bool>>(nameof(ChoreoBridge.Continue)),
                StartPreview = Get<Func<ulong, string, int>>(nameof(ChoreoBridge.StartPreview)),
                StartUIPreview = Get<Func<string, ulong, float, int>>(nameof(ChoreoBridge.StartUIPreview)),
                UIPreviewInput = Get<Action<float, float, float, bool, bool, int>>(nameof(ChoreoBridge.UIPreviewInput)),
                DriversOf = Get<Func<string, ulong[]>>(nameof(ChoreoBridge.DriversOf)),
                UpdatePreviews = Get<Action<float>>(nameof(ChoreoBridge.UpdatePreviews)),
                StopPreviews = Get<Func<bool>>(nameof(ChoreoBridge.StopPreviews)),
            };
            Action<int, string> broke = (play, node) => Broke?.Invoke(play, node);
            bridge.GetField(nameof(ChoreoBridge.OnBreak))!.SetValue(null, broke);
            return _door;
        }

        // The live type and attributes of a Step's or condition's value.
        public static (Type Type, ICustomAttributeProvider Attributes)? Param(string key, string name, bool condition) =>
            ((Type, ICustomAttributeProvider)?)Open().Bridge.GetMethod(nameof(ChoreoBridge.Param))!.Invoke(null, new object[] { key, name, condition });

        public static Type? ValueType(string name) => Open().ValueType(name);
        public static object? ReadValue(string? json, Type type) => Open().ReadValue(json, type);
        public static string? WriteValue(object? value, Type type) => Open().WriteValue(value, type);
        public static void SetEdited(string guid, string? json) => Open().SetEdited(guid, json);
        public static void SetRecording(bool on) => Open().SetRecording(on);
        public static string Plays(string graph) => Open().Plays(graph);
        public static string? Snapshot(int play, int logFrom) => Open().Snapshot(play, logFrom);
        public static bool Command(int play, string command) => Open().Command(play, command);
        public static void StopAll() => Open().StopAll();
        public static void StopGraph(string graph) => Open().StopGraph(graph);
        public static void SetBreakpoints(string graph, string[] nodes) => Open().SetBreakpoints(graph, nodes);
        public static bool IsBroken => Open().IsBroken();
        public static void Continue(bool next) => Open().Continue(next);
        public static int StartPreview(ulong actor, string graph) => Open().StartPreview(actor, graph);
        public static int StartUIPreview(string document, ulong view, float scale) => Open().StartUIPreview(document, view, scale);
        public static void UIPreviewInput(float x, float y, float wheel, bool down, bool inside, int command) => Open().UIPreviewInput(x, y, wheel, down, inside, command);
        public static ulong[] DriversOf(string graph) => Open().DriversOf(graph);
        public static void UpdatePreviews(float deltaTime) => Open().UpdatePreviews(deltaTime);
        public static bool StopPreviews() => Open().StopPreviews();
    }
}
