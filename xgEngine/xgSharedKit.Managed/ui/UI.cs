// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.ui
{
    // The game's UI as a whole: the player's settings, the cursor, and what the input is doing.
    public static unsafe class UI
    {
        public static UIStatus Status
        {
            get
            {
                UIStatus status = new() { Size = (uint)sizeof(UIStatus) };
                if (UINative.Engine != 0)
                    UINative.XG_UIGetStatus(UINative.Engine, UINative.Module, &status);
                return status;
            }
        }

        // Don't shoot through a button.
        public static bool IsPointerOver => Status.PointerOverUI;
        // The device used last.
        public static UIDevice Device => Status.Device;

        // The player's own scale, on top of the screen's.
        public static float Scale
        {
            get => UINative.Engine == 0 ? 1.0f : UINative.XG_UIGetUserScale(UINative.Engine, UINative.Module);
            set => UINative.XG_UISetUserScale(UINative.Engine, UINative.Module, Math.Clamp(value, 0.25f, 4.0f));
        }

        // What the game wants the cursor to be. A document that wants the pointer gets it while it is open.
        public static UICursorMode Cursor
        {
            get => _cursor;
            set
            {
                _cursor = value;
                UINative.XG_UISetCursorMode(UINative.Engine, UINative.Module, value);
            }
        }

        // Shortens transitions and animations to their end.
        public static bool ReduceMotion
        {
            get => _reduceMotion;
            set
            {
                _reduceMotion = value;
                UINative.XG_UISetReduceMotion(UINative.Engine, UINative.Module, value ? 1 : 0);
            }
        }

        private static UICursorMode _cursor;
        private static bool _reduceMotion;

        // What points at World and Texture documents: the mouse (the middle of the screen while the cursor is locked), always
        // the middle of the screen, or the ray PointerRay gives.
        public static UIPointerSource PointerSource
        {
            get => _source;
            set
            {
                _source = value;
                SendPointerSource();
            }
        }

        // For PointerSource.Ray: a hand, a VR controller.
        public static Ray PointerRay
        {
            get => _ray;
            set
            {
                _ray = value;
                SendPointerSource();
            }
        }

        // Presses what is pointed at in the scene, as the left mouse button does.
        public static bool PointerPressed
        {
            get => _pressed;
            set
            {
                if (_pressed == value)
                    return;
                _pressed = value;
                SendPointerSource();
            }
        }

        private static UIPointerSource _source;
        private static Ray _ray = new(new Vector3(0.0f, 0.0f, 0.0f), new Vector3(0.0f, 0.0f, 1.0f));
        private static bool _pressed;

        private static void SendPointerSource()
        {
            Vector3Abi origin = new(_ray.origin);
            Vector3Abi direction = new(_ray.direction);
            if (UINative.Engine != 0)
                UINative.XG_UISetPointerSource(UINative.Engine, UINative.Module, _source, &origin, &direction, _pressed ? 1 : 0);
        }

        internal static void ResetPointer()
        {
            _source = UIPointerSource.Mouse;
            _pressed = false;
            SendPointerSource();
        }

        // The ray of the main camera through a point of the screen, x and y from 0 (left, top) to 1.
        internal static bool TryScreenRay(float x, float y, out Ray ray)
        {
            ray = default;
            ActorID camera = Camera.Main;
            Span<TransformData> poses = stackalloc TransformData[1];
            if (camera.Value == 0 || !ComponentData.TryGet(camera, out CameraData lens) || Transform.GetWorlds([camera], poses) != 1)
                return false;
            UIStatus status = Status;
            float aspect = status.ViewHeight > 0.0f ? status.ViewWidth / status.ViewHeight : 16.0f / 9.0f;
            TransformData eye = poses[0];
            Camera.ViewBasis(eye, out Vector3 forward, out Vector3 up);
            Vector3 right = Vector3.Cross(up, forward), origin = new(eye.PositionX, eye.PositionY, eye.PositionZ);
            bool flat = lens.Projection == CameraProjection.Orthographic;
            float half = flat ? lens.OrthographicSize : MathF.Tan(lens.VerticalFovRadians(aspect) * 0.5f);
            Vector3 aside = right * ((x * 2.0f - 1.0f) * half * aspect) + up * ((1.0f - y * 2.0f) * half);
            ray = flat ? new Ray(origin + aside, forward) : new Ray(origin, (forward + aside).Normalized());
            return true;
        }

        // The nearest World or Texture document on a ray, whatever is solid before it. maxDistance 0 = any.
        public static bool Raycast(Ray ray, out UIHit hit, float maxDistance = 0.0f)
        {
            hit = default;
            UIRayHitAbi found = default;
            Vector3Abi origin = new(ray.origin);
            Vector3Abi direction = new(ray.direction);
            if (UINative.Engine == 0 || UINative.XG_UIRaycast(UINative.Engine, UINative.Module, &origin, &direction, maxDistance, &found) == 0)
                return false;
            uint document = found.Document;
            if (UIRuntime.Views.Find(v => v.Native == document) is not { } view)
                return false;
            hit = new UIHit
            {
                Document = view,
                Element = view.FindNative(found.Element),
                Point = new Vector3(found.Point.X, found.Point.Y, found.Point.Z),
                Distance = found.Distance,
                Position = new Vector2(found.X, found.Y),
            };
            return true;
        }

        // The size documents are made for unless they say otherwise (Project Settings > UI).
        public static void SetReferenceSize(float width, float height) => UINative.XG_UISetReferenceSize(UINative.Engine, UINative.Module, width, height);

        // Fonts tried, in order, when one lacks a letter.
        public static void SetFallbackFonts(ReadOnlySpan<ResourceGUID> fonts)
        {
            fixed (ResourceGUID* list = fonts)
                UINative.XG_UISetFallbackFonts(UINative.Engine, UINative.Module, list, (uint)fonts.Length);
        }

        // Covered parts of the screen's edges in pixels, for elements with Safe Area.
        public static void SetSafeArea(float left, float top, float right, float bottom)
        {
            float* insets = stackalloc float[] { left, top, right, bottom };
            UINative.XG_UISetSafeArea(UINative.Engine, UINative.Module, insets);
        }

        // The editor: where the Game view is in the window, and whether the game takes input.
        public static void SetGameViewRect(ulong view, float x, float y, float width, float height) => UINative.XG_UISetGameViewRect(UINative.Engine, UINative.Module, view, x, y, width, height);
        public static void SetInputActive(bool on) => UINative.XG_UISetInputActive(UINative.Engine, UINative.Module, on ? 1 : 0);
        public static void InvalidateAsset(ResourceGUID asset) => UINative.XG_UIInvalidateAsset(UINative.Engine, UINative.Module, &asset);

        // The engine's ids of the open documents of the Game view, topmost first, whichever module opened them.
        internal static uint[] Documents()
        {
            uint count = UINative.XG_UIGetDocuments(UINative.Engine, UINative.Module, null, 0);
            uint[] ids = new uint[count];
            fixed (uint* list = ids)
                count = UINative.XG_UIGetDocuments(UINative.Engine, UINative.Module, list, count);
            return count < ids.Length ? ids[..(int)count] : ids;
        }

        // The open documents this module opened, topmost first.
        public static List<UIView> Open => Documents().Select(id => UIRuntime.Views.Find(v => v.Native == id)).OfType<UIView>().ToList();
    }

    // Once a frame: hands out events before the game updates, and shows what changed after it.
    internal static unsafe class UIRuntime
    {
        public static readonly List<UIView> Views = new();
        public static readonly List<UIDocument> Documents = new();
        public static readonly List<UIInteractionArea> Areas = new();
        private static UIDevice _device = (UIDevice)uint.MaxValue;

        public static void Begin()
        {
            UITheme.SyncDefault();
            foreach (UIDocument document in Documents.ToArray())
                document.Sync(false);
            PumpEvents();
            foreach (UIDocument document in Documents.ToArray())
                document.PumpControls();
        }

        public static void End()
        {
            foreach (UIDocument document in Documents.ToArray())
                document.EndFrame();
            Place();
            Refresh();
        }

        // While the game isn't played: what is set up shows in the Game view with its preview values.
        public static void EditTick()
        {
            foreach (UIDocument document in Documents.ToArray())
                document.Sync(true);
            Place();
            Refresh();
        }

        // Once everything has moved.
        private static void Place()
        {
            foreach (UIDocument document in Documents)
                document.PlaceView();
            foreach (UIInteractionArea area in Areas)
                area.Sync();
        }

        // A press in the editor's preview since the last update.
        public static bool PreviewPressed;
        private static bool _previewDown;

        public static UIDocument? StartPreview(string document, ulong target, float scale)
        {
            if (!ResourceID.TryParse(document, out ResourceID id))
                return null;
            UIDocument made = new() { Document = new UIDocumentRef(id.File), OpenOnStart = false, OwnsActor = true, Previews = true, Target = target, TargetScale = scale };
            Actor.Create("UI Preview").AddComponent(made);
            made.Open();
            if (made.Play is not null)
                return made;
            StopPreviews();
            return null;
        }

        public static void StopPreviews()
        {
            foreach (UIDocument document in Documents.Where(d => d.Previews).ToArray())
                document.CloseNow();
        }

        // Before the plays of the preview go on: what was clicked.
        public static void BeginPreviews() => PumpEvents();

        public static void EndPreviews()
        {
            PreviewPressed = false;
            foreach (UIDocument document in Documents.Where(d => d.Previews).ToArray())
                document.EndFrame();
        }

        // The pointer goes to the document opened last, as over a modal one. command: a UICommand, or -1.
        public static void PreviewInput(float x, float y, float wheel, bool down, bool inside, int command)
        {
            if (Documents.LastOrDefault(d => d.Previews && d.View is not null)?.View is not { } view)
                return;
            PreviewPressed |= down && inside && !_previewDown || command >= 0;
            _previewDown = down;
            view.SendPointer(new UIPointer { X = x, Y = y, WheelY = wheel, Buttons = down ? 1u : 0u, Inside = inside ? 1u : 0u });
            if (command >= 0)
                view.SendCommand((UICommand)command);
        }

        private static void PumpEvents()
        {
            if (Views.Count == 0)
                return;
            UIEventAbi* events = stackalloc UIEventAbi[64];
            uint count;
            do
            {
                count = UINative.XG_UITakeEvents(UINative.Engine, UINative.Module, events, 64);
                for (int i = 0; i < count; i++)
                {
                    uint id = events[i].Document;
                    if (Views.Find(v => v.Native == id) is not { } view)
                        continue;
                    try
                    {
                        view.Dispatch(events[i].Type, events[i].Element, events[i].Value);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e);
                    }
                }
            }
            while (count == 64);
        }

        private static void Refresh()
        {
            if (Views.Count == 0)
                return;
            UIDevice device = UI.Device;
            foreach (UIView view in Views.ToArray())
            {
                if (view.Hidden || !view.IsOpen)
                    continue;
                try
                {
                    view.Refresh();
                    view.UpdateFollow();
                    UpdateIcons(view, device);
                }
                catch (Exception e)
                {
                    Debug.LogException(e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e);
                }
            }
            _device = device;
        }

        // Input Icons that name a control of an active Control Profile show the key or button it is bound to.
        private static void UpdateIcons(UIView view, UIDevice device)
        {
            foreach (UIElement element in view.AllElements)
            {
                if (element.Type != UIElementType.InputIcon)
                    continue;
                string control = element.GetText(UIProperty.Control);
                string shown = control is "Submit" or "Back" ? string.Empty : KeyOf(control, device) ?? control;
                if (element.GetText(UIProperty.Text) != shown)
                    element.Set(UIProperty.Text, shown);
            }
        }

        private static string? KeyOf(string control, UIDevice device)
        {
            for (int i = ControlSystem.Stack.Count - 1; i >= 0; i--)
                if (ControlSystem.Stack[i].Data.Find(control) is { } entry)
                {
                    foreach (ControlBinding binding in entry.Bindings)
                        foreach (string path in binding.IsComposite ? binding.Parts : new[] { binding.Path })
                            if (ControlPath.TryParse(path, out ControlPath parsed) && (parsed.Device == ControlDevice.Gamepad) == (device == UIDevice.Gamepad))
                                return binding.IsComposite && binding.Name.Length > 0 ? binding.Name : Spaced(path[(path.IndexOf('/') + 1)..]);
                }
            return null;
        }

        private static string Spaced(string name)
        {
            System.Text.StringBuilder text = new();
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && char.IsLower(name[i - 1]))
                    text.Append(' ');
                text.Append(name[i]);
            }
            return text.ToString();
        }

        // A .xui or .xuw was built again or is being edited: what shows it is made again.
        public static void AssetChanged(ResourceGUID guid)
        {
            string text = guid.ToString();
            UIFiles.Forget(guid);
            bool theme = UITheme.Reload(guid);
            foreach (UIView view in Views.ToArray())
            {
                if (view.Options.Find is not null)
                    continue;
                bool own = view.AssetGuid == text;
                if (!own && !theme && !view.AllElements.Any(e => e.Data.Document == text))
                    continue;
                UIDocumentData? data = own ? UIFiles.LoadDocument(guid) : view.Data;
                if (data is null)
                    continue;
                bool chosen = Documents.Any(d => ReferenceEquals(d.View, view) && !d.Theme.IsNone);
                view.Rebuild(data, chosen ? view.Theme : UIView.ThemeOf(data));
            }
            foreach (UIDocument document in Documents)
                if (document.Document.Guid.Equals(guid) && document.View is null)
                    document.Retry();
        }

        public static void ThemeChanged()
        {
            foreach (UIView view in Views.ToArray())
                if (view.Options.Find is null && view.Data.Theme.Length == 0 && !Documents.Any(d => ReferenceEquals(d.View, view) && !d.Theme.IsNone))
                    view.Rebuild(view.Data, UITheme.Default);
        }

        public static void Clear()
        {
            foreach (UIView view in Views.ToArray())
                view.Dispose();
            Documents.Clear();
            foreach (UIInteractionArea area in Areas)
                area.Drop();
            Areas.Clear();
            UI.ResetPointer();
            UITheme.ClearAll();
            UIFiles.Clear();
            UIFiles.Edited.Clear();
            UIMembers.Clear();
        }
    }
}
