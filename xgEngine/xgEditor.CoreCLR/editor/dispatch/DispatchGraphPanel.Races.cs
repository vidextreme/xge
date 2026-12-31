// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // The panel's Race Check card: what the check found in the functions of Parallel groups.
    public sealed partial class DispatchGraphPanel
    {
        private readonly List<DispatchRace> _races = new();
        private long _racesAt;
        private int _raceChecked;

        private void DrawRaces()
        {
            if (!DispatchGraph.RaceCheck || !InUse)
                return;
            if (Environment.TickCount64 - _racesAt >= 200)
            {
                _racesAt = Environment.TickCount64;
                _raceChecked = DispatchGraph.ReadRaces(_races);
            }
            bool found = _races.Count > 0;
            using (Gui.Card("##dg_races", "Race Check", found ? Icon.Warning : Icon.Search, null, found ? Style.Color(StyleColor.IconWarning) : AccentIcon))
            {
                if (!found)
                    Wrapped(_raceChecked > 0 ? $"{(_raceChecked == 1 ? "1 function" : $"{_raceChecked} functions")} checked, nothing found."
                        : Draft.Groups.Any(g => g.Parallel && g.Enabled) ? "Checks one function of a Parallel group at a time while the game plays." : "No group is Parallel, so there is nothing to check.");
                foreach (DispatchRace race in _races)
                    Wrapped($"{race.Function} {race.Text}");
            }
            Gui.Space(2.0f);
        }
    }
}
