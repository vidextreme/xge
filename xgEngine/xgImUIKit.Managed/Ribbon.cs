// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.imui
{
    // Side of the host panel's dock the ribbon is on. Auto follows the panel's dock placement.
    public enum RibbonSide
    {
        Auto = 0,
        Left,
        Right,
        Top,
        Bottom,
    }

    public enum RibbonItemStyle
    {
        // Full-width row (vertical) or column entry (horizontal): icon and label.
        Wide = 0,
        // Square icon-only cell; consecutive icon items pack into a grid.
        Icon,
    }

    public sealed class RibbonItem
    {
        public string Label { get; set; } = "";
        public string? Tooltip { get; set; }
        public Icon Icon { get; set; }
        public Color32? IconColor { get; set; }
        // Custom glyph drawn instead of Icon: (painter, icon rect, color).
        public Action<Painter, Rect, Color32>? DrawIcon { get; set; }
        public RibbonItemStyle Style { get; set; }
        public Func<bool>? IsEnabled { get; set; }
        public Func<bool>? IsToggled { get; set; }
        // Hidden items take no space; null = always visible.
        public Func<bool>? IsVisible { get; set; }
        // Free-form immediate GUI drawn in place of a button, spanning the card width (layout calls, a column). Its height
        // is the content height measured on the previous frame, so it settles one frame after it appears or grows.
        public Action? OnGUI { get; set; }
        // Shows a small dot in the corner: the item has options.
        public bool HasOptions { get; set; }
        // Corner marker drawn by ToggleButton.Dot: Check for a toggle, Radio for one choice in a group. Wins over
        // HasOptions.
        public ToggleDot Dot { get; set; }
        public Action? Clicked { get; set; }
        // In a compact palette the item is an icon cell that shows the full control in a flyout on hover instead of
        // running it. GUI entries always behave this way.
        public bool NonCompact { get; set; }
        // The NonCompact cell's icon in a compact palette; none = Icon/DrawIcon.
        public Icon CompactIcon { get; set; }
        public Color32? CompactIconColor { get; set; }
        public Action<Painter, Rect, Color32>? DrawCompactIcon { get; set; }
        // The keyboard shortcut's text ("Ctrl+G"), read every frame: drawn small at the bottom-right and added to the
        // tooltip. Null or empty = none.
        public Func<string?>? Shortcut { get; set; }
        // Names what the item acts on after its label, read every frame. Its tooltip, if any, replaces Tooltip.
        public Func<NameHint?>? Hint { get; set; }

        internal float GuiHeight { get; set; } = 22.0f;
        internal bool IsCell => OnGUI == null && Style == RibbonItemStyle.Icon;
        internal bool IsNonCompact => NonCompact || OnGUI != null;
    }

    public sealed class RibbonGroup
    {
        private string? _key;

        public string Name { get; set; } = "";
        // Stable id of the group across rebuilds (a host's layout key); defaults to Name.
        public string Key { get => _key ?? Name; set => _key = value; }
        // The group is shown in its own palette window (Ribbon.DrawPalette); the ribbon keeps a placeholder card.
        public bool Detached { get; set; }
        public string? Tooltip { get; set; }
        public bool Collapsed { get; set; }
        // Cells per row for runs of icon items; the subgroup keeps this shape in every layout.
        public int IconColumns { get; set; } = 4;
        // Card width when the ribbon is horizontal (docked top or bottom).
        public float Width { get; set; } = 150.0f;
        public List<RibbonItem> Items { get; } = new();

        internal List<RibbonItem> Visible { get; } = new();

        internal void RefreshVisible()
        {
            Visible.Clear();
            foreach (RibbonItem item in Items)
                if (item.IsVisible?.Invoke() ?? true)
                    Visible.Add(item);
        }
    }

    // Per-window state of a palette drawn with Ribbon.DrawPalette (one per palette window).
    public sealed class RibbonPaletteState
    {
        internal bool Revealed;
        internal RibbonItem? Flyout;
        internal Rect FlyoutAnchor;
        internal bool FlyoutOpen;
        internal bool FlyoutHovered;
        internal long FlyoutCloseAt;
        internal float ScrollStep;
        internal bool CompactToggled;
        // Window size minus the item area (edges, grip, spacing), measured every frame.
        internal Vector2 Chrome;
        internal bool FitPending;
        internal bool FrameShown = true;
        internal long IdleSince;
        internal long LastTick;
        private Vector2? _sizeRequest;

        // Keeps the header shown without hovering (checks and screenshots).
        public bool AlwaysShowHeader { get; set; }
        // One row (or column) of icon cells; the header's Compact button flips it.
        public bool Compact { get; set; }
        // The compact strip runs top to bottom; picked from the window's shape when compact mode turns on.
        public bool Vertical { get; set; }
        // The window size before compact mode, restored when it turns off.
        public Vector2 NormalSize { get; set; }
        // Size limits for the palette window while compact (only the strip's length can change); zero when not compact.
        public Vector2 MinSize { get; internal set; }
        public Vector2 MaxSize { get; internal set; }
        // Keeps the flyout of the compact cell with this label open (checks and screenshots).
        public string? PinnedFlyout { get; set; }
        // Alpha of the window frame for the host to apply (Panel.SetFrameAlpha): a compact palette fades its frame out
        // after a few idle seconds, leaving the cells and grip lines; hovering the grip brings it back. 1 when not compact.
        public float FrameAlpha { get; internal set; } = 1.0f;

        // A window size the host should apply (after compact mode changed), once.
        public bool TakeSizeRequest(out Vector2 size)
        {
            size = _sizeRequest ?? default;
            _sizeRequest = null;
            return size.x > 0.0f && size.y > 0.0f;
        }

        // Whether compact mode was switched from the header since the last call.
        public bool TakeCompactToggled()
        {
            bool toggled = CompactToggled;
            CompactToggled = false;
            return toggled;
        }

        // Turns compact mode on or off on the next draw (as the header button does).
        public void RequestCompact(bool compact) => CompactRequest = compact;

        // Attached to the panel under it (compact only; the host applies it with Panel.Attach/Detach and keeps it in sync
        // with what the window really is attached to). The tab's Attach button flips it.
        public bool Attached { get; set; }
        internal bool AttachToggled;
        internal bool? AttachRequest;

        // Whether Attached was switched from the tab (or by RequestAttach, or by leaving compact mode) since the last call.
        public bool TakeAttachToggled()
        {
            bool toggled = AttachToggled;
            AttachToggled = false;
            return toggled;
        }

        // Attaches or detaches on the next draw (as the tab button does); ignored when not compact.
        public void RequestAttach(bool attach) => AttachRequest = attach;

        internal bool? CompactRequest;

        internal void RequestSize(Vector2 size) => _sizeRequest = size;
    }

    public sealed class RibbonCategory
    {
        public string Name { get; set; } = "";
        public string? Tooltip { get; set; }
        public Icon Icon { get; set; }
        public Color32? IconColor { get; set; }
        public List<RibbonGroup> Groups { get; } = new();
    }

    // Tool palette with category tabs and groups of commands. Call OnGUI from a panel's OnGUI (best with
    // PanelFlags.NoPadding | NoScrollbar). Docked left or right it lays out vertically with the tabs on the side away
    // from the dock edge; docked top or bottom (or wide while floating) the tabs go on top and the group cards sit side
    // by side at their own widths.
    public sealed class Ribbon
    {
        private const float StripSize = 26.0f;
        private const float TabGap = 2.0f;
        private const float TabIconSize = 13.0f;
        private const float AreaPadding = 6.0f;
        private const float CardGap = 6.0f;
        private const float CardRounding = 4.0f;
        private const float HeaderHeight = 22.0f;
        private const float Inset = 4.0f;
        private const float RowGap = 3.0f;
        private const float RowHeight = 22.0f;
        private const float ButtonRounding = 3.0f;
        private const float SegmentPadding = 2.0f;
        private const float CellGap = 2.0f;
        private const float CellHeight = 24.0f;
        private const float MoreHeight = 18.0f;
        private const float HeaderButtonSize = 18.0f;
        private const float PlaceholderHeight = 26.0f;
        private const float MinCellWidth = 26.0f;
        private const float GripHeight = 8.0f;
        private const float RevealStrip = 12.0f;
        private const float PaletteEdge = 2.0f;
        private const float CompactCell = 26.0f;
        private const float CompactGap = 2.0f;
        private const float CompactPad = 4.0f;
        private const float CompactSeparator = 7.0f;
        private const float CompactThickness = CompactCell + CompactPad * 2.0f;
        private const float CompactScrollButton = 14.0f;
        private const float NarrowHeaderButton = 16.0f;
        private const float SideButtonColumn = 22.0f;
        private const float CompactTabPad = 3.0f;
        // A tab in an auto-hide strip that is short of room.
        private const float CompactStripTab = 22.0f;
        private const float CompactPlatePad = 2.0f;
        private const float CompactPlateRounding = 4.0f;
        private const long FrameFadeDelay = 1000;
        private const float FrameFadeTime = 0.4f;
        private const float FlyoutWidth = 200.0f;
        private const long FlyoutCloseDelay = 150;
        private const string OverflowPopupId = "ribbon_more";
        private const string FlyoutPopupId = "palette_flyout";

        private enum PlacedKind { Card, Header, Segment, Wide, Cell, More, Gui, Placeholder, Compact, Separator }

        private struct Placed
        {
            public PlacedKind Kind;
            public Rect Rect;
            public RibbonGroup Group;
            public RibbonItem? Item;
            public int Index;
        }

        private readonly List<Placed> _placed = new();
        private readonly List<Placed> _popupPlaced = new();
        private readonly List<Placed> _palettePlaced = new();
        private readonly List<RibbonItem> _paletteItems = new();
        private RibbonGroup? _overflowGroup;
        private int _overflowStart;
        private Rect _overflowButton;
        private bool _openOverflow;
        private string? _requestedOverflow;
        private int _requestDelay;
        private RibbonSide _resolved = RibbonSide.Left;
        private RibbonSide _pending = RibbonSide.Left;
        private int _pendingFrames;
        private bool _hasSide;
        private float _lineHeight = 16.0f;

        public List<RibbonCategory> Categories { get; } = new();
        public int SelectedIndex { get; set; }
        public RibbonSide Side { get; set; } = RibbonSide.Auto;
        // False hides the category tab strip (a host with one category, or one that picks the category itself).
        public bool ShowTabs { get; set; } = true;
        // Group headers get a Dismount button (a detached group shows Mount instead). The host owns the palette windows:
        // it handles the requests below and sets RibbonGroup.Detached.
        public bool AllowDetach { get; set; }
        public event Action<RibbonGroup>? DetachRequested;
        public event Action<RibbonGroup>? AttachRequested;
        // A detached group's placeholder label or body was clicked: show where its palette is.
        public event Action<RibbonGroup>? LocateRequested;
        // The side in effect this frame (never Auto).
        public RibbonSide ResolvedSide => _resolved;
        public bool IsVertical => _resolved is RibbonSide.Left or RibbonSide.Right;
        public RibbonCategory? SelectedCategory =>
            Categories.Count == 0 ? null : Categories[Math.Clamp(SelectedIndex, 0, Categories.Count - 1)];

        // Removes every category, keeping the side and the selected tab index (for hosts that rebuild their model).
        public void Clear()
        {
            Categories.Clear();
            _placed.Clear();
            _popupPlaced.Clear();
            _overflowGroup = null;
        }

        public void OnGUI()
        {
            if (_requestDelay > 0)
                --_requestDelay;
            ResolveSide();
            _lineHeight = Gui.MeasureText("Ag").y;
            if (IsVertical)
            {
                using (Gui.Horizontal(0.0f))
                {
                    if (ShowTabs && _resolved == RibbonSide.Right)
                        DrawTabs(false);
                    DrawContent(true);
                    if (ShowTabs && _resolved == RibbonSide.Left)
                        DrawTabs(true);
                }
            }
            else
            {
                if (ShowTabs)
                    DrawHorizontalTabs();
                DrawContent(false);
            }
        }

        private void ResolveSide()
        {
            if (Side != RibbonSide.Auto)
            {
                _resolved = Side;
                _hasSide = true;
                return;
            }
            PanelPlacement placement = Gui.PanelPlacement;
            if (placement.Window.Width <= 0.0f || placement.Window.Height <= 0.0f)
                return;
            RibbonSide detected = (RibbonSide)((int)TabStrip.Detect(placement) + 1);
            if (!_hasSide)
            {
                _resolved = detected;
                _hasSide = true;
                return;
            }
            if (detected == _resolved)
            {
                _pendingFrames = 0;
                return;
            }
            if (detected == _pending)
                ++_pendingFrames;
            else
            {
                _pending = detected;
                _pendingFrames = 1;
            }
            if (_pendingFrames >= 2)
            {
                _resolved = detected;
                _pendingFrames = 0;
            }
        }

        // ------------------------------------------------------------
        // Tabs
        // ------------------------------------------------------------
        private float TabLabelLength(RibbonCategory category) =>
            7.0f + TabIconSize + 5.0f + Gui.MeasureText(category.Name).x + 10.0f;

        private bool UseIconOnlyTabs(float available)
        {
            float total = TabGap;
            for (int i = 0; i < Categories.Count; i++)
                total += TabLabelLength(Categories[i]) + TabGap;
            return total > available;
        }


        // Vertical strip. onRight: the strip is right of the content (its outer edge is the right one).
        private void DrawTabs(bool onRight)
        {
            float labelled = TabGap, icons = Categories.Count * (StripSize + TabGap) + TabGap;
            foreach (RibbonCategory category in Categories)
                labelled += TabLabelLength(category) + TabGap;
            using (StripTabsScope strip = Gui.StripTabs(labelled, icons, Categories.Count * CompactStripTab + TabGap))
            {
                if (strip.Place == StripTabsPlace.Hidden)
                    return;
                if (strip.Place == StripTabsPlace.Strip)
                {
                    int before = SelectedIndex;
                    if (DrawTabs(strip.Draw, strip.Bounds.Size, !strip.OnRight, strip.Level))
                        strip.Clicked(SelectedIndex == before);
                    return;
                }
            }
            using var canvas = Gui.Canvas("##ribbon_tabs", new Vector2(StripSize, 0.0f));
            DrawTabs(canvas.Draw, canvas.Size, onRight, UseIconOnlyTabs(canvas.Size.y) ? StripTabsLevel.Icons : StripTabsLevel.Labelled);
        }

        private bool DrawTabs(Painter draw, Vector2 size, bool onRight, StripTabsLevel level)
        {
            bool clicked = false;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), size), Style.Color(StyleColor.TopBarBg));
            bool iconOnly = level != StripTabsLevel.Labelled;
            float iconLength = level == StripTabsLevel.Compact ? CompactStripTab : StripSize;
            float gap = level == StripTabsLevel.Compact ? 0.0f : TabGap;
            float bodyLeft = onRight ? 0.0f : TabStrip.AccentWidth;
            float bodyWidth = size.x - TabStrip.AccentWidth;
            float centerX = bodyLeft + bodyWidth * 0.5f;
            float y = TabGap;
            for (int i = 0; i < Categories.Count; i++)
            {
                RibbonCategory category = Categories[i];
                float length = iconOnly ? iconLength : TabLabelLength(category);
                Rect tab = Rect.FromXYWH(0.0f, y, size.x, length);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tab", tab);
                TabTooltip(category, iconOnly);
                if (hit.Clicked())
                {
                    SelectedIndex = i;
                    clicked = true;
                }

                bool selected = i == SelectedIndex;
                TabStrip.DrawShape(draw, tab, onRight ? TabEdge.Right : TabEdge.Left, selected, hit.Hovered());

                Color32 iconColor = category.IconColor ?? Style.Color(StyleColor.Icon);
                if (iconOnly)
                {
                    draw.Icon(category.Icon, new Vector2(centerX, y + length * 0.5f), TabIconSize, iconColor);
                }
                else
                {
                    draw.Icon(category.Icon, new Vector2(centerX, y + 7.0f + TabIconSize * 0.5f), TabIconSize, iconColor);
                    Color32 textColor = Style.Color(selected || hit.Hovered() ? StyleColor.TextSelected : StyleColor.Text);
                    Vector2 textPos = new(MathF.Round(bodyLeft + (bodyWidth - _lineHeight) * 0.5f), y + 7.0f + TabIconSize + 5.0f);
                    draw.TextRotated(textPos, textColor, category.Name, onRight ? 1 : 3);
                }
                y += length + gap;
            }
            return clicked;
        }

        private static void TabTooltip(RibbonCategory category, bool iconOnly)
        {
            string? tip = iconOnly
                ? (string.IsNullOrEmpty(category.Tooltip) ? category.Name : $"{category.Name}\n{category.Tooltip}")
                : category.Tooltip;
            if (!string.IsNullOrEmpty(tip))
                Gui.Tooltip(tip);
        }

        private void DrawHorizontalTabs()
        {
            using var canvas = Gui.Canvas("##ribbon_tabs", new Vector2(0.0f, StripSize));
            Painter draw = canvas.Draw;
            Vector2 size = canvas.Size;
            draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), size), Style.Color(StyleColor.TopBarBg));

            bool iconOnly = UseIconOnlyTabs(size.x);
            float x = TabGap + 1.0f;
            const float Top = 3.0f;
            float height = StripSize - Top;
            float cy = Top + TabStrip.AccentWidth + (height - TabStrip.AccentWidth) * 0.5f;
            for (int i = 0; i < Categories.Count; i++)
            {
                RibbonCategory category = Categories[i];
                float length = iconOnly ? height : TabLabelLength(category);
                Rect tab = Rect.FromXYWH(x, Top, length, height);
                Result hit;
                using (Gui.Id(i))
                    hit = Gui.HitArea("##tab", tab);
                TabTooltip(category, iconOnly);
                if (hit.Clicked())
                    SelectedIndex = i;

                bool selected = i == SelectedIndex;
                TabStrip.DrawShape(draw, tab, TabEdge.Top, selected, hit.Hovered());

                Color32 iconColor = category.IconColor ?? Style.Color(StyleColor.Icon);
                if (iconOnly)
                {
                    draw.Icon(category.Icon, new Vector2(x + length * 0.5f, cy), TabIconSize, iconColor);
                }
                else
                {
                    draw.Icon(category.Icon, new Vector2(x + 10.0f + TabIconSize * 0.5f, cy), TabIconSize, iconColor);
                    Color32 textColor = Style.Color(selected || hit.Hovered() ? StyleColor.TextSelected : StyleColor.Text);
                    draw.Text(new Vector2(x + 10.0f + TabIconSize + 5.0f, MathF.Round(cy - _lineHeight * 0.5f)), textColor, category.Name);
                }
                x += length + TabGap;
            }
        }

        // ------------------------------------------------------------
        // Content
        // ------------------------------------------------------------
        private void DrawContent(bool vertical)
        {
            using var area = Gui.ScrollArea("##ribbon_content", default, !vertical);
            if (!area.IsOpen)
                return;

            Vector2 avail = Gui.AvailableSize;
            RibbonCategory? category = SelectedCategory;
            Vector2 extent = default;
            _placed.Clear();
            if (category != null)
            {
                foreach (RibbonGroup group in category.Groups)
                    group.RefreshVisible();
                extent = vertical ? LayoutVertical(category, avail.x) : LayoutHorizontal(category, avail.y);
            }
            Vector2 canvasSize = new(MathF.Max(extent.x, MathF.Max(avail.x, 1.0f)), MathF.Max(extent.y, MathF.Max(avail.y, 1.0f)));
            using (var canvas = Gui.Canvas("##ribbon_items", canvasSize))
            {
                Painter draw = canvas.Draw;
                draw.RectFilled(new Rect(new Vector2(0.0f, 0.0f), canvas.Size), Style.Color(StyleColor.ToolbarBg));
                for (int i = 0; i < _placed.Count; i++)
                {
                    Placed placed = _placed[i];
                    using (Gui.Id(i))
                    {
                        switch (placed.Kind)
                        {
                            case PlacedKind.Card:
                                draw.RectFilled(placed.Rect, Style.Color(StyleColor.HeaderBg), CardRounding);
                                draw.Rect(placed.Rect, Style.Color(StyleColor.Border), CardRounding);
                                break;
                            case PlacedKind.Header:
                                DrawHeader(draw, placed);
                                break;
                            case PlacedKind.Segment:
                                draw.RectFilled(placed.Rect, Style.Color(StyleColor.SegmentBg), CardRounding);
                                break;
                            case PlacedKind.More:
                                DrawMore(draw, placed);
                                break;
                            case PlacedKind.Placeholder:
                                DrawPlaceholder(draw, placed);
                                break;
                            case PlacedKind.Gui:
                                DrawGuiItem(placed);
                                break;
                            default:
                                DrawItem(draw, placed);
                                break;
                        }
                    }
                }
            }

            if (vertical)
                _overflowGroup = null;
            else
                DrawOverflowPopup();
        }

        private Vector2 LayoutVertical(RibbonCategory category, float width)
        {
            float cardWidth = MathF.Max(width - AreaPadding * 2.0f, 40.0f);
            float y = AreaPadding;
            foreach (RibbonGroup group in category.Groups)
            {
                if (group.Detached)
                    y += LayoutPlaceholder(group, AreaPadding, y, cardWidth, 0.0f) + CardGap;
                else if (group.Visible.Count > 0)
                    y += LayoutGroup(group, AreaPadding, y, cardWidth, 0.0f) + CardGap;
            }
            return new Vector2(width, y - CardGap + AreaPadding);
        }

        // Cards side by side, each RibbonGroup.Width wide and the full height of the area; items that don't fit go to the
        // group's overflow flyout.
        private Vector2 LayoutHorizontal(RibbonCategory category, float height)
        {
            float cardHeight = MathF.Max(height - AreaPadding * 2.0f, HeaderHeight + 2.0f);
            float x = AreaPadding;
            foreach (RibbonGroup group in category.Groups)
            {
                if (!group.Detached && group.Visible.Count == 0)
                    continue;
                float width = MathF.Max(group.Width, 60.0f);
                if (group.Detached)
                    LayoutPlaceholder(group, x, AreaPadding, width, cardHeight);
                else
                    LayoutGroup(group, x, AreaPadding, width, cardHeight);
                x += width + CardGap;
            }
            return new Vector2(x - CardGap + AreaPadding, height);
        }

        // Places one group card at (x, top) and returns its height. fixedHeight > 0 keeps the card at that height and puts
        // a "+N more" button at its bottom when the items don't fit.
        private float LayoutGroup(RibbonGroup group, float x, float top, float width, float fixedHeight)
        {
            int cardIndex = _placed.Count;
            _placed.Add(new Placed { Kind = PlacedKind.Card, Group = group });
            _placed.Add(new Placed { Kind = PlacedKind.Header, Rect = Rect.FromXYWH(x + 1.0f, top + 1.0f, width - 2.0f, HeaderHeight), Group = group });
            float y = top + 1.0f + HeaderHeight + 1.0f;
            if (!group.Collapsed)
            {
                float maxBottom = fixedHeight > 0.0f ? top + fixedHeight - 1.0f - Inset : float.MaxValue;
                int overflow = LayoutItems(_placed, group, group.Visible, 0, x + Inset, y, width - Inset * 2.0f, maxBottom, out y);
                if (overflow < group.Visible.Count)
                {
                    Rect more = Rect.FromXYWH(x + Inset, maxBottom - MoreHeight, width - Inset * 2.0f, MoreHeight);
                    _placed.Add(new Placed { Kind = PlacedKind.More, Rect = more, Group = group, Index = overflow });
                    if (_requestedOverflow == group.Name && _requestDelay == 0)
                    {
                        _requestedOverflow = null;
                        OpenOverflow(group, overflow, more);
                    }
                }
                y += Inset;
            }
            float height = fixedHeight > 0.0f ? fixedHeight : y - top + 1.0f;
            Placed card = _placed[cardIndex];
            card.Rect = Rect.FromXYWH(x, top, width, height);
            _placed[cardIndex] = card;
            return height;
        }

        // A detached group's card: its header (Mount button) and a "Floating" row that locates the palette.
        private float LayoutPlaceholder(RibbonGroup group, float x, float top, float width, float fixedHeight)
        {
            float y = top + 1.0f + HeaderHeight + 1.0f;
            float height = fixedHeight > 0.0f ? fixedHeight : y + Inset + PlaceholderHeight + Inset - top + 1.0f;
            _placed.Add(new Placed { Kind = PlacedKind.Card, Rect = Rect.FromXYWH(x, top, width, height), Group = group });
            _placed.Add(new Placed { Kind = PlacedKind.Header, Rect = Rect.FromXYWH(x + 1.0f, top + 1.0f, width - 2.0f, HeaderHeight), Group = group });
            _placed.Add(new Placed { Kind = PlacedKind.Placeholder, Rect = Rect.FromXYWH(x + Inset, y + Inset, width - Inset * 2.0f, PlaceholderHeight), Group = group });
            return height;
        }

        // Height of the element starting at visible item index (a wide row, a GUI entry, or a whole run of icon items) and
        // the index after it.
        private static float ElementHeight(RibbonGroup group, List<RibbonItem> items, int index, out int end)
        {
            end = index + 1;
            RibbonItem first = items[index];
            if (first.OnGUI != null)
                return RowGap + MathF.Max(first.GuiHeight, 4.0f);
            if (!first.IsCell)
                return RowGap + RowHeight;
            while (end < items.Count && items[end].IsCell)
                ++end;
            return Inset + SegmentHeight(group, end - index);
        }

        private static float SegmentHeight(RibbonGroup group, int count)
        {
            int columns = Math.Max(group.IconColumns, 1);
            int rows = (count + columns - 1) / columns;
            return SegmentPadding * 2.0f + rows * CellHeight + (rows - 1) * CellGap;
        }

        // Places wide rows and icon segments from item start down to maxBottom (segments never split). Leaves room for the
        // more button unless everything left fits. Returns the first item that wasn't placed.
        private int LayoutItems(List<Placed> target, RibbonGroup group, List<RibbonItem> items, int start, float x, float y, float width, float maxBottom, out float bottom)
        {
            float remaining = 0.0f;
            for (int i = start; i < items.Count;)
                remaining += ElementHeight(group, items, i, out i);
            float limit = y + remaining <= maxBottom ? maxBottom : maxBottom - MoreHeight - RowGap;

            int index = start;
            while (index < items.Count)
            {
                float height = ElementHeight(group, items, index, out int end);
                if (y + height > limit)
                    break;
                RibbonItem item = items[index];
                if (item.OnGUI != null)
                    target.Add(new Placed { Kind = PlacedKind.Gui, Rect = Rect.FromXYWH(x, y + RowGap, width, height - RowGap), Group = group, Item = item });
                else if (!item.IsCell)
                    target.Add(new Placed { Kind = PlacedKind.Wide, Rect = Rect.FromXYWH(x, y + RowGap, width, RowHeight), Group = group, Item = item });
                else
                    LayoutSegment(target, group, items, index, end, x, y + Inset, width);
                y += height;
                index = end;
            }
            bottom = y;
            return index;
        }

        private static void LayoutSegment(List<Placed> target, RibbonGroup group, List<RibbonItem> items, int begin, int end, float x, float y, float width)
        {
            int columns = Math.Max(group.IconColumns, 1);
            int count = end - begin;
            target.Add(new Placed { Kind = PlacedKind.Segment, Rect = Rect.FromXYWH(x, y, width, SegmentHeight(group, count)), Group = group });
            float inner = width - SegmentPadding * 2.0f;
            float cellWidth = (inner - CellGap * (columns - 1)) / columns;
            for (int n = 0; n < count; n++)
            {
                int row = n / columns;
                int column = n % columns;
                float left = MathF.Round(x + SegmentPadding + column * (cellWidth + CellGap));
                float right = MathF.Round(x + SegmentPadding + column * (cellWidth + CellGap) + cellWidth);
                float cellTop = y + SegmentPadding + row * (CellHeight + CellGap);
                target.Add(new Placed { Kind = PlacedKind.Cell, Rect = new Rect(new Vector2(left, cellTop), new Vector2(right, cellTop + CellHeight)), Group = group, Item = items[begin + n] });
            }
        }

        // ------------------------------------------------------------
        // Overflow flyout
        // ------------------------------------------------------------
        // Opens the overflow flyout of the named group in the selected category once it overflows, after delayFrames
        // frames (so focus changes while the editor starts don't close it).
        public void RequestOverflow(string groupName, int delayFrames = 0)
        {
            _requestedOverflow = groupName;
            _requestDelay = Math.Max(delayFrames, 0);
        }

        private void OpenOverflow(RibbonGroup group, int start, Rect button)
        {
            _overflowGroup = group;
            _overflowStart = start;
            _overflowButton = button;
            _openOverflow = true;
        }

        private void DrawMore(Painter draw, in Placed placed)
        {
            Rect rect = placed.Rect;
            Result hit = Gui.HitArea("##more", rect);
            bool open = _overflowGroup == placed.Group;
            draw.RectFilled(rect, Style.Color(hit.Hovered() || open ? StyleColor.PanelHeaderHover : StyleColor.PanelHeaderBg), ButtonRounding);
            draw.Rect(rect, Style.Color(StyleColor.Border), ButtonRounding);
            string label = $"+{placed.Group.Visible.Count - placed.Index} more";
            Vector2 size = Gui.MeasureText(label);
            float total = size.x + 4.0f + 7.0f;
            float x = MathF.Round(rect.Center.x - total * 0.5f);
            float cy = rect.min.y + rect.Height * 0.5f;
            Color32 color = Style.Color(StyleColor.Text);
            draw.Text(new Vector2(x, MathF.Round(cy - _lineHeight * 0.5f)), color, label);
            float ax = x + size.x + 4.0f;
            bool up = _resolved == RibbonSide.Bottom;
            if (up)
                draw.TriangleFilled(new Vector2(ax, cy + 2.0f), new Vector2(ax + 7.0f, cy + 2.0f), new Vector2(ax + 3.5f, cy - 2.0f), color);
            else
                draw.TriangleFilled(new Vector2(ax, cy - 2.0f), new Vector2(ax + 7.0f, cy - 2.0f), new Vector2(ax + 3.5f, cy + 2.0f), color);
            if (hit.Clicked())
                OpenOverflow(placed.Group, placed.Index, rect);
        }

        private void DrawOverflowPopup()
        {
            RibbonGroup? group = _overflowGroup;
            if (group == null)
                return;
            if (_overflowStart >= group.Visible.Count)
            {
                _overflowGroup = null;
                return;
            }
            if (_openOverflow)
            {
                Gui.OpenPopup(OverflowPopupId);
                _openOverflow = false;
            }

            float width = _overflowButton.Width + Inset * 2.0f;
            _popupPlaced.Clear();
            LayoutItems(_popupPlaced, group, group.Visible, _overflowStart, Inset, 0.0f, width - Inset * 2.0f, float.MaxValue, out float bottom);
            float height = bottom + Inset;
            float left = _overflowButton.min.x - Inset;
            float cardBottom = _overflowButton.max.y + Inset + 1.0f;
            Vector2 position = _resolved == RibbonSide.Bottom
                ? new Vector2(left, AreaPadding - height - 4.0f)
                : new Vector2(left, cardBottom + 4.0f);

            using var popup = Gui.Popup(OverflowPopupId, position, new Vector2(width, 0.0f));
            if (!popup.IsOpen)
            {
                _overflowGroup = null;
                return;
            }
            using var canvas = Gui.Canvas("##ribbon_more_items", new Vector2(width, height));
            Painter draw = canvas.Draw;
            bool clicked = false;
            for (int i = 0; i < _popupPlaced.Count; i++)
            {
                Placed placed = _popupPlaced[i];
                using (Gui.Id(i))
                {
                    if (placed.Kind == PlacedKind.Segment)
                        draw.RectFilled(placed.Rect, Style.Color(StyleColor.SegmentBg), CardRounding);
                    else if (placed.Kind == PlacedKind.Gui)
                        DrawGuiItem(placed);
                    else
                        clicked |= DrawItem(draw, placed);
                }
            }
            if (clicked)
            {
                Gui.ClosePopup();
                _overflowGroup = null;
            }
        }

        private void DrawHeader(Painter draw, in Placed placed)
        {
            Rect rect = placed.Rect;
            RibbonGroup group = placed.Group;
            Result hit = Gui.HitArea("##header", rect);
            if (group.Detached)
                Gui.Tooltip("Show where this palette is");
            else if (!string.IsNullOrEmpty(group.Tooltip))
                Gui.Tooltip(group.Tooltip);
            bool buttonHovered = AllowDetach && DrawHeaderButton(rect, group);
            if (hit.Clicked() && !buttonHovered)
            {
                if (group.Detached)
                    LocateRequested?.Invoke(group);
                else
                    group.Collapsed = !group.Collapsed;
            }
            Color32 fill = Style.Color(hit.Hovered() && !buttonHovered ? StyleColor.PanelHeaderHover : StyleColor.PanelHeaderBg);
            draw.RectFilled(rect, fill, CardRounding - 1.0f);
            if (!group.Collapsed || group.Detached)
            {
                draw.RectFilled(new Rect(new Vector2(rect.min.x, rect.min.y + rect.Height * 0.5f), rect.max), fill);
                draw.Line(new Vector2(rect.min.x, rect.max.y + 0.5f), new Vector2(rect.max.x, rect.max.y + 0.5f), Style.Color(StyleColor.SegmentBg));
            }

            float cy = rect.min.y + rect.Height * 0.5f;
            float ax = rect.min.x + 8.0f;
            Color32 arrow = Style.Color(StyleColor.TextDim);
            if (group.Detached)
                draw.Icon(Icon.Dismount, new Vector2(ax + 3.0f, cy), 11.0f, arrow);
            else if (group.Collapsed)
                draw.TriangleFilled(new Vector2(ax + 1.0f, cy - 4.0f), new Vector2(ax + 6.0f, cy), new Vector2(ax + 1.0f, cy + 4.0f), arrow);
            else
                draw.TriangleFilled(new Vector2(ax - 1.0f, cy - 2.5f), new Vector2(ax + 7.0f, cy - 2.5f), new Vector2(ax + 3.0f, cy + 2.5f), arrow);
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(rect.min.x + 22.0f, MathF.Round(cy - _lineHeight * 0.5f)), Style.Color(StyleColor.Text), group.Name);
            if (AllowDetach)
                DrawHeaderButtonIcon(draw, rect, group, buttonHovered);
        }

        private static Rect HeaderButtonRect(Rect header) =>
            Rect.FromXYWH(header.max.x - HeaderButtonSize - 2.0f, header.min.y + (header.Height - HeaderButtonSize) * 0.5f, HeaderButtonSize, HeaderButtonSize);

        // The Dismount or Mount button at the header's right end; returns whether the mouse is over it.
        private bool DrawHeaderButton(Rect header, RibbonGroup group)
        {
            Result hit = Gui.HitArea("##detach", HeaderButtonRect(header));
            Gui.Tooltip(group.Detached ? "Mount the group back into the ribbon" : "Dismount the group into a floating palette");
            if (hit.Clicked())
            {
                if (group.Detached)
                    AttachRequested?.Invoke(group);
                else
                    DetachRequested?.Invoke(group);
            }
            return hit.Hovered();
        }

        private static void DrawHeaderButtonIcon(Painter draw, Rect header, RibbonGroup group, bool hovered)
        {
            Rect button = HeaderButtonRect(header);
            if (hovered)
                draw.RectFilled(button, Style.Color(StyleColor.ButtonHover), ButtonRounding);
            draw.Icon(group.Detached ? Icon.Mount : Icon.Dismount, button.Center, 12.0f, Style.Color(hovered ? StyleColor.TextSelected : StyleColor.TextDim));
        }

        private void DrawPlaceholder(Painter draw, in Placed placed)
        {
            Rect rect = placed.Rect;
            Result hit = Gui.HitArea("##placeholder", rect);
            Gui.Tooltip("Show where this palette is");
            if (hit.Clicked())
                LocateRequested?.Invoke(placed.Group);
            if (hit.Hovered())
                draw.RectFilled(rect, Style.Color(StyleColor.PanelHeaderHover), ButtonRounding);
            DashedRect(draw, rect, Style.Color(StyleColor.Border));
            const string Label = "Floating";
            Vector2 size = Gui.MeasureText(Label);
            float total = 12.0f + 6.0f + size.x;
            float x = MathF.Round(rect.Center.x - total * 0.5f);
            float cy = rect.min.y + rect.Height * 0.5f;
            Color32 color = Style.Color(hit.Hovered() ? StyleColor.Text : StyleColor.TextDim);
            draw.Icon(Icon.Dismount, new Vector2(x + 6.0f, cy), 12.0f, color);
            draw.Text(new Vector2(x + 18.0f, MathF.Round(cy - _lineHeight * 0.5f)), color, Label);
        }

        private static void DashedRect(Painter draw, Rect rect, Color32 color)
        {
            const float Dash = 4.0f;
            const float Gap = 3.0f;
            float left = rect.min.x + 0.5f, right = rect.max.x - 0.5f, top = rect.min.y + 0.5f, bottom = rect.max.y - 0.5f;
            for (float x = left; x < right; x += Dash + Gap)
            {
                float end = MathF.Min(x + Dash, right);
                draw.Line(new Vector2(x, top), new Vector2(end, top), color);
                draw.Line(new Vector2(x, bottom), new Vector2(end, bottom), color);
            }
            for (float y = top; y < bottom; y += Dash + Gap)
            {
                float end = MathF.Min(y + Dash, bottom);
                draw.Line(new Vector2(left, y), new Vector2(left, end), color);
                draw.Line(new Vector2(right, y), new Vector2(right, end), color);
            }
        }

        // ------------------------------------------------------------
        // Palette
        // ------------------------------------------------------------
        // Every item a palette shows: hidden items keep their slot (drawn disabled), except GUI entries that are hidden.
        private static void PaletteItems(RibbonGroup group, List<RibbonItem> items)
        {
            items.Clear();
            foreach (RibbonItem item in group.Items)
                if (item.OnGUI == null || (item.IsVisible?.Invoke() ?? true))
                    items.Add(item);
        }

        // The narrowest a palette's card can be: its icon cells at their minimum width and its widest wide label.
        public static float PaletteMinWidth(RibbonGroup group)
        {
            int columns = Math.Max(group.IconColumns, 1);
            float width = SegmentPadding * 2.0f + columns * MinCellWidth + (columns - 1) * CellGap;
            foreach (RibbonItem item in group.Items)
                if (item.OnGUI == null && !item.IsCell)
                    width = MathF.Max(width, 8.0f + 14.0f + 8.0f + Gui.MeasureText(item.Label).x + 12.0f);
            return MathF.Max(width + Inset * 2.0f, 100.0f);
        }

        // The palette window's height at the given width: header plus every item (for a host that sizes it to fit).
        public float PaletteHeight(RibbonGroup group, float width)
        {
            PaletteItems(group, _paletteItems);
            _palettePlaced.Clear();
            LayoutItems(_palettePlaced, group, _paletteItems, 0, Inset, 0.0f, width - Inset * 2.0f, float.MaxValue, out float bottom);
            return GripHeight + 1.0f + bottom + Inset;
        }

        // Draws a detached group as a palette filling the current panel (PanelFlags.Palette | NoPadding | NoScrollbar): a
        // grip strip that moves the window and below it every item of the group in a scroll area. Items that don't apply
        // to the selection stay in place, disabled. The header (group name, Compact, Mount, also a drag handle) slides over
        // the top edge when the mouse enters the top strip and stays while the mouse is over it. highlight draws an
        // Accent outline around the window (locating it). In compact mode the items are one row or column of icon cells
        // (state.Vertical); the host applies state.MinSize/MaxSize and TakeSizeRequest to the window.
        public void DrawPalette(RibbonGroup group, RibbonPaletteState state, bool highlight)
        {
            _lineHeight = Gui.MeasureText("Ag").y;
            if (state.CompactRequest is bool requested)
            {
                state.CompactRequest = null;
                SetCompact(group, state, requested);
            }
            if (state.AttachRequest is bool attach)
            {
                state.AttachRequest = null;
                SetAttached(state, attach && state.Compact);
            }
            bool compact = state.Compact;
            bool sideGrip = compact && !state.Vertical;
            Vector2 window = Gui.AvailableSize;
            Vector2 mouse = Gui.MousePosition;
            bool inside = mouse.x >= 0.0f && mouse.y >= 0.0f && mouse.x < window.x && mouse.y < window.y;
            if (!compact)
                state.Revealed = inside && (mouse.y < RevealStrip || (state.Revealed && mouse.y < HeaderHeight + 1.0f));
            else
            {
                Rect tab = CompactTabRect(window, sideGrip);
                bool overTab = tab.Contains(mouse);
                bool trigger = inside && (sideGrip ? mouse.x < RevealStrip : mouse.y < RevealStrip);
                bool keep = state.Revealed && (overTab || (inside && (sideGrip ? mouse.x < tab.max.x + 1.0f : mouse.y < tab.max.y + 1.0f)));
                state.Revealed = state.FrameShown && (trigger || keep);
            }
            state.Revealed |= state.AlwaysShowHeader;

            bool gripHovered;
            using (var grip = Gui.Canvas("##palette_grip", sideGrip ? new Vector2(GripHeight + 1.0f, CompactThickness) : new Vector2(0.0f, GripHeight + 1.0f)))
            {
                Painter draw = grip.Draw;
                Rect strip = sideGrip ? Rect.FromXYWH(0.0f, 0.0f, GripHeight, grip.Size.y) : Rect.FromXYWH(0.0f, 0.0f, grip.Size.x, GripHeight);
                gripHovered = Gui.WindowDragArea("##palette_drag", strip).Hovered();
                if (compact)
                    Gui.Tooltip(string.IsNullOrEmpty(group.Tooltip) ? group.Name : $"{group.Name}\n{group.Tooltip}");
                DrawGrip(draw, strip, sideGrip, compact ? state.FrameAlpha : 1.0f);
                if (highlight)
                {
                    draw.Layer(DrawLayer.Foreground);
                    draw.Rect(Rect.FromXYWH(0.0f, 0.0f, window.x, window.y), Style.Color(StyleColor.Accent), 0.0f, 2.0f);
                    draw.Layer(DrawLayer.Panel);
                }
            }
            if (sideGrip)
                Gui.SameLine(0.0f);

            if (compact)
            {
                DrawCompactStrip(group, state);
                UpdateCompactLimits(group, state);
                if (state.FitPending)
                {
                    state.FitPending = false;
                    state.RequestSize(PaletteCompactSize(group, state.Vertical, state.Chrome));
                }
            }
            else
            {
                using (var area = Gui.ScrollArea("##palette_body", default, ScrollAreaFlags.Horizontal))
                {
                    if (area.IsOpen)
                        DrawPaletteItems(group);
                }
                MeasureChrome(state);
                state.Flyout = null;
            }

            UpdateFrameFade(state, compact, inside || (state.Revealed && compact), gripHovered);
            if (state.Revealed)
            {
                if (!compact)
                    DrawPaletteHeader(group, state, window.x);
                else
                    DrawCompactButtons(group, state, CompactTabRect(window, sideGrip), sideGrip);
            }
            if (state.Compact)
                DrawFlyout(group, state);
        }

        // The grip strip: two lines along it. faded (frame alpha below 1) fades the strip and lifts the lines with a shadow
        // so they stay visible over the scene.
        private static void DrawGrip(Painter draw, Rect strip, bool vertical, float frameAlpha)
        {
            draw.RectFilled(strip, Faded(Style.Color(StyleColor.PanelHeaderHover), frameAlpha));
            Color32 edge = Faded(Style.Color(StyleColor.SegmentBg), frameAlpha);
            if (vertical)
                draw.Line(new Vector2(strip.max.x + 0.5f, 0.0f), new Vector2(strip.max.x + 0.5f, strip.max.y), edge);
            else
                draw.Line(new Vector2(0.0f, strip.max.y + 0.5f), new Vector2(strip.max.x, strip.max.y + 0.5f), edge);
            float fade = 1.0f - frameAlpha;
            Color32 dim = Style.Color(StyleColor.TextDim);
            Color32 bright = Style.Color(StyleColor.Text);
            Color32 lines = new(Lerp(dim.r, bright.r, fade), Lerp(dim.g, bright.g, fade), Lerp(dim.b, bright.b, fade), 255);
            Color32 shadow = new(0, 0, 0, (byte)MathF.Round(170.0f * fade));
            float c = MathF.Round(vertical ? strip.Center.y : strip.Center.x);
            for (int i = 0; i < 2; i++)
            {
                float offset = i == 0 ? 2.5f : 5.5f;
                Vector2 from = vertical ? new Vector2(offset, c - 11.0f) : new Vector2(c - 11.0f, offset);
                Vector2 to = vertical ? new Vector2(offset, c + 11.0f) : new Vector2(c + 11.0f, offset);
                if (shadow.a > 0)
                    draw.Line(new Vector2(from.x + 1.0f, from.y + 1.0f), new Vector2(to.x + 1.0f, to.y + 1.0f), shadow);
                draw.Line(from, to, lines);
            }
        }

        private static Color32 Faded(Color32 color, float alpha) => new(color.r, color.g, color.b, (byte)MathF.Round(color.a * alpha));

        private static byte Lerp(byte a, byte b, float t) => (byte)MathF.Round(a + (b - a) * t);

        // Compact palettes only: the frame stays while the mouse is over the window, a field is being edited or a flyout
        // is open, fades out FrameFadeDelay after that, and comes back when the grip is hovered.
        private static void UpdateFrameFade(RibbonPaletteState state, bool compact, bool inside, bool gripHovered)
        {
            long now = Environment.TickCount64;
            float dt = state.LastTick == 0 ? 0.0f : Math.Clamp(now - state.LastTick, 0, 100) / 1000.0f;
            state.LastTick = now;
            if (!compact)
            {
                state.FrameShown = true;
                state.IdleSince = now;
                state.FrameAlpha = 1.0f;
                return;
            }
            if (gripHovered)
                state.FrameShown = true;
            if (state.FrameShown && (inside || state.Revealed || state.Flyout != null || Gui.AnyItemActive))
                state.IdleSince = now;
            else if (state.FrameShown && now - state.IdleSince > FrameFadeDelay)
                state.FrameShown = false;
            float target = state.FrameShown ? 1.0f : 0.0f;
            float step = dt / FrameFadeTime;
            state.FrameAlpha = state.FrameAlpha < target ? MathF.Min(target, state.FrameAlpha + step) : MathF.Max(target, state.FrameAlpha - step);
        }

        // Turns compact mode on or off for the palette drawn now: on keeps the current window size to restore and picks
        // the strip's direction from its shape, off restores that size.
        private void SetCompact(RibbonGroup group, RibbonPaletteState state, bool compact)
        {
            if (state.Compact == compact)
                return;
            Vector2 window = Gui.PanelPlacement.Window.Size;
            state.Compact = compact;
            state.CompactToggled = true;
            if (!compact)
                SetAttached(state, false);
            state.Flyout = null;
            state.FlyoutOpen = false;
            if (compact)
            {
                state.NormalSize = window;
                state.Vertical = window.y > window.x;
                state.FitPending = true;
                state.FrameShown = true;
                state.IdleSince = Environment.TickCount64;
                Vector2 chrome = state.Chrome;
                if (!state.Vertical && chrome.x > 0.0f)
                    chrome = new Vector2(chrome.x + GripHeight + 1.0f, chrome.x);
                state.RequestSize(PaletteCompactSize(group, state.Vertical, chrome));
                return;
            }
            state.MinSize = default;
            state.MaxSize = default;
            Vector2 normal = state.NormalSize;
            if (normal.x <= 0.0f || normal.y <= 0.0f)
            {
                float width = MathF.Max(PaletteMinWidth(group), 170.0f);
                normal = new Vector2(width + PaletteEdge * 2.0f, MathF.Min(PaletteHeight(group, width) + 10.0f, 480.0f));
            }
            state.RequestSize(normal);
        }

        // The compact palette window's size showing every cell.
        public float PaletteCompactLength(RibbonGroup group)
        {
            PaletteItems(group, _paletteItems);
            _palettePlaced.Clear();
            return LayoutCompact(_palettePlaced, _paletteItems, false);
        }

        // chrome: the window size around the strip (edges, grip); default = measured on a palette window.
        public Vector2 PaletteCompactSize(RibbonGroup group, bool vertical, Vector2 chrome = default)
        {
            if (chrome.x <= 0.0f || chrome.y <= 0.0f)
                chrome = DefaultChrome(vertical);
            float length = PaletteCompactLength(group);
            return vertical
                ? new Vector2(chrome.x + CompactThickness, chrome.y + length)
                : new Vector2(chrome.x + length, chrome.y + CompactThickness);
        }

        private static Vector2 DefaultChrome(bool vertical) => vertical
            ? new Vector2(PaletteEdge * 2.0f, GripHeight + 1.0f + PaletteEdge * 2.0f + 4.0f)
            : new Vector2(PaletteEdge * 2.0f + GripHeight + 1.0f, PaletteEdge * 2.0f);

        // The window size around the item area this frame (the scroll area just drawn).
        private static void MeasureChrome(RibbonPaletteState state)
        {
            Rect area = Gui.ItemRect;
            Vector2 window = Gui.PanelPlacement.Window.Size;
            if (area.Width > 0.0f && area.Height > 0.0f && window.x > 0.0f && window.y > 0.0f)
                state.Chrome = new Vector2(MathF.Round(window.x - area.Width), MathF.Round(window.y - area.Height));
        }

        private void UpdateCompactLimits(RibbonGroup group, RibbonPaletteState state)
        {
            Vector2 chrome = state.Chrome.x > 0.0f ? state.Chrome : DefaultChrome(state.Vertical);
            Vector2 full = PaletteCompactSize(group, state.Vertical, chrome);
            float shortest = CompactThickness;
            if (state.Vertical)
            {
                state.MinSize = new Vector2(full.x, chrome.y + shortest);
                state.MaxSize = full;
            }
            else
            {
                state.MinSize = new Vector2(chrome.x + shortest, full.y);
                state.MaxSize = full;
            }
        }

        // One cell per item along the strip, with a separator where icon cells and wide or GUI items meet. Returns the
        // strip's length.
        private static float LayoutCompact(List<Placed> target, List<RibbonItem> items, bool vertical)
        {
            float position = CompactPad;
            bool first = true;
            bool lastCell = false;
            foreach (RibbonItem item in items)
            {
                bool cell = item.IsCell;
                if (!first)
                {
                    if (cell != lastCell)
                    {
                        Rect span = vertical
                            ? Rect.FromXYWH(CompactPad, position, CompactCell, CompactSeparator)
                            : Rect.FromXYWH(position, CompactPad, CompactSeparator, CompactCell);
                        target.Add(new Placed { Kind = PlacedKind.Separator, Rect = span });
                        position += CompactSeparator;
                    }
                    else
                    {
                        position += CompactGap;
                    }
                }
                Rect rect = vertical
                    ? Rect.FromXYWH(CompactPad, position, CompactCell, CompactCell)
                    : Rect.FromXYWH(position, CompactPad, CompactCell, CompactCell);
                target.Add(new Placed { Kind = PlacedKind.Compact, Rect = rect, Item = item });
                position += CompactCell;
                first = false;
                lastCell = cell;
            }
            return position + CompactPad;
        }

        private void DrawCompactStrip(RibbonGroup group, RibbonPaletteState state)
        {
            bool vertical = state.Vertical;
            PaletteItems(group, _paletteItems);
            _palettePlaced.Clear();
            float length = LayoutCompact(_palettePlaced, _paletteItems, vertical);
            ScrollAreaFlags flags = ScrollAreaFlags.NoScrollbars | (vertical ? ScrollAreaFlags.None : ScrollAreaFlags.Horizontal);
            Vector2 scroll = default;
            Vector2 scrollMax = default;
            RibbonItem? hovered = null;
            Rect hoveredRect = default;
            using (var area = Gui.ScrollArea("##palette_strip", vertical ? default : new Vector2(0.0f, CompactThickness), flags))
            {
                if (area.IsOpen)
                {
                    if (state.ScrollStep != 0.0f)
                    {
                        Vector2 current = Gui.Scroll;
                        Gui.Scroll = vertical ? new Vector2(0.0f, current.y + state.ScrollStep) : new Vector2(current.x + state.ScrollStep, 0.0f);
                        state.ScrollStep = 0.0f;
                    }
                    scroll = Gui.Scroll;
                    scrollMax = Gui.ScrollMax;
                    Vector2 view = Gui.AvailableSize;
                    Vector2 size = vertical ? new Vector2(CompactThickness, length) : new Vector2(length, CompactThickness);
                    using var canvas = Gui.Canvas("##palette_cells", size);
                    Painter draw = canvas.Draw;
                    Vector2 mouse = Gui.MousePosition;
                    bool mouseInView = Rect.FromXYWH(scroll.x, scroll.y, view.x, view.y).Contains(mouse);
                    Vector2? flyoutMouse = state.Flyout != null && mouseInView ? mouse : null;
                    if (state.FrameAlpha < 1.0f)
                        DrawCompactPlates(draw, 1.0f - state.FrameAlpha);
                    for (int i = 0; i < _palettePlaced.Count; i++)
                    {
                        Placed placed = _palettePlaced[i];
                        if (placed.Kind == PlacedKind.Separator)
                        {
                            DrawCompactSeparator(draw, placed.Rect, vertical, state.FrameAlpha);
                            continue;
                        }
                        using (Gui.Id(i))
                        {
                            if (DrawCompactCell(draw, placed, state, flyoutMouse))
                            {
                                hovered = placed.Item;
                                hoveredRect = placed.Rect;
                            }
                        }
                    }
                }
            }
            Rect strip = Gui.ItemRect;
            MeasureChrome(state);
            if (!vertical)
                state.Chrome = new Vector2(state.Chrome.x, PaletteEdge * 2.0f);
            if (hovered != null)
            {
                Vector2 offset = new(strip.min.x - scroll.x, strip.min.y - scroll.y);
                OpenFlyout(state, hovered, new Rect(new Vector2(hoveredRect.min.x + offset.x, hoveredRect.min.y + offset.y),
                    new Vector2(hoveredRect.max.x + offset.x, hoveredRect.max.y + offset.y)));
            }
            DrawCompactScrollButtons(state, strip, scroll, scrollMax);
            if (state.PinnedFlyout != null && state.Flyout == null)
                PinFlyout(state, strip, scroll);
        }

        private void PinFlyout(RibbonPaletteState state, Rect strip, Vector2 scroll)
        {
            foreach (Placed placed in _palettePlaced)
            {
                if (placed.Kind != PlacedKind.Compact || placed.Item!.Label != state.PinnedFlyout || !placed.Item.IsNonCompact)
                    continue;
                Vector2 offset = new(strip.min.x - scroll.x, strip.min.y - scroll.y);
                OpenFlyout(state, placed.Item, new Rect(new Vector2(placed.Rect.min.x + offset.x, placed.Rect.min.y + offset.y),
                    new Vector2(placed.Rect.max.x + offset.x, placed.Rect.max.y + offset.y)));
                return;
            }
        }

        // While the frame is faded each run of cells between separators sits on a tight plate (2 px around the cells),
        // fading in as the frame fades out; the gap between plates replaces the separator line.
        private void DrawCompactPlates(Painter draw, float alpha)
        {
            Color32 fill = Faded(Style.Color(StyleColor.PanelHeaderBg), 0.88f * alpha);
            Color32 edge = new(0, 0, 0, (byte)MathF.Round(140.0f * alpha));
            bool open = false;
            Rect run = default;
            for (int i = 0; i <= _palettePlaced.Count; i++)
            {
                bool cell = i < _palettePlaced.Count && _palettePlaced[i].Kind == PlacedKind.Compact;
                if (cell)
                {
                    Rect rect = _palettePlaced[i].Rect;
                    run = open ? new Rect(run.min.Min(rect.min), run.max.Max(rect.max)) : rect;
                    open = true;
                    continue;
                }
                if (!open)
                    continue;
                Rect plate = new(new Vector2(run.min.x - CompactPlatePad, run.min.y - CompactPlatePad), new Vector2(run.max.x + CompactPlatePad, run.max.y + CompactPlatePad));
                draw.RectFilled(plate, fill, CompactPlateRounding);
                draw.Rect(plate, edge, CompactPlateRounding);
                open = false;
            }
        }

        private static void DrawCompactSeparator(Painter draw, Rect span, bool vertical, float frameAlpha)
        {
            if (frameAlpha <= 0.0f)
                return;
            Color32 color = Faded(Style.Color(StyleColor.ButtonHover), frameAlpha);
            if (vertical)
            {
                float y = MathF.Floor(span.Center.y) + 0.5f;
                draw.Line(new Vector2(span.min.x + 4.0f, y), new Vector2(span.max.x - 4.0f, y), color);
            }
            else
            {
                float x = MathF.Floor(span.Center.x) + 0.5f;
                draw.Line(new Vector2(x, span.min.y + 4.0f), new Vector2(x, span.max.y - 4.0f), color);
            }
        }

        // An icon cell: runs the item, or for a NonCompact item shows the flyout. Returns true while a NonCompact cell is
        // hovered.
        // flyoutMouse: the mouse in cell space while a flyout is open. The open popup keeps ImGui from reporting hover on
        // this window, so the cell under the mouse is found by position then.
        private bool DrawCompactCell(Painter draw, in Placed placed, RibbonPaletteState state, Vector2? flyoutMouse)
        {
            RibbonItem item = placed.Item!;
            if (!item.IsNonCompact)
            {
                DrawItem(draw, placed, !(item.IsVisible?.Invoke() ?? true));
                return false;
            }
            Rect rect = placed.Rect;
            bool enabled = (item.IsVisible?.Invoke() ?? true) && (item.IsEnabled?.Invoke() ?? true);
            bool toggled = item.IsToggled?.Invoke() ?? false;
            Result hit = Gui.HitArea("##item", rect);
            bool hovered = hit.Hovered() || (flyoutMouse is Vector2 mouse && rect.Contains(mouse));
            bool open = state.Flyout == item;
            ToggleButton.Background(draw, rect, toggled, enabled, enabled && (hovered || open), false);
            bool custom = item.DrawCompactIcon != null || item.CompactIcon != Icon.None;
            ToggleButton.Colors(toggled, enabled, custom ? item.CompactIconColor : item.IconColor, out Color32 iconColor, out _);
            Rect iconRect = Rect.FromCenterSize(rect.Center, new Vector2(16.0f, 16.0f));
            if (item.DrawCompactIcon != null)
                item.DrawCompactIcon(draw, iconRect, iconColor);
            else if (item.CompactIcon != Icon.None)
                draw.Icon(item.CompactIcon, iconRect.Center, iconRect.Width, iconColor);
            else
                DrawItemIcon(draw, item, iconRect, iconColor);
            Color32 mark = Style.Color(StyleColor.IconWarning);
            draw.TriangleFilled(new Vector2(rect.max.x - 2.0f, rect.max.y - 8.0f), new Vector2(rect.max.x - 2.0f, rect.max.y - 2.0f),
                new Vector2(rect.max.x - 8.0f, rect.max.y - 2.0f), mark);
            return hovered;
        }

        private static void OpenFlyout(RibbonPaletteState state, RibbonItem item, Rect anchor)
        {
            if (state.Flyout != item)
                state.FlyoutOpen = true;
            state.Flyout = item;
            state.FlyoutAnchor = anchor;
            state.FlyoutCloseAt = Environment.TickCount64 + FlyoutCloseDelay;
        }

        // Chevrons at the ends of a strip that doesn't fit: scroll it a few cells.
        private static void DrawCompactScrollButtons(RibbonPaletteState state, Rect strip, Vector2 scroll, Vector2 scrollMax)
        {
            bool vertical = state.Vertical;
            float position = vertical ? scroll.y : scroll.x;
            float max = vertical ? scrollMax.y : scrollMax.x;
            if (max <= 0.5f)
                return;
            for (int end = 0; end < 2; end++)
            {
                bool atStart = end == 0;
                if (atStart ? position <= 0.5f : position >= max - 0.5f)
                    continue;
                Rect rect = vertical
                    ? (atStart ? Rect.FromXYWH(strip.min.x, strip.min.y, strip.Width, CompactScrollButton)
                               : Rect.FromXYWH(strip.min.x, strip.max.y - CompactScrollButton, strip.Width, CompactScrollButton))
                    : (atStart ? Rect.FromXYWH(strip.min.x, strip.min.y, CompactScrollButton, strip.Height)
                               : Rect.FromXYWH(strip.max.x - CompactScrollButton, strip.min.y, CompactScrollButton, strip.Height));
                using var region = Gui.Region(atStart ? "##palette_scroll_start" : "##palette_scroll_end", rect, out _);
                if (!region.IsOpen)
                    continue;
                using var canvas = Gui.Canvas("##palette_scroll_button", rect.Size);
                Painter draw = canvas.Draw;
                Rect local = Rect.FromXYWH(0.0f, 0.0f, rect.Width, rect.Height);
                Result hit = Gui.HitArea("##scroll", local);
                draw.RectFilled(local, Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.PanelHeaderHover));
                Color32 color = Style.Color(hit.Hovered() ? StyleColor.TextSelected : StyleColor.Text);
                Vector2 c = local.Center;
                float sign = atStart ? -1.0f : 1.0f;
                if (vertical)
                    draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y - 2.0f * sign), new Vector2(c.x + 4.0f, c.y - 2.0f * sign), new Vector2(c.x, c.y + 2.0f * sign), color);
                else
                    draw.TriangleFilled(new Vector2(c.x - 2.0f * sign, c.y - 4.0f), new Vector2(c.x - 2.0f * sign, c.y + 4.0f), new Vector2(c.x + 2.0f * sign, c.y), color);
                if (hit.Clicked())
                    state.ScrollStep = sign * (CompactCell + CompactGap) * 3.0f;
            }
        }

        // The full control of a hovered NonCompact cell, beside the cell (below a row, right of a column). It stays while
        // the mouse is over the cell or the flyout, or while one of its fields is active.
        private void DrawFlyout(RibbonGroup group, RibbonPaletteState state)
        {
            RibbonItem? item = state.Flyout;
            if (item == null)
                return;
            bool pinned = state.PinnedFlyout != null && state.PinnedFlyout == item.Label;
            if (!pinned && !state.FlyoutHovered && !Gui.AnyItemActive && Environment.TickCount64 > state.FlyoutCloseAt)
            {
                state.Flyout = null;
                return;
            }
            if (state.FlyoutOpen)
            {
                Gui.OpenPopup(FlyoutPopupId);
                state.FlyoutOpen = false;
            }

            float width = MathF.Max(FlyoutWidth, item.OnGUI == null ? 8.0f + 14.0f + 8.0f + Gui.MeasureText(item.Label).x + 12.0f + Inset * 2.0f : 0.0f);
            _popupPlaced.Clear();
            _paletteItems.Clear();
            _paletteItems.Add(item);
            LayoutItems(_popupPlaced, group, _paletteItems, 0, Inset, 0.0f, width - Inset * 2.0f, float.MaxValue, out float bottom);
            float height = bottom + Inset;
            Rect anchor = state.FlyoutAnchor;
            Vector2 position = state.Vertical
                ? new Vector2(anchor.max.x + 6.0f, anchor.min.y - Inset)
                : new Vector2(anchor.min.x - Inset, anchor.max.y + 6.0f);

            using var popup = Gui.Popup(FlyoutPopupId, position, new Vector2(width, 0.0f));
            if (!popup.IsOpen)
            {
                state.Flyout = null;
                state.FlyoutHovered = false;
                return;
            }
            using var canvas = Gui.Canvas("##palette_flyout_items", new Vector2(width, height));
            Painter draw = canvas.Draw;
            Vector2 mouse = Gui.MousePosition;
            state.FlyoutHovered = mouse.x >= -Inset && mouse.y >= -Inset && mouse.x < width + Inset && mouse.y < height + Inset;
            if (state.FlyoutHovered)
                state.FlyoutCloseAt = Environment.TickCount64 + FlyoutCloseDelay;
            for (int i = 0; i < _popupPlaced.Count; i++)
            {
                Placed placed = _popupPlaced[i];
                using (Gui.Id(i))
                {
                    if (placed.Kind == PlacedKind.Gui)
                        DrawGuiItem(placed);
                    else if (placed.Kind != PlacedKind.Segment)
                        DrawItem(draw, placed, !(placed.Item!.IsVisible?.Invoke() ?? true));
                }
            }
            if (!pinned && !state.FlyoutHovered && !Gui.AnyItemActive && Environment.TickCount64 > state.FlyoutCloseAt)
            {
                Gui.ClosePopup();
                state.Flyout = null;
            }
        }

        private void DrawPaletteItems(RibbonGroup group)
        {
            float width = MathF.Max(Gui.AvailableSize.x, PaletteMinWidth(group));
            PaletteItems(group, _paletteItems);
            _palettePlaced.Clear();
            LayoutItems(_palettePlaced, group, _paletteItems, 0, Inset, 0.0f, width - Inset * 2.0f, float.MaxValue, out float bottom);
            using var body = Gui.Canvas("##palette_items", new Vector2(width, bottom + Inset));
            Painter items = body.Draw;
            for (int i = 0; i < _palettePlaced.Count; i++)
            {
                Placed placed = _palettePlaced[i];
                using (Gui.Id(i))
                {
                    if (placed.Kind == PlacedKind.Segment)
                        items.RectFilled(placed.Rect, Style.Color(StyleColor.SegmentBg), CardRounding);
                    else if (placed.Kind == PlacedKind.Gui)
                        DrawGuiItem(placed);
                    else
                        DrawItem(items, placed, !(placed.Item!.IsVisible?.Invoke() ?? true));
                }
            }
        }

        // The normal palette header: name, then Compact and Mount.
        private void DrawPaletteHeader(RibbonGroup group, RibbonPaletteState state, float width)
        {
            using var region = Gui.Region("##palette_header", Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight + 1.0f), out _);
            if (!region.IsOpen)
                return;
            using var canvas = Gui.Canvas("##palette_header_bar", new Vector2(width, HeaderHeight + 1.0f));
            Painter draw = canvas.Draw;
            Rect header = Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight);
            Rect mount = HeaderButtonRect(header);
            Rect compact = Rect.FromXYWH(mount.min.x - HeaderButtonSize - 1.0f, mount.min.y, HeaderButtonSize, HeaderButtonSize);
            Gui.WindowDragArea("##palette_header_drag", header);
            if (!string.IsNullOrEmpty(group.Tooltip))
                Gui.Tooltip(group.Tooltip);
            Result compactHit = Gui.HitArea("##compact", compact);
            Gui.Tooltip("Show the palette as one row of icons");
            Result mountHit = Gui.HitArea("##attach", mount);
            Gui.Tooltip("Mount the group back into the ribbon");
            draw.RectFilled(header, Style.Color(StyleColor.PanelHeaderHover));
            draw.Line(new Vector2(0.0f, header.max.y + 0.5f), new Vector2(header.max.x, header.max.y + 0.5f), Style.Color(StyleColor.SegmentBg));
            float cy = header.min.y + header.Height * 0.5f;
            draw.PushClip(new Rect(header.min, new Vector2(compact.min.x - 2.0f, header.max.y)));
            using (Gui.Font(FontStyle.Bold))
                draw.Text(new Vector2(8.0f, MathF.Round(cy - _lineHeight * 0.5f)), Style.Color(StyleColor.Text), group.Name);
            draw.PopClip();
            DrawHeaderIconButton(draw, compact, Icon.Compact, compactHit.Hovered(), false);
            DrawHeaderIconButton(draw, mount, Icon.Mount, mountHit.Hovered(), false);
            if (compactHit.Clicked())
                SetCompact(group, state, true);
            else if (mountHit.Clicked())
                AttachRequested?.Invoke(group);
        }

        // Compact palette buttons (Expand, Attach, Mount) in a tab next to the grip: a row below a top grip, a column right of
        // a side grip. It is longer than the strip is thick, so it overhangs both sides as its own overlay window.
        private static Rect CompactTabRect(Vector2 window, bool sideGrip)
        {
            float length = CompactTabPad * 2.0f + NarrowHeaderButton * 3.0f + 2.0f;
            return sideGrip
                ? Rect.FromXYWH(GripHeight + 1.0f, MathF.Round((window.y - length) * 0.5f), SideButtonColumn, length)
                : Rect.FromXYWH(MathF.Round((window.x - length) * 0.5f), GripHeight + 1.0f, length, HeaderHeight);
        }

        private static void SetAttached(RibbonPaletteState state, bool attached)
        {
            if (state.Attached == attached)
                return;
            state.Attached = attached;
            state.AttachToggled = true;
        }

        private void DrawCompactButtons(RibbonGroup group, RibbonPaletteState state, Rect tab, bool stacked)
        {
            using var overlay = Gui.Overlay("palette_tab_" + group.Key, tab.min, tab.Size);
            if (!overlay.IsOpen)
                return;
            using var canvas = Gui.Canvas("##palette_tab", tab.Size);
            Painter draw = canvas.Draw;
            Rect bar = Rect.FromXYWH(0.0f, 0.0f, tab.Width, tab.Height);
            Span<Rect> buttons = stackalloc Rect[3];
            for (int i = 0; i < 3; i++)
            {
                float along = CompactTabPad + i * (NarrowHeaderButton + 1.0f);
                buttons[i] = stacked
                    ? Rect.FromXYWH(MathF.Round((bar.Width - NarrowHeaderButton) * 0.5f), along, NarrowHeaderButton, NarrowHeaderButton)
                    : Rect.FromXYWH(along, MathF.Round((bar.Height - NarrowHeaderButton) * 0.5f), NarrowHeaderButton, NarrowHeaderButton);
            }
            Gui.HitArea("##palette_tab_bg", bar);
            Result compactHit = Gui.HitArea("##compact", buttons[0]);
            Gui.Tooltip("Show the full palette");
            Result attachHit = Gui.HitArea("##attach_panel", buttons[1]);
            Gui.Tooltip(state.Attached ? "Detach from the panel" : "Attach to the panel under the palette: it moves and hides with it");
            Result mountHit = Gui.HitArea("##attach", buttons[2]);
            Gui.Tooltip("Mount the group back into the ribbon");
            draw.RectFilled(bar, Style.Color(StyleColor.PanelHeaderHover));
            DrawHeaderIconButton(draw, buttons[0], Icon.Expand, compactHit.Hovered(), true);
            DrawHeaderIconButton(draw, buttons[1], Icon.Pin, attachHit.Hovered(), state.Attached);
            DrawHeaderIconButton(draw, buttons[2], Icon.Mount, mountHit.Hovered(), false);
            if (compactHit.Clicked())
                SetCompact(group, state, false);
            else if (attachHit.Clicked())
                SetAttached(state, !state.Attached);
            else if (mountHit.Clicked())
                AttachRequested?.Invoke(group);
        }

        private static void DrawHeaderIconButton(Painter draw, Rect button, Icon icon, bool hovered, bool on)
        {
            if (on)
                draw.RectFilled(button, Style.Color(hovered ? StyleColor.AccentHover : StyleColor.Accent), ButtonRounding);
            else if (hovered)
                draw.RectFilled(button, Style.Color(StyleColor.ButtonHover), ButtonRounding);
            StyleColor color = on ? StyleColor.TextOnAccent : hovered ? StyleColor.TextSelected : StyleColor.TextDim;
            draw.Icon(icon, button.Center, 12.0f, Style.Color(color));
        }

        // Shortcut hints at the bottom-right of buttons and toggles (tooltips always name the shortcut).
        public static bool ShowShortcutHints { get; set; } = true;

        private const float HintFontSize = 11.0f;

        // Returns true when the item was clicked (and run).
        private bool DrawItem(Painter draw, in Placed placed, bool forceDisabled = false)
        {
            RibbonItem item = placed.Item!;
            Rect rect = placed.Rect;
            bool enabled = !forceDisabled && (item.IsEnabled?.Invoke() ?? true);
            bool toggled = item.IsToggled?.Invoke() ?? false;
            Result hit = Gui.HitArea("##item", rect);
            bool iconOnly = placed.Kind is PlacedKind.Cell or PlacedKind.Compact;
            string? shortcut = item.Shortcut?.Invoke();
            NameHint? hint = item.Hint?.Invoke();
            string? about = hint?.Tooltip is { } describe && hit.Hovered() ? describe() : item.Tooltip;
            string? tip = placed.Kind == PlacedKind.Compact && !item.IsCell
                ? (string.IsNullOrEmpty(about) ? item.Label : $"{item.Label}\n{about}")
                : about ?? (iconOnly || !string.IsNullOrEmpty(shortcut) ? item.Label : null);
            if (!string.IsNullOrEmpty(shortcut))
                tip = $"{tip}\nShortcut: {shortcut}";
            if (!string.IsNullOrEmpty(tip))
                Gui.Tooltip(tip);

            ToggleButton.Background(draw, rect, toggled, enabled, enabled && hit.Hovered(), enabled && (hit & Result.Active) != 0);
            ToggleButton.Colors(toggled, enabled, item.IconColor, out Color32 iconColor, out Color32 textColor);

            if (iconOnly)
            {
                DrawItemIcon(draw, item, Rect.FromCenterSize(rect.Center, new Vector2(16.0f, 16.0f)), iconColor);
            }
            else
            {
                float cy = rect.min.y + rect.Height * 0.5f;
                DrawItemIcon(draw, item, Rect.FromCenterSize(new Vector2(rect.min.x + 8.0f + 7.0f, cy), new Vector2(14.0f, 14.0f)), iconColor, false);
                draw.Text(new Vector2(rect.min.x + 8.0f + 14.0f + 8.0f, MathF.Round(cy - _lineHeight * 0.5f)), textColor, item.Label);
                if (hint is not null)
                    DrawNameHint(draw, rect, item, hint, shortcut, toggled, enabled);
            }

            if (item.Dot != ToggleDot.None)
                ToggleButton.Dot(draw, rect, item.Dot, toggled, enabled);
            else if (item.HasOptions)
                draw.CircleFilled(new Vector2(rect.max.x - 5.0f, rect.min.y + 5.0f), 2.0f, toggled ? Style.Color(StyleColor.TextOnAccent) : textColor);

            if (ShowShortcutHints && !string.IsNullOrEmpty(shortcut) && placed.Kind != PlacedKind.Compact)
                DrawShortcutHint(draw, rect, item, shortcut, iconOnly, toggled, enabled);

            if (!enabled || !hit.Clicked())
                return false;
            item.Clicked?.Invoke();
            return true;
        }

        private void DrawNameHint(Painter draw, Rect rect, RibbonItem item, NameHint hint, string? shortcut, bool toggled, bool enabled)
        {
            float x = rect.min.x + 8.0f + 14.0f + 8.0f + Gui.MeasureText(item.Label).x + 8.0f;
            float right = rect.max.x - 6.0f;
            if (ShowShortcutHints && !string.IsNullOrEmpty(shortcut))
                using (Gui.Font(FontStyle.Default, HintFontSize))
                    right -= Gui.MeasureText(shortcut).x + 3.0f;
            string text = hint.Fit(right - x, s => Gui.MeasureText(s).x);
            if (text.Length == 0)
                return;
            Color32 color = Style.Color(toggled ? StyleColor.TextOnAccent : StyleColor.TextDim);
            color.a = (byte)(enabled ? color.a : 120);
            draw.Text(new Vector2(x, MathF.Round(rect.Center.y - _lineHeight * 0.5f)), color, text);
        }

        private void DrawShortcutHint(Painter draw, Rect rect, RibbonItem item, string shortcut, bool iconOnly, bool toggled, bool enabled)
        {
            using (Gui.Font(FontStyle.Default, HintFontSize))
            {
                Vector2 size = Gui.MeasureText(shortcut);
                if (iconOnly && size.x > rect.Width * 0.45f)
                    return;
                if (!iconOnly)
                {
                    float labelRight = rect.min.x + 8.0f + 14.0f + 8.0f;
                    float labelWidth;
                    using (Gui.Font(FontStyle.Default))
                        labelWidth = Gui.MeasureText(item.Label).x;
                    if (labelRight + labelWidth + 6.0f > rect.max.x - 4.0f - size.x)
                        return;
                }
                Color32 color = Style.Color(toggled ? StyleColor.TextOnAccent : StyleColor.TextDim);
                color.a = (byte)(toggled ? 190 : enabled ? 230 : 110);
                draw.Text(new Vector2(MathF.Round(rect.max.x - 3.0f - size.x), MathF.Round(rect.max.y - 1.0f - size.y)), color, shortcut);
            }
        }

        private static void DrawGuiItem(in Placed placed)
        {
            RibbonItem item = placed.Item!;
            Vector2 content;
            using (var region = Gui.Region("##gui", placed.Rect, out content))
            {
                if (region.IsOpen)
                    item.OnGUI!();
            }
            if (content.y > 0.0f)
                item.GuiHeight = MathF.Ceiling(content.y);
        }

        // letterFallback: an item without an icon shows its label's first letter (icon-only cells).
        private static void DrawItemIcon(Painter draw, RibbonItem item, Rect rect, Color32 color, bool letterFallback = true)
        {
            if (item.DrawIcon != null)
                item.DrawIcon(draw, rect, color);
            else if (item.Icon != Icon.None)
                draw.Icon(item.Icon, rect.Center, rect.Width, color);
            else if (letterFallback && item.Label.Length > 0)
            {
                string letter = item.Label[..1].ToUpperInvariant();
                using (Gui.Font(FontStyle.Bold))
                {
                    Vector2 size = Gui.MeasureText(letter);
                    draw.Text(new Vector2(MathF.Round(rect.Center.x - size.x * 0.5f), MathF.Round(rect.Center.y - size.y * 0.5f)), color, letter);
                }
            }
        }
    }
}
