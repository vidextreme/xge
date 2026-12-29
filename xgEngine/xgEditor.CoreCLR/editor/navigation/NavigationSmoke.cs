// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook XG_NAVIGATION_TEST=<step>,...: from frame 200, one after the other. scene:<Assets/...xcs> opens it; bake bakes
    // every Nav Surface and waits until the files are set; log writes what each surface, link and selected agent says;
    // select:<actor>; target:<x>/<y>/<z> places the selected agent's test target;
    // move:<x>/<y>/<z> moves the selected actor; save saves the scene; play:<seconds>
    // plays that long and logs the agents each second; stop; wait:<frames>. Lines start with [NavigationTest].
    internal static class NavigationSmoke
    {
        private static readonly string? _hook = Environment.GetEnvironmentVariable("XG_NAVIGATION_TEST");
        private static readonly Queue<string> _steps = new((_hook ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        private static int _frame;
        private static int _wait;
        private static bool _baking;
        private static bool _done;
        private static double _until;
        private static double _next;

        public static void Update()
        {
            if (_hook is null || ++_frame < 200 || _wait-- > 0)
                return;
            _wait = 0;
            if (_baking)
            {
                if (!NavigationBaker.IsIdle)
                    return;
                _baking = false;
                _wait = 30;
                return;
            }
            if (_until > 0.0)
            {
                if (PlayMode.Time >= _next)
                {
                    _next += 1.0;
                    LogAgents();
                }
                if (PlayMode.Time < _until)
                    return;
                _until = 0.0;
            }
            if (!_steps.TryDequeue(out string? step))
            {
                if (!_done)
                    Log("done");
                _done = true;
                return;
            }
            string value = step.Contains(':') ? step[(step.IndexOf(':') + 1)..] : string.Empty;
            switch (step.Split(':')[0])
            {
            case "scene":
                Log($"open {value}: {SceneManager.Open(value)}");
                _wait = 120;
                break;
            case "bake":
                NavigationCommands.Bake();
                _baking = true;
                break;
            case "log":
                LogScene();
                break;
            case "select":
                ComponentData.All<TransformData>(out ReadOnlySpan<ActorID> owners);
                foreach (ActorID owner in owners)
                    if (ActorTree.GetName(owner) == value)
                        Selection.Set(owner);
                _wait = 10;
                break;
            case "target":
                float[] at = Array.ConvertAll(value.Split((char)47), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
                NavPathTest.SetTarget(Selection.ActiveActor, new Vector3(at[0], at[1], at[2]));
                _wait = 10;
                break;
            case "move":
                float[] place = Array.ConvertAll(value.Split((char)47), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
                Transform.Of(Selection.ActiveActor).Position = new Vector3(place[0], place[1], place[2]);
                _wait = 90;
                break;
            case "save":
                Log($"save: {SceneManager.Save()}");
                _wait = 60;
                break;
            case "play":
                PlayMode.Play();
                _until = double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                _next = 1.0;
                break;
            case "stop":
                PlayMode.Stop();
                _wait = 60;
                break;
            case "wait":
                _wait = int.Parse(value);
                break;
            }
        }

        private static void Log(string text) => Debug.Log("[NavigationTest] " + text);

        private static void LogScene()
        {
            foreach (ActorID surface in NavigationBaker.Surfaces())
            {
                NavmeshInfo info = Navigation.GetInfo(Navigation.SurfaceNavmesh(surface));
                string guid = ComponentData.Get<NavSurfaceData>(surface).Navmesh.ToString();
                Log($"{ActorTree.GetName(surface)}: {info.State}, {info.TileCount} tile(s), {info.PolygonCount} polygons, {NavigationBaker.OutOfDate(surface) ?? "up to date"}, asset {ProjectService.Assets?.PathOf(guid) ?? "none"}");
            }
            ComponentData.AllActive<NavLinkData>(out ReadOnlySpan<ActorID> links);
            foreach (ActorID link in links)
                Log($"{ActorTree.GetName(link)}: connected {NavLinkEditor.State(link, out _)}");
            if (NavPathTest.TryGetAgent(out ActorID agent, out NavAgentData data))
            {
                (string text, _, string? note) = NavPathTest.Result(agent, data);
                NavPath path = NavPathTest.Path;
                Log(FormattableString.Invariant($"{ActorTree.GetName(agent)}: {text}, {path.Count} corners, {path.Length:0.00} m, cost {path.Cost:0.00}, {path.LinkCount} link(s) {note}"));
            }
        }

        private static void LogAgents()
        {
            ComponentData.AllActive<NavAgentData>(out ReadOnlySpan<ActorID> agents);
            foreach (ActorID agent in agents)
            {
                Vector3 p = Transform.Of(agent).Position;
                Log(FormattableString.Invariant($"{PlayMode.Time:0.0} s {ActorTree.GetName(agent)}: {Navigation.StatusOf(agent)} at ({p.x:0.00}, {p.y:0.00}, {p.z:0.00})"));
            }
            Log($"rebuilding {Navigation.IsRebuilding}");
        }
    }
}
