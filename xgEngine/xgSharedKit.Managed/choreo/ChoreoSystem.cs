// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    // Every play of this module, updated once a frame after the components, and the breakpoints' hold on them.
    internal static class ChoreoSystem
    {
        internal static readonly List<ChoreoDriver> Drivers = new();
        private static readonly List<ChoreoPlay> _plays = new();
        private static readonly List<ChoreoPlay> _shown = new();
        private static readonly List<(ChoreoPump Pump, Task Task)> _left = new();
        private static int _nextId = 1;
        private static ulong _seed = (ulong)DateTime.UtcNow.Ticks;

        // Asked before a flow starts a node. True holds the flow, and every other one, until Continue. Null in a game.
        internal static Func<ChoreoPlay, ChoreoGraph.Node, bool>? BeforeNode;

        // A breakpoint holds everything.
        internal static bool IsBroken { get; private set; }

        // Keeps a trace of each play for the editor, and the last ended ones readable.
        internal static bool Recording;

        internal static IReadOnlyList<ChoreoPlay> Plays => _plays;
        internal static IReadOnlyList<ChoreoPlay> Shown => _shown;

        internal static ChoreoPlay Create(ChoreoGraph graph, Actor self, ChoreoDriver? driver, bool preview, ulong? seed)
        {
            _seed = unchecked(_seed * 6364136223846793005UL + 1442695040888963407UL);
            return new ChoreoPlay(graph, self, driver, _nextId++, seed ?? _seed, preview, Recording);
        }

        internal static void Begin(ChoreoPlay play)
        {
            _plays.Add(play);
            if (Recording)
            {
                _shown.Add(play);
                Trim();
            }
            play.Begin();
        }

        // Ended plays stay readable until another of the same graph and actor ends.
        private static void Trim()
        {
            for (int i = _shown.Count - 1; i >= 0; i--)
            {
                ChoreoPlay play = _shown[i];
                if (play.IsPlaying)
                    continue;
                for (int later = i + 1; later < _shown.Count; later++)
                    if (_shown[later].Graph.Guid.Equals(play.Graph.Guid) && ReferenceEquals(_shown[later].Self, play.Self))
                    {
                        _shown.RemoveAt(i);
                        break;
                    }
            }
        }

        internal static void ClearShown() => _shown.RemoveAll(p => !p.IsPlaying);

        internal static void Ended(ChoreoPlay play)
        {
            _plays.Remove(play);
            play.Driver?.OnEnded(play);
        }

        internal static bool ShouldHold(ChoreoPlay play, ChoreoGraph.Node node)
        {
            if (IsBroken)
                return true;
            if (BeforeNode is null || !BeforeNode(play, node))
                return false;
            IsBroken = true;
            return true;
        }

        internal static void Continue()
        {
            if (!IsBroken)
                return;
            IsBroken = false;
            foreach (ChoreoPlay play in _plays.ToArray())
            {
                if (IsBroken)
                    return;
                play.ProcessHeld();
            }
        }

        internal static void Adopt(ChoreoPump pump, Task task) => _left.Add((pump, task));

        // owners: only the drivers and plays of these actors. unscaled: for graphs in real time; as deltaTime when left out.
        internal static void Update(float deltaTime, bool previews = false, HashSet<ActorID>? owners = null, float? unscaled = null)
        {
            for (int i = _left.Count - 1; i >= 0; i--)
            {
                _left[i].Pump.Drain();
                if (_left[i].Task.IsCompleted)
                    _left.RemoveAt(i);
            }
            if (IsBroken)
                return;
            if (!previews)
                for (int i = 0; i < Drivers.Count; i++)
                    if (owners is null || (Drivers[i].Actor is { } actor && owners.Contains(actor.ID)))
                        Drivers[i].AutoStart();
            int count = _plays.Count;
            for (int i = 0; i < count && i < _plays.Count; i++)
            {
                ChoreoPlay play = _plays[i];
                if (play.IsPreview != previews || !(previews || play.Self.ActiveInHierarchy) || (owners is not null && !owners.Contains(play.Self.ID)))
                    continue;
                play.Update(DeltaOf(play, deltaTime, unscaled));
                if (i < _plays.Count && !ReferenceEquals(_plays[i], play))
                {
                    i--;
                    count--;
                }
                else if (i >= _plays.Count)
                    break;
            }
        }

        private static float DeltaOf(ChoreoPlay play, float deltaTime, float? unscaled) => play.Graph.Data.Time == ChoreoTime.Unscaled ? unscaled ?? deltaTime : deltaTime;

        internal static void LateUpdate(float deltaTime, bool previews = false, HashSet<ActorID>? owners = null, float? unscaled = null)
        {
            if (IsBroken)
                return;
            foreach (ChoreoPlay play in _plays.ToArray())
                if (play.IsPreview == previews && (previews || play.Self.ActiveInHierarchy) && (owners is null || owners.Contains(play.Self.ID)))
                    play.LateUpdate(DeltaOf(play, deltaTime, unscaled));
        }

        internal static void Clear()
        {
            foreach (ChoreoPlay play in _plays.ToArray())
                play.StopNow();
            foreach ((ChoreoPump pump, Task _) in _left)
                pump.Drain();
            _left.Clear();
            _plays.Clear();
            _shown.Clear();
            Drivers.Clear();
            BeforeNode = null;
            IsBroken = false;
            Recording = false;
            ChoreoBridge.OnBreak = null;
            ChoreoFiles.Edited.Clear();
            ChoreoGraph.ClearCache();
        }
    }
}
