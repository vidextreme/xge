// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // A group of cards a host adds to the left column, with a tab of its own between Step Assets and Tags.
    internal sealed record ChoreoHostCards(string Tooltip, Icon Icon, Color32 Color, Action Draw);

    // Something of the host dragged over the page: its name, and the value for the Step parameters that take it.
    internal sealed record ChoreoHostDrag(string Name, Icon Icon, Color32 Color, string Value, Func<ChoreoParamDesc, bool> Takes);

    internal sealed record ChoreoHostPreview(string Where, string? Problem, Func<int> Start);

    // A button at the end of the toolbar that opens what the graph belongs to.
    internal sealed record ChoreoHostLink(string Label, Icon Icon, Color32 Color, string Tooltip, Action Open);

    // What the asset a graph belongs to adds to a ChoreoGraphView.
    internal interface IChoreoGraphHost
    {
        IReadOnlyList<ChoreoHostCards> Cards { get; }
        // Categories of Steps that come first in the Create menu.
        IReadOnlyList<string> FirstCategories { get; }
        // Another tab of the lower area; null = none.
        string? LowerTab { get; }
        void DrawLowerTab(Vector2 size);
        // Values of Steps that name something of the host, for what is dragged from its cards: null when it isn't the host's.
        ChoreoHostDrag? Dragged { get; }
        // What the graph is previewed on, and why it can't be now; null = on an actor with a Choreo Driver.
        ChoreoHostPreview? Preview { get; }
        ChoreoHostLink? Link { get; }
    }
}
