// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Game view: the renderer draws it through the engine's main scene camera (the Main camera with the highest
    // Priority, from any module, placed by its actor's world transform: projection, clipping, background and clear). The
    // panel applies that camera's viewport. Without a main camera it shows the scene from a fixed camera and says so.
    [PanelTool("Game", Icon = "Game", Unique = true, Priority = 2, Tooltip = "View the game")]
    public sealed class GamePanel : RenderViewPanel, IPanelTool, IPersistentPanel
    {
        private static readonly Vector3 _fixedEye = new(0.0f, 2.5f, -6.0f);
        private static readonly Vector3 _fixedTarget = new(0.0f, 0.5f, 0.0f);
        private static readonly Color _fixedClear = new(0.32f, 0.45f, 0.62f, 1.0f);

        private bool _hasCamera;

        public GamePanel()
        {
            CameraEye = _fixedEye;
            CameraTarget = _fixedTarget;
            CameraUp = new Vector3(0.0f, 1.0f, 0.0f);
            CameraFovY = 0.9f;
            CameraNearZ = 0.1f;
            CameraFarZ = 500.0f;
            CameraOrthographicSize = 0.0f;
            ClearColor = _fixedClear;
        }

        public System.Text.Json.Nodes.JsonObject? SaveState()
        {
            System.Text.Json.Nodes.JsonObject state = new();
            DebugView.Save(state);
            state["playView"] = GameView.Mode.ToString();
            return state;
        }

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            DebugView.Load(state);
            if (state["playView"] is System.Text.Json.Nodes.JsonValue value && value.TryGetValue(out string? name) && Enum.TryParse(name, out GameViewMode mode) && Enum.IsDefined(mode))
                GameView.Mode = mode;
        }

        public override string Title => "Game";
        public override string? MenuPath => "General/Game";
        public override Icon PanelIcon => Icon.Game;

        public int InstanceIndex { get; set; }

        // The camera actor the view renders through (InvalidID = the fixed camera).
        public ActorID CameraActor { get; private set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        protected override uint ViewFlags => SceneViews.FlagUseMainCamera;
        // Above the camera's name.
        protected override float OverlayBottom => 30.0f;
        protected override bool ClickSelects => PlayMode.State != PlayState.Playing;

        // Set by GameView: the size to render at while the picture grows, and whether GameCover shows the view instead.
        internal Vector2? FixedSize { get; set; }
        internal bool Covered { get; set; }
        private bool _inCover;

        // Whether the picture fills the panel (the camera has no viewport of its own).
        internal bool FillsPanel => Viewport.x <= 0.0f && Viewport.y <= 0.0f && Viewport.z >= 1.0f && Viewport.w >= 1.0f;

        protected override Vector2? RenderSize => FixedSize;
        protected override bool PictureOnly => _inCover;

        protected override void OnGUI()
        {
            if (!Covered || _inCover)
                base.OnGUI();
        }

        internal void DrawInCover()
        {
            _inCover = true;
            try
            {
                OnGUI();
            }
            finally
            {
                _inCover = false;
            }
        }

        protected override void OnPicture(Rect rect)
        {
            Vector2 origin = Gui.WindowOrigin;
            UILink.GameView = (ViewId, origin.x + rect.min.x, origin.y + rect.min.y, rect.Width, rect.Height);
        }

        protected override void UpdateView()
        {
            ActorID main = Camera.Main;
            CameraActor = main;
            CameraData data = default;
            _hasCamera = main.Value != 0 && Transform.Exists(main) && ComponentData.TryGet(main, out data);
            Viewport = _hasCamera && data.Viewport.z > 0.0f && data.Viewport.w > 0.0f ? data.Viewport : new Vector4(0.0f, 0.0f, 1.0f, 1.0f);
        }

        protected override void DrawOverlay(Rect rect)
        {
            OnPicture(rect);
            string text = _hasCamera ? ActorTree.GetName(CameraActor) : "No main camera (showing a fixed view)";
            Vector2 size = Gui.MeasureText(text);
            Painter draw = Gui.Draw;
            Vector2 at = new(rect.max.x - size.x - 10.0f, rect.max.y - size.y - 6.0f);
            draw.RectFilled(Rect.FromXYWH(at.x - 6.0f, at.y - 2.0f, size.x + 12.0f, size.y + 4.0f), new Color32(20, 21, 24, 170), 3.0f);
            draw.Text(at, Style.Color(_hasCamera ? StyleColor.TextDim : StyleColor.IconWarning), text);
        }
    }
}
