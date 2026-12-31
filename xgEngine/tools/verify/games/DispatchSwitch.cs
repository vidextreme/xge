// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// Checks that the Dispatch Graph follows the loaded scenes, in play mode and in a built game. The project needs:
//   - Dispatch Graph Main, the project default: Default > Gameplay > AI, and Camera in After Physics
//   - Dispatch Graph Cave: Default > Bats
//   - Scene Town, the start scene, without a graph; scene Cave (e4 sixteen times as GUID) with the graph Cave; scene Attic
//     (f5 sixteen times) with the graph Main and When Added on Retain Current
// Every line starts with [CHECK]; the last one has the totals.

using xg;

namespace DispatchSwitch
{
    public static class Calls
    {
        public static int Thoughts;
        public static int Flights;

        [DispatchGroup("AI")]
        public static void Think(int n) => Thoughts += n;

        [DispatchGroup("Bats")]
        public static void Fly(int n) => Flights += n;
    }

    public sealed class Watcher : Component
    {
        public static bool CallLate;

        // After Physics: the call waits for the AI group of the next frame.
        [Tick, DispatchGroup("Camera")]
        private void Late(float dt)
        {
            if (!CallLate)
                return;
            CallLate = false;
            Dispatch.Call(Calls.Think, 100);
        }
    }

    public static class Steps
    {
        private static readonly ResourceGUID _cave = GUID("e4"), _attic = GUID("f5");
        private static int _frame;
        private static int _checks;
        private static int _failures;
        private static uint _switches;

        private static ResourceGUID GUID(string pair) => ResourceID.TryParse(string.Concat(Enumerable.Repeat(pair, 16)), out ResourceID id) ? id.File : default;

        private static void Check(string what, bool ok)
        {
            _checks++;
            if (!ok)
                _failures++;
            Debug.Log($"[CHECK] {(ok ? "ok  " : "FAIL")} {what}{(ok ? string.Empty : $" (graph {DispatchGraph.InUse}, thoughts {Calls.Thoughts}, flights {Calls.Flights})")}");
        }

        private static (bool Think, bool Fly) RunAtOnce()
        {
            (int thoughts, int flights) = (Calls.Thoughts, Calls.Flights);
            Dispatch.Call(Calls.Think, 1);
            Dispatch.Call(Calls.Fly, 1);
            return (Calls.Thoughts != thoughts, Calls.Flights != flights);
        }

        [GameUpdate]
        private static void Update(float dt)
        {
            _frame++;
            switch (_frame)
            {
                case 5:
                    Actor.Create("Watcher").AddComponent<Watcher>();
                    Check("starts with the project's default", DispatchGraph.InUse is { Name: "Main", Scene: 0 } && DispatchGraph.GetGroups().Count == 4);
                    Check("a call waits for its group and runs at once without one", RunAtOnce() == (false, true));
                    _switches = DispatchGraph.InUse.Switches;
                    break;
                case 9:
                    Check("the waiting call ran", Calls.Thoughts == 1);
                    Watcher.CallLate = true;
                    break;
                case 10:
                    Check("a call from After Physics ran in the next frame", Calls.Thoughts is 1 or 101);
                    break;
                case 12:
                    Check("it ran once", Calls.Thoughts == 101);
                    Watcher.CallLate = true;
                    Check("loads the scene with a graph", SceneLoader.Load(_cave));
                    break;
                case 15:
                    Check("the scene's graph is in use", DispatchGraph.InUse is { Name: "Cave", Scene: not 0 } && DispatchGraph.GetGroups().Any(g => g.Name == "Bats") && !DispatchGraph.GetGroups().Any(g => g.Name == "AI"));
                    Check("a call that waited for a group that is gone ran once", Calls.Thoughts == 201);
                    Check("the other call waits now", RunAtOnce() == (true, false));
                    Check("switched once", DispatchGraph.InUse.Switches == _switches + 1);
                    break;
                case 18:
                    Check("loads a scene that retains the current graph", SceneLoader.Load(_attic));
                    break;
                case 21:
                    Check("Retain Current keeps the graph", DispatchGraph.InUse is { Name: "Cave" } && DispatchGraph.InUse.Switches == _switches + 1);
                    Check("unloads the scene", SceneLoader.Unload(_cave));
                    break;
                case 24:
                    Check("the scene that is left decides", DispatchGraph.InUse is { Name: "Main", Scene: not 0 });
                    Check("unloads it too", SceneLoader.Unload(_attic));
                    break;
                case 27:
                    Check("the project's default is back", DispatchGraph.InUse is { Name: "Main", Scene: 0 } && RunAtOnce() == (false, true));
                    break;
                case 30:
                    Debug.Log($"[CHECK] {_checks} checks, {_failures} failures");
                    break;
            }
        }
    }
}
