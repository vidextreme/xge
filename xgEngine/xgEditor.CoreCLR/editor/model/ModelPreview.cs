// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    public enum ModelPreviewMode
    {
        Materials = 0,
        Isolate,
        Slots,
        UVChecker,
    }

    // A model's preview: an offscreen render view drawing the built model (its imported submeshes), following the
    // import draft (meshes turned off are hidden, submesh materials show before Apply). View modes: Materials (the mapped
    // .xcm, else the default), Isolate (the selected mesh or submesh in its material, the rest in a dark ghost), Slots
    // (a distinct hue per material slot) and UV Checker. Overlays drawn in 2D from the raw import data: wireframe,
    // normals, a ground grid with a contact shadow and a 1.8 m human-height reference. Light: Studio (lit) or Flat
    // (unlit). Left or right drag orbits, middle drag pans, the wheel zooms; the gear at the top-left opens the menu.
    public sealed unsafe class ModelPreview : IDisposable
    {
        private const float MenuWidth = 190.0f;
        private const float MenuRowHeight = 22.0f;
        private const float FovY = 0.6f;
        private const int MaxWireTriangles = 12000;
        private const int MaxNormals = 2500;
        private const float HumanHeight = 1.8f;

        private sealed class RawCache
        {
            public string File = string.Empty;
            public long Time;
            public readonly Dictionary<string, MeshAssets.RawPart> Parts = new(StringComparer.OrdinalIgnoreCase);
        }

        private readonly string _id;
        private readonly Dictionary<string, ResourceHandle> _materials = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ulong> _tints = new(StringComparer.Ordinal);
        private readonly List<SceneViews.MaterialDraw> _draws = new();
        private readonly List<(MeshAssets.RawPart Part, float[] World, bool Selected)> _overlay = new();
        private readonly RawCache _raw = new();
        private ResourceHandle _model;
        private string _modelGuid = string.Empty;
        private ResourceHandle _litShader;
        private ResourceHandle _unlitShader;
        private ResourceHandle _checker;
        private SceneViewState _state;
        private ulong _view;
        private int _width;
        private int _height;
        private float _yaw = 0.6f;
        private float _pitch = 0.35f;
        private float _zoom = 1.0f;
        private Vector3 _center;
        private Vector3 _pan;
        private float _radius = 1.0f;
        private float _groundY;
        private bool _hasBounds;
        private bool _frameSelection;
        private Vector2 _menuPosition;
        private int _openMenuDelay = -1;
        private ModelImportSettings? _overlaySettings;
        private string? _overlaySelectedMesh;
        private string? _overlaySelectedSlot;
        private readonly Dictionary<string, (string Key, float[] Points, List<(int A, int B)> Edges)> _hulls = new(StringComparer.Ordinal);

        public ModelPreview(string id) => _id = id;

        public ModelPreviewMode Mode { get; set; } = ModelPreviewMode.Materials;
        // A renderer material to draw in place of a material GUID (Edit Here's Auto Apply draft), or 0.
        public Func<string, ulong>? MaterialOverride { get; set; }
        public bool Wireframe { get; set; }
        public bool Normals { get; set; }
        public bool Ground { get; set; } = true;
        public bool HumanReference { get; set; }
        public bool Flat { get; set; }
        // The collision overlay: hulls (and, with CollisionTriangles, the triangles of meshes in triangle mode) built from
        // the draft settings. The eyes: the whole model's hull and the meshes and submeshes left out.
        public bool CollisionOverlay { get; set; }
        public bool CollisionTriangles { get; set; }
        public bool CollisionShowWhole { get; set; }
        public HashSet<string> CollisionHiddenMeshes { get; } = new(StringComparer.Ordinal);
        public HashSet<string> CollisionHiddenSubmeshes { get; } = new(StringComparer.Ordinal);
        public int DrawCount { get; private set; }
        public int TriangleCount { get; private set; }

        // Opens the preview menu after the given number of frames (test hook).
        public void OpenMenu(int frames) => _openMenuDelay = frames;

        // Frames the selection (or the whole model) on the next frame.
        public void Frame() => _frameSelection = true;

        public static string ModeLabel(ModelPreviewMode mode) => mode switch
        {
            ModelPreviewMode.Isolate => "Isolate Selection",
            ModelPreviewMode.Slots => "Material Slots",
            ModelPreviewMode.UVChecker => "UV Checker",
            _ => "Materials",
        };

        // selectedMesh / selectedSlot: the mesh (and optionally its material slot) the Contents list has selected.
        public void OnGUI(ModelImportDriver? driver, string? selectedMesh, string? selectedSlot, Vector2 size)
        {
            using var canvas = Gui.Canvas(_id, size);
            Painter draw = canvas.Draw;
            Rect area = Rect.FromXYWH(0.0f, 0.0f, size.x, size.y);
            draw.RectFilled(area, new Color32(46, 48, 54, 255), 4.0f);
            using var region = Gui.Region("##model_preview_region", area, out _);
            if (!region.IsOpen)
                return;
            _state.TextureId = _view;
            Gui.SceneView("##model_preview_view", ref _state, "No 3D renderer", size);
            UpdateCamera();
            UpdateView(driver, selectedMesh, selectedSlot);
            _overlaySettings = driver?.Draft;
            _overlaySelectedMesh = selectedMesh;
            _overlaySelectedSlot = selectedSlot;
            DrawOverlay(size);
            DrawModeChip(size);
            DrawMenuButton();
            DrawMenu();
        }

        // ------------------------------------------------------------
        // Menu
        // ------------------------------------------------------------
        private void DrawMenuButton()
        {
            Rect button = Rect.FromXYWH(4.0f, 4.0f, 22.0f, 22.0f);
            Result hit = Gui.HitArea("##model_preview_menu", button);
            Gui.Tooltip("Preview settings");
            Painter draw = Gui.Draw;
            Color32 fill = Style.Color(hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button);
            draw.RectFilled(button, new Color32(fill.r, fill.g, fill.b, 220), 2.0f);
            draw.Icon(Icon.Settings, button.Center, 14.0f, Style.Color(StyleColor.Text));
            if (hit.Clicked() || _openMenuDelay == 0)
            {
                _menuPosition = new Vector2(button.min.x, button.max.y + 2.0f);
                Gui.OpenPopup("model_preview_menu");
            }
            if (_openMenuDelay >= 0)
                _openMenuDelay--;
        }

        private void DrawMenu()
        {
            using var popup = Gui.Popup("model_preview_menu", _menuPosition, new Vector2(MenuWidth, 0.0f));
            if (!popup.IsOpen)
                return;
            float headerHeight = Gui.MeasureText("A").y + 6.0f;
            float height = 4.0f + headerHeight * 3.0f + (MenuRowHeight + 2.0f) * (CollisionOverlay ? 14.0f : 12.0f) + 6.0f;
            using var canvas = Gui.Canvas("##model_preview_menu_rows", new Vector2(MenuWidth, height));
            Painter draw = canvas.Draw;
            float inner = MenuWidth - 8.0f;
            float y = 4.0f;
            void Header(string text)
            {
                using (Gui.Font(FontStyle.Bold))
                    draw.Text(new Vector2(6.0f, y + 2.0f), Style.Color(StyleColor.TextDim), text);
                y += headerHeight;
            }
            bool Row(string id, Icon icon, string label, bool on, ToggleDot dot, string? tooltip = null)
            {
                bool clicked = ToggleButton.Draw(draw, id, Rect.FromXYWH(4.0f, y, inner, MenuRowHeight), icon, null, label, null, tooltip, on, true, dot).Clicked();
                y += MenuRowHeight + 2.0f;
                return clicked;
            }
            bool IndentedRow(string id, Icon icon, string label, bool on, ToggleDot dot, string? tooltip = null)
            {
                bool clicked = ToggleButton.Draw(draw, id, Rect.FromXYWH(18.0f, y, inner - 14.0f, MenuRowHeight), icon, null, label, null, tooltip, on, true, dot).Clicked();
                y += MenuRowHeight + 2.0f;
                return clicked;
            }

            Header("View");
            if (Row("##materials", Icon.Material, "Materials", Mode == ModelPreviewMode.Materials, ToggleDot.Radio, "Mapped materials, else the default material"))
                Mode = ModelPreviewMode.Materials;
            if (Row("##isolate", Icon.Eye, "Isolate Selection", Mode == ModelPreviewMode.Isolate, ToggleDot.Radio, "The selected mesh or submesh in colour, the rest ghosted"))
                Mode = ModelPreviewMode.Isolate;
            if (Row("##slots", Icon.Cards, "Material Slots", Mode == ModelPreviewMode.Slots, ToggleDot.Radio, "A distinct hue per material slot"))
                Mode = ModelPreviewMode.Slots;
            if (Row("##uv", Icon.SceneGrid, "UV Checker", Mode == ModelPreviewMode.UVChecker, ToggleDot.Radio, "A checker texture on every submesh"))
                Mode = ModelPreviewMode.UVChecker;
            Header("Overlays");
            if (Row("##wire", Icon.Wire, "Wireframe", Wireframe, ToggleDot.Check))
                Wireframe = !Wireframe;
            if (Row("##normals", Icon.Move, "Normals", Normals, ToggleDot.Check))
                Normals = !Normals;
            if (Row("##collision", Icon.Physics, "Collision", CollisionOverlay, ToggleDot.Check, "The collision the draft settings cook; the eyes in the Collision tab pick what shows"))
                CollisionOverlay = !CollisionOverlay;
            if (CollisionOverlay)
            {
                if (IndentedRow("##collision_hull", Icon.Physics, "Hull", !CollisionTriangles, ToggleDot.Radio, "Only the convex hulls"))
                    CollisionTriangles = false;
                if (IndentedRow("##collision_tris", Icon.Wire, "Hull and Triangles", CollisionTriangles, ToggleDot.Radio, "Also the triangles of meshes that cook a triangle mesh"))
                    CollisionTriangles = true;
            }
            if (Row("##ground", Icon.SceneGrid, "Grid and Shadow", Ground, ToggleDot.Check))
                Ground = !Ground;
            if (Row("##human", Icon.Actor, "1.8 m Reference", HumanReference, ToggleDot.Check, "A human-height marker to catch unit mistakes"))
                HumanReference = !HumanReference;
            Header("Light");
            if (Row("##studio", Icon.Light, "Studio", !Flat, ToggleDot.Radio))
                Flat = false;
            if (Row("##flat", Icon.Sphere, "Flat", Flat, ToggleDot.Radio, "Unlit: the slots' base colours without shading"))
                Flat = true;
            if (Row("##frame", Icon.Camera, "Frame Selection", false, ToggleDot.None))
            {
                Frame();
                Gui.ClosePopup();
            }
        }

        private void DrawModeChip(Vector2 size)
        {
            string text = ModeLabel(Mode) + (Flat ? " · Flat" : string.Empty) + (CollisionOverlay ? " · Collision" : string.Empty);
            Vector2 measure = Gui.MeasureText(text);
            Rect chip = Rect.FromXYWH(size.x - measure.x - 18.0f, 6.0f, measure.x + 12.0f, measure.y + 6.0f);
            Painter draw = Gui.Draw;
            draw.RectFilled(chip, new Color32(20, 22, 26, 190), 3.0f);
            draw.Text(new Vector2(chip.min.x + 6.0f, chip.min.y + 3.0f), Style.Color(StyleColor.Text), text);
        }

        // ------------------------------------------------------------
        // Camera
        // ------------------------------------------------------------
        private void UpdateCamera()
        {
            Vector2 drag = new(_state.DragLeft.x + _state.DragRight.x, _state.DragLeft.y + _state.DragRight.y);
            _yaw += drag.x * 0.01f;
            _pitch = Math.Clamp(_pitch + drag.y * 0.01f, -1.4f, 1.4f);
            if (_state.Wheel != 0.0f)
                _zoom = Math.Clamp(_zoom * MathF.Pow(0.9f, _state.Wheel), 0.05f, 8.0f);
            if (_state.DragMiddle.x != 0.0f || _state.DragMiddle.y != 0.0f)
            {
                (Vector3 _, Vector3 right, Vector3 up) = Basis();
                float scale = Distance() * 2.0f * MathF.Tan(FovY * 0.5f) / MathF.Max(_state.PixelSize.y, 1.0f);
                _pan = new Vector3(_pan.x - (right.x * _state.DragMiddle.x - up.x * _state.DragMiddle.y) * scale,
                    _pan.y - (right.y * _state.DragMiddle.x - up.y * _state.DragMiddle.y) * scale,
                    _pan.z - (right.z * _state.DragMiddle.x - up.z * _state.DragMiddle.y) * scale);
            }
        }

        private Vector3 Target => new(_center.x + _pan.x, _center.y + _pan.y, _center.z + _pan.z);

        private float Distance() => _radius / MathF.Sin(FovY * 0.5f) * 1.1f * _zoom;

        private Vector3 Eye()
        {
            float distance = Distance();
            float cosPitch = MathF.Cos(_pitch);
            Vector3 target = Target;
            return new Vector3(target.x + MathF.Sin(_yaw) * cosPitch * distance, target.y + MathF.Sin(_pitch) * distance,
                target.z - MathF.Cos(_yaw) * cosPitch * distance);
        }

        private (Vector3 Forward, Vector3 Right, Vector3 Up) Basis()
        {
            Vector3 eye = Eye();
            Vector3 target = Target;
            Vector3 forward = Normalize(new Vector3(target.x - eye.x, target.y - eye.y, target.z - eye.z));
            Vector3 right = Normalize(Cross(new Vector3(0.0f, 1.0f, 0.0f), forward));
            return (forward, right, Cross(forward, right));
        }

        // ------------------------------------------------------------
        // Draws
        // ------------------------------------------------------------
        private void UpdateView(ModelImportDriver? driver, string? selectedMesh, string? selectedSlot)
        {
            int width = _state.PixelWidth;
            int height = _state.PixelHeight;
            if (SceneViews.HasRenderer() == 0 || width <= 0 || height <= 0)
                return;
            if (_view == 0)
            {
                _view = SceneViews.Create(width, height);
                (_width, _height) = (width, height);
                if (_view != 0)
                    SceneViews.SetFlags(_view, SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            }
            else if (width != _width || height != _height)
            {
                SceneViews.Resize(_view, width, height);
                (_width, _height) = (width, height);
            }
            if (_view == 0)
                return;

            BuildDraws(driver, selectedMesh, selectedSlot);
            SceneViews.Camera camera = default;
            camera.Eye = Eye();
            camera.Target = Target;
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            camera.FovY = FovY;
            camera.NearZ = MathF.Max(_radius * 0.01f, 0.01f);
            camera.FarZ = MathF.Max(_radius * 40.0f, 50.0f);
            camera.ClearColor = new Color(0.0f, 0.0f, 0.0f, 0.0f);
            SceneViews.SetCamera(_view, &camera);
            SceneViews.MaterialDraw[] draws = _draws.ToArray();
            fixed (SceneViews.MaterialDraw* p = draws)
                SceneViews.SetMaterialDraws(_view, p, (uint)draws.Length);
        }

        private void BuildDraws(ModelImportDriver? driver, string? selectedMesh, string? selectedSlot)
        {
            _draws.Clear();
            _overlay.Clear();
            DrawCount = 0;
            TriangleCount = 0;
            if (driver is null || driver.Guid.Length == 0)
                return;
            if (_modelGuid != driver.Guid || (_model.Value != 0 && Resources.IsStale(_model)))
            {
                if (_model.Value != 0)
                    _model.Dispose();
                _modelGuid = driver.Guid;
                uint type = Resources.FindType(Resources.ModelType);
                _model = type != 0 && ResourceID.TryParse(driver.Guid, out ResourceID id) ? Resources.Acquire(type, id) : default;
            }
            if (_model.Value == 0 || _model.State != ResourceState.Ready || !Resources.GetModel(_model, out ModelInfo info))
                return;
            if (!_hasBounds)
            {
                SetBounds(new Vector3(info.BoundsMin[0], info.BoundsMin[1], info.BoundsMin[2]), new Vector3(info.BoundsMax[0], info.BoundsMax[1], info.BoundsMax[2]));
                _hasBounds = true;
            }
            _groundY = info.BoundsMin[1];
            LoadRaw(driver);

            Dictionary<string, AssetItem> items = driver.Items.Where(i => i.Kind == MeshAssets.SubmeshKind && i.Guid.Length > 0)
                .GroupBy(i => i.Guid, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            List<string> slots = driver.Contents.Materials.Select(m => m.Name).ToList();
            bool anySelected = selectedMesh is not null;
            Vector3 frameMin = default, frameMax = default;
            bool frameAny = false;
            for (int m = 0; m < info.PartCount; m++)
            {
                if (!Resources.GetModelPart(_model, m, out ModelPartInfo part))
                    continue;
                string mesh = string.Empty, slot = string.Empty, itemGuid = string.Empty;
                if (Resources.GetModelPartItem(_model, m, out ResourceGUID item) && items.TryGetValue(item.ToString(), out AssetItem? meta))
                {
                    itemGuid = meta.Guid;
                    mesh = ModelSubmeshes.MeshOf(meta);
                    slot = ModelSubmeshes.NameOf(meta);
                }
                if (mesh.Length > 0 && !driver.Draft.IsMeshImported(mesh))
                    continue;
                bool selected = anySelected && mesh == selectedMesh && (selectedSlot is null || slot == selectedSlot);
                (FbxContents.Material? source, int slotIndex) = (driver.Contents.Materials.FirstOrDefault(s => s.Name == slot), slots.IndexOf(slot));
                ulong material = Mode switch
                {
                    ModelPreviewMode.Isolate when anySelected && !selected => Tint(0.16f, 0.17f, 0.19f, false),
                    ModelPreviewMode.Slots => SlotTint(slotIndex),
                    ModelPreviewMode.UVChecker => Tint(1.0f, 1.0f, 1.0f, true),
                    _ => Flat ? Tint(source?.BaseColor[0] ?? 0.8f, source?.BaseColor[1] ?? 0.8f, source?.BaseColor[2] ?? 0.8f, false) : MaterialFor(driver, itemGuid, slot),
                };
                SceneViews.MaterialDraw entry = default;
                entry.Mesh = part.Mesh;
                entry.Material = material;
                float[] world = new float[16];
                for (int i = 0; i < 16; i++)
                    world[i] = entry.World[i] = part.World[i];
                _draws.Add(entry);
                TriangleCount += part.TriangleCount;
                if (itemGuid.Length > 0 && _raw.Parts.TryGetValue(itemGuid, out MeshAssets.RawPart? raw))
                {
                    _overlay.Add((raw, world, selected));
                    if (_frameSelection && (selected || !anySelected))
                        GrowBounds(raw, world, ref frameMin, ref frameMax, ref frameAny);
                }
            }
            DrawCount = _draws.Count;
            if (_frameSelection)
            {
                _frameSelection = false;
                if (frameAny)
                    SetBounds(frameMin, frameMax);
                else
                    SetBounds(new Vector3(info.BoundsMin[0], info.BoundsMin[1], info.BoundsMin[2]), new Vector3(info.BoundsMax[0], info.BoundsMax[1], info.BoundsMax[2]));
                (_pan, _zoom) = (default, 1.0f);
            }
        }

        private void SetBounds(Vector3 min, Vector3 max)
        {
            _center = new Vector3((min.x + max.x) * 0.5f, (min.y + max.y) * 0.5f, (min.z + max.z) * 0.5f);
            float dx = max.x - min.x, dy = max.y - min.y, dz = max.z - min.z;
            _radius = MathF.Max(MathF.Sqrt(dx * dx + dy * dy + dz * dz) * 0.5f, 0.05f);
        }

        private static void GrowBounds(MeshAssets.RawPart part, float[] world, ref Vector3 min, ref Vector3 max, ref bool any)
        {
            float[] p = part.Positions;
            int step = Math.Max(1, part.VertexCount / 4000);
            for (int v = 0; v < part.VertexCount; v += step)
            {
                Vector3 w = Transform(world, p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);
                if (!any)
                {
                    min = max = w;
                    any = true;
                    continue;
                }
                min = new Vector3(MathF.Min(min.x, w.x), MathF.Min(min.y, w.y), MathF.Min(min.z, w.z));
                max = new Vector3(MathF.Max(max.x, w.x), MathF.Max(max.y, w.y), MathF.Max(max.z, w.z));
            }
        }

        // The raw submeshes (Library .xrv) for the overlays, re-read when the file changes.
        private void LoadRaw(ModelImportDriver driver)
        {
            if (ProjectService.Assets is not { } assets || assets.Pipeline.FindFile(driver.Guid, MeshAssets.RawMeshExtension) is not string file)
            {
                _raw.Parts.Clear();
                return;
            }
            long time = File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : 0;
            if (file == _raw.File && time == _raw.Time)
                return;
            _raw.File = file;
            _raw.Time = time;
            _raw.Parts.Clear();
            try
            {
                ChunkFile chunks = ChunkFile.Parse(File.ReadAllBytes(file));
                Dictionary<string, AssetItem> items = driver.Items.GroupBy(i => i.Guid, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                foreach (ChunkItem item in chunks.Items)
                    if (items.TryGetValue(item.Guid, out AssetItem? meta))
                        _raw.Parts[item.Guid] = MeshAssets.ReadRawPart(new AssetDataItem(meta.Kind, meta.Path, item.Chunks));
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _raw.Parts.Clear();
            }
        }

        // A submesh's material in Materials mode: its resolved .xcm, or a tint of its FBX material's base colour while
        // that isn't extracted.
        private ulong MaterialFor(ModelImportDriver driver, string itemGuid, string slot)
        {
            if (itemGuid.Length == 0)
                return 0;
            string? guid = driver.Draft.Resolve(itemGuid, slot, out string? pending);
            if (guid is not null)
                return Mapped(guid);
            if (pending is not null && driver.Contents.Materials.FirstOrDefault(m => m.Name == pending) is { } source)
                return Tint(source.BaseColor[0], source.BaseColor[1], source.BaseColor[2], false);
            return 0;
        }

        private ulong Mapped(string? guid)
        {
            if (guid is null)
                return 0;
            if (MaterialOverride?.Invoke(guid) is ulong draft and not 0)
                return draft;
            if (!_materials.TryGetValue(guid, out ResourceHandle handle) || (handle.Value != 0 && Resources.IsStale(handle)))
            {
                if (handle.Value != 0)
                    handle.Dispose();
                uint type = Resources.FindType(Resources.MaterialType);
                handle = type != 0 && ResourceID.TryParse(guid, out ResourceID id) ? Resources.Acquire(type, id) : default;
                _materials[guid] = handle;
            }
            return handle.Value != 0 && handle.State == ResourceState.Ready ? Resources.ResolveMaterial(handle) : 0;
        }

        private ulong SlotTint(int index)
        {
            float hue = index < 0 ? 0.0f : (index * 0.618034f) % 1.0f;
            (float r, float g, float b) = Hsv(hue, index < 0 ? 0.0f : 0.55f, 0.85f);
            return Tint(r, g, b, false);
        }

        // A transient renderer material: the built-in lit (or, in Flat, unlit) shader with a colour and optionally the
        // checker texture. 0 until the shader (and texture) are loaded.
        private ulong Tint(float r, float g, float b, bool checker)
        {
            string key = $"{Flat}|{r:0.###}|{g:0.###}|{b:0.###}|{checker}";
            if (_tints.TryGetValue(key, out ulong cached))
                return cached;
            ref ResourceHandle shader = ref Flat ? ref _unlitShader : ref _litShader;
            if (shader.Value == 0)
                shader = AcquireByGuid(Resources.ShaderType, Flat ? EngineAssets.UnlitShader : EngineAssets.LitShader);
            if (shader.Value == 0 || shader.State != ResourceState.Ready)
                return 0;
            SceneViews.MaterialDesc desc = default;
            desc.Shader = Resources.GetShader(shader);
            desc.Params[0] = r;
            desc.Params[1] = g;
            desc.Params[2] = b;
            desc.Params[3] = 1.0f;
            desc.Params[4] = 0.35f;
            if (checker)
            {
                if (_checker.Value == 0)
                    _checker = AcquireByGuid(Resources.TextureType, EngineAssets.CheckerTexture);
                if (_checker.Value == 0 || _checker.State != ResourceState.Ready || !Resources.GetTexture(_checker, out TextureInfo texture))
                    return 0;
                desc.Textures[0] = texture.TextureId;
            }
            ulong material = desc.Shader != 0 ? SceneViews.CreateMaterial(&desc) : 0;
            if (material != 0)
                _tints[key] = material;
            return material;
        }

        private static ResourceHandle AcquireByGuid(string typeName, string guid)
        {
            uint type = Resources.FindType(typeName);
            return type != 0 && guid.Length > 0 && ResourceID.TryParse(guid, out ResourceID id) ? Resources.Acquire(type, id) : default;
        }

        // ------------------------------------------------------------
        // Overlays
        // ------------------------------------------------------------
        private bool Project(Vector2 size, Vector3 p, out Vector2 screen)
        {
            screen = default;
            Vector3 eye = Eye();
            (Vector3 forward, Vector3 right, Vector3 up) = Basis();
            Vector3 d = new(p.x - eye.x, p.y - eye.y, p.z - eye.z);
            float vz = Dot(d, forward);
            if (vz <= 1e-4f || size.y <= 0.0f)
                return false;
            float t = MathF.Tan(FovY * 0.5f);
            float aspect = size.x / size.y;
            screen = new Vector2((Dot(d, right) / (vz * t * aspect) * 0.5f + 0.5f) * size.x, (0.5f - Dot(d, up) / (vz * t) * 0.5f) * size.y);
            return true;
        }

        private void DrawOverlay(Vector2 size)
        {
            Painter draw = Gui.Draw;
            if (Ground && _hasBounds)
                DrawGround(draw, size);
            if (Wireframe)
                DrawWireframe(draw, size);
            if (Normals)
                DrawNormals(draw, size);
            if (CollisionOverlay && _overlaySettings is { } settings)
                DrawCollision(draw, size, settings);
            if (HumanReference && _hasBounds)
                DrawHuman(draw, size);
            string stats = $"{DrawCount} draw(s) · {FormatCount(TriangleCount)} tris";
            Vector2 measure = Gui.MeasureText(stats);
            draw.Text(new Vector2(size.x - measure.x - 8.0f, size.y - measure.y - 4.0f), Style.Color(StyleColor.TextDim), stats);
        }

        private void DrawGround(Painter draw, Vector2 size)
        {
            float extent = MathF.Max(_radius * 1.6f, 0.5f);
            float step = extent > 8.0f ? 1.0f : extent > 2.0f ? 0.5f : extent > 0.8f ? 0.25f : 0.1f;
            int lines = Math.Min((int)(extent / step), 40);
            float cx = MathF.Round(_center.x / step) * step, cz = MathF.Round(_center.z / step) * step;
            float y = _groundY;

            const int segments = 28;
            float shadowX = _radius * 0.7f, shadowZ = _radius * 0.7f;
            Color32 shadow = new(0, 0, 0, 70);
            if (Project(size, new Vector3(_center.x, y, _center.z), out Vector2 middle))
                for (int i = 0; i < segments; i++)
                {
                    float a0 = i * MathF.Tau / segments, a1 = (i + 1) * MathF.Tau / segments;
                    if (Project(size, new Vector3(_center.x + MathF.Cos(a0) * shadowX, y, _center.z + MathF.Sin(a0) * shadowZ), out Vector2 p0) &&
                        Project(size, new Vector3(_center.x + MathF.Cos(a1) * shadowX, y, _center.z + MathF.Sin(a1) * shadowZ), out Vector2 p1))
                        draw.TriangleFilled(middle, p0, p1, shadow);
                }

            Color32 line = new(255, 255, 255, 26);
            Color32 axis = new(255, 255, 255, 60);
            for (int i = -lines; i <= lines; i++)
            {
                float o = i * step;
                Color32 c = i == 0 ? axis : line;
                if (Project(size, new Vector3(cx + o, y, cz - lines * step), out Vector2 a) && Project(size, new Vector3(cx + o, y, cz + lines * step), out Vector2 b))
                    draw.Line(a, b, c, 1.0f);
                if (Project(size, new Vector3(cx - lines * step, y, cz + o), out a) && Project(size, new Vector3(cx + lines * step, y, cz + o), out b))
                    draw.Line(a, b, c, 1.0f);
            }
        }

        private void DrawWireframe(Painter draw, Vector2 size)
        {
            int budget = MaxWireTriangles;
            foreach ((MeshAssets.RawPart part, float[] world, bool selected) in _overlay.OrderByDescending(o => o.Selected))
            {
                Color32 color = selected ? new Color32(255, 200, 90, 150) : new Color32(150, 210, 255, 70);
                float[] p = part.Positions;
                for (int i = 0; i + 2 < part.Indices.Length && budget > 0; i += 3, budget--)
                {
                    uint a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                    if (!Project(size, Transform(world, p[a * 3], p[a * 3 + 1], p[a * 3 + 2]), out Vector2 sa) ||
                        !Project(size, Transform(world, p[b * 3], p[b * 3 + 1], p[b * 3 + 2]), out Vector2 sb) ||
                        !Project(size, Transform(world, p[c * 3], p[c * 3 + 1], p[c * 3 + 2]), out Vector2 sc))
                        continue;
                    draw.Line(sa, sb, color, 1.0f);
                    draw.Line(sb, sc, color, 1.0f);
                    draw.Line(sc, sa, color, 1.0f);
                }
            }
        }

        private static readonly Color32 _collisionColor = new(124, 196, 127, 255);
        private static readonly Color32 _submeshCollisionColor = new(110, 205, 215, 255);

        private static string SlotOf(MeshAssets.RawPart part) => part.MaterialName.Length > 0 ? part.MaterialName : $"material{part.MaterialIndex}";

        // A hull of the given parts' world-placed points with its unique edges, cached by key.
        private (float[] Points, List<(int A, int B)> Edges) HullOf(string id, string key, IEnumerable<(MeshAssets.RawPart Part, float[] World, bool Selected)> parts, int limit)
        {
            if (_hulls.TryGetValue(id, out var cached) && cached.Key == key)
                return (cached.Points, cached.Edges);
            List<float> points = new();
            foreach ((MeshAssets.RawPart part, float[] world, _) in parts)
            {
                float[] p = part.Positions;
                for (int v = 0; v < part.VertexCount; v++)
                {
                    Vector3 w = Transform(world, p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);
                    points.Add(w.x);
                    points.Add(w.y);
                    points.Add(w.z);
                }
            }
            ConvexHull3D hull = ConvexHull3D.Build(points.ToArray(), Math.Clamp(limit, 4, 255));
            HashSet<(int, int)> seen = new();
            List<(int A, int B)> edges = new();
            if (hull.IsValid)
                for (int t = 0; t + 2 < hull.Triangles.Length; t += 3)
                    for (int e = 0; e < 3; e++)
                    {
                        int a = (int)hull.Triangles[t + e], b = (int)hull.Triangles[t + (e + 1) % 3];
                        if (seen.Add((Math.Min(a, b), Math.Max(a, b))))
                            edges.Add((a, b));
                    }
            _hulls[id] = (key, hull.Points, edges);
            return (hull.Points, edges);
        }

        private void DrawHull(Painter draw, Vector2 size, (float[] Points, List<(int A, int B)> Edges) hull, Color32 color, float thickness)
        {
            float[] p = hull.Points;
            foreach ((int a, int b) in hull.Edges)
                if (Project(size, new Vector3(p[a * 3], p[a * 3 + 1], p[a * 3 + 2]), out Vector2 sa) &&
                    Project(size, new Vector3(p[b * 3], p[b * 3 + 1], p[b * 3 + 2]), out Vector2 sb))
                    draw.Line(sa, sb, color, thickness);
        }

        private void DrawCollision(Painter draw, Vector2 size, ModelImportSettings settings)
        {
            string version = $"{_raw.File}|{_raw.Time}|{_overlay.Count}";
            if (CollisionShowWhole && _overlay.Count > 0)
            {
                var whole = HullOf("\u0001whole", $"{version}|{settings.MaxHullVertices}", _overlay, settings.MaxHullVertices);
                DrawHull(draw, size, whole, new Color32(190, 235, 170, 170), 1.0f);
            }
            int budget = MaxWireTriangles;
            foreach (IGrouping<string, (MeshAssets.RawPart Part, float[] World, bool Selected)> mesh in _overlay.GroupBy(o => MeshAssets.MeshNameOf(o.Part)))
            {
                string mode = settings.CollisionModeOf(mesh.Key);
                if (mode == "none" || CollisionHiddenMeshes.Contains(mesh.Key))
                    continue;
                bool meshSelected = _overlaySelectedMesh == mesh.Key;
                bool selected = meshSelected && _overlaySelectedSlot is null;
                Color32 color = selected ? _collisionColor : new Color32(_collisionColor.r, _collisionColor.g, _collisionColor.b, 150);
                int limit = settings.MaxHullOf(mesh.Key);
                DrawHull(draw, size, HullOf(mesh.Key, $"{version}|{limit}", mesh, limit), color, selected ? 1.6f : 1.0f);
                List<IGrouping<string, (MeshAssets.RawPart Part, float[] World, bool Selected)>> slots = mesh.GroupBy(o => SlotOf(o.Part)).ToList();
                if (slots.Count > 1)
                    foreach (IGrouping<string, (MeshAssets.RawPart Part, float[] World, bool Selected)> slot in slots)
                    {
                        string path = $"{mesh.Key}/{slot.Key}";
                        if (CollisionHiddenSubmeshes.Contains(path))
                            continue;
                        bool slotSelected = meshSelected && _overlaySelectedSlot == slot.Key;
                        Color32 slotColor = new(_submeshCollisionColor.r, _submeshCollisionColor.g, _submeshCollisionColor.b, (byte)(slotSelected ? 255 : 110));
                        DrawHull(draw, size, HullOf(path, $"{version}|{limit}", slot, limit), slotColor, slotSelected ? 1.6f : 1.0f);
                    }
                if (!CollisionTriangles || mode != "mesh")
                    continue;
                Color32 wire = new(151, 196, 89, (byte)(meshSelected ? 120 : 70));
                foreach ((MeshAssets.RawPart part, float[] world, _) in mesh)
                {
                    if (CollisionHiddenSubmeshes.Contains($"{mesh.Key}/{SlotOf(part)}"))
                        continue;
                    float[] p = part.Positions;
                    for (int i = 0; i + 2 < part.Indices.Length && budget > 0; i += 3, budget--)
                    {
                        uint a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                        if (!Project(size, Transform(world, p[a * 3], p[a * 3 + 1], p[a * 3 + 2]), out Vector2 sa) ||
                            !Project(size, Transform(world, p[b * 3], p[b * 3 + 1], p[b * 3 + 2]), out Vector2 sb) ||
                            !Project(size, Transform(world, p[c * 3], p[c * 3 + 1], p[c * 3 + 2]), out Vector2 sc))
                            continue;
                        draw.Line(sa, sb, wire, 1.0f);
                        draw.Line(sb, sc, wire, 1.0f);
                        draw.Line(sc, sa, wire, 1.0f);
                    }
                }
            }
        }

        private void DrawNormals(Painter draw, Vector2 size)
        {
            int total = _overlay.Sum(o => o.Part.Normals is null ? 0 : o.Part.VertexCount);
            int step = Math.Max(1, total / MaxNormals);
            float length = _radius * 0.05f;
            foreach ((MeshAssets.RawPart part, float[] world, bool selected) in _overlay)
            {
                if (part.Normals is null)
                    continue;
                Color32 color = selected ? new Color32(255, 200, 90, 220) : new Color32(120, 220, 140, 160);
                float[] p = part.Positions, n = part.Normals;
                for (int v = 0; v < part.VertexCount; v += step)
                {
                    Vector3 origin = Transform(world, p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);
                    Vector3 dir = Normalize(TransformDirection(world, n[v * 3], n[v * 3 + 1], n[v * 3 + 2]));
                    if (Project(size, origin, out Vector2 a) && Project(size, new Vector3(origin.x + dir.x * length, origin.y + dir.y * length, origin.z + dir.z * length), out Vector2 b))
                        draw.Line(a, b, color, 1.0f);
                }
            }
        }

        private void DrawHuman(Painter draw, Vector2 size)
        {
            float x = _center.x + _radius * 0.8f, z = _center.z, y = _groundY;
            Color32 color = new(240, 170, 80, 220);
            if (!Project(size, new Vector3(x, y, z), out Vector2 foot) || !Project(size, new Vector3(x, y + HumanHeight, z), out Vector2 head))
                return;
            draw.Line(foot, head, color, 2.0f);
            float tick = 5.0f;
            draw.Line(new Vector2(foot.x - tick, foot.y), new Vector2(foot.x + tick, foot.y), color, 2.0f);
            draw.Line(new Vector2(head.x - tick, head.y), new Vector2(head.x + tick, head.y), color, 2.0f);
            if (Project(size, new Vector3(x, y + HumanHeight - 0.12f, z), out Vector2 skull))
                draw.Circle(skull, MathF.Max(MathF.Abs(skull.y - head.y), 3.0f), color, 1.5f);
            draw.Text(new Vector2(head.x + 8.0f, head.y - 6.0f), color, "1.8 m");
        }

        private static string FormatCount(int count) => count >= 1000 ? $"{count / 1000.0f:0.#}k" : count.ToString();

        private static Vector3 Transform(float[] m, float x, float y, float z) =>
            new(x * m[0] + y * m[4] + z * m[8] + m[12], x * m[1] + y * m[5] + z * m[9] + m[13], x * m[2] + y * m[6] + z * m[10] + m[14]);

        private static Vector3 TransformDirection(float[] m, float x, float y, float z) =>
            new(x * m[0] + y * m[4] + z * m[8], x * m[1] + y * m[5] + z * m[9], x * m[2] + y * m[6] + z * m[10]);

        private static (float, float, float) Hsv(float h, float s, float v)
        {
            float c = v * s, x = c * (1.0f - MathF.Abs(h * 6.0f % 2.0f - 1.0f)), m = v - c;
            (float r, float g, float b) = (int)(h * 6.0f) switch
            {
                0 => (c, x, 0.0f),
                1 => (x, c, 0.0f),
                2 => (0.0f, c, x),
                3 => (0.0f, x, c),
                4 => (x, 0.0f, c),
                _ => (c, 0.0f, x),
            };
            return (r + m, g + m, b + m);
        }

        private static Vector3 Cross(Vector3 a, Vector3 b) => new(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);
        private static float Dot(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

        private static Vector3 Normalize(Vector3 v)
        {
            float length = MathF.Sqrt(Dot(v, v));
            return length > 0.0f ? new Vector3(v.x / length, v.y / length, v.z / length) : new Vector3(0.0f, 0.0f, 1.0f);
        }

        public void Dispose()
        {
            if (_view != 0)
                SceneViews.Destroy(_view);
            _view = 0;
            foreach (ulong material in _tints.Values)
                SceneViews.DestroyMaterial(material);
            _tints.Clear();
            foreach (ResourceHandle handle in _materials.Values)
                if (handle.Value != 0)
                    handle.Dispose();
            _materials.Clear();
            foreach (ResourceHandle handle in new[] { _model, _litShader, _unlitShader, _checker })
                if (handle.Value != 0)
                    handle.Dispose();
            (_model, _litShader, _unlitShader, _checker) = (default, default, default, default);
            _modelGuid = string.Empty;
        }
    }
}
