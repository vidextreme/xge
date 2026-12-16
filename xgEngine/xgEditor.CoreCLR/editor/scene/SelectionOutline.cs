// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    public struct SelectionOutlineSettings
    {
        public Color Color;

        [Setting(Min = 1.0f, Max = 4.0f, DisplayName = "Width")]
        public float Width;

        [Setting(Min = 0.0f, Max = 1.0f, DisplayName = "Fill")]
        public float Fill;

        public SelectionOutlineSettings()
        {
            Color = new Color(1.0f, 0.55f, 0.1f, 1.0f);
            Width = 2.0f;
            Fill = 0.0f;
        }
    }

    // The editor's selection outline, a render feature of the editor module (not of the renderer): the selected actors'
    // draws go into a float mask with an unlit white runtime material (DrawObjects with Selected | Clear, so occluded
    // parts outline too), then engine/shaders/pass.outline.hlsl outlines the mask over the view colour. Scene views only,
    // after the output transform.
    [RenderFeature("editor.SelectionOutline", DisplayName = "Selection Outline", Default = RenderGap.AfterPost,
        Allowed = RenderGaps.AfterPost | RenderGaps.Overlay, Views = RenderViewKinds.Scene, Icon = "Cursor", IconColor = "#FF8C1A")]
    internal sealed class SelectionOutline : RenderFeature<SelectionOutlineSettings>
    {
        private const uint AllTags = 0x3F;

        private readonly struct Constants(uint color, uint mask, Vector4 tint, float width, float fill)
        {
            public readonly uint Color = color, Mask = mask, Input2 = uint.MaxValue, Input3 = uint.MaxValue;
            public readonly Vector4 Tint = tint;
            public readonly float Width = width, Fill = fill, Param2 = 0.0f, Param3 = 0.0f;
        }

        [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
        public RenderSlot Target { get; private set; }

        protected override void Setup(RenderFeatureBuilder builder)
        {
            ulong shader = SelectionOutlines.Shader;
            ulong material = SelectionOutlines.MaskMaterial;
            if (!SelectionOutlines.HasSelection || shader == 0 || material == 0)
                return;
            SelectionOutlineSettings settings = Settings;
            RenderTexture color = builder.Get(Target);
            RenderTexture depth = RenderTexture.None;
            RenderTexture mask = builder.DrawObjects("Mask", builder.CreateFloatTexture("Selection Mask"), ref depth, AllTags, material,
                RenderDrawObjectsFlags.Selected | RenderDrawObjectsFlags.Clear);
            if (!mask.IsValid)
                return;
            RenderTexture outlined = builder.CreateTexture("Selection Outline");
            RenderPassBuilder pass = builder.AddPass("Outline");
            pass.Read(color);
            pass.Read(mask);
            outlined = pass.WriteColor(outlined, RenderLoad.DontCare);
            Vector4 tint = new(settings.Color.r, settings.Color.g, settings.Color.b, settings.Color.a);
            float width = settings.Width;
            float fill = settings.Fill;
            pass.SetExecute(commands =>
            {
                commands.BindShader(shader);
                commands.PushConstants(new Constants(commands.TextureIndex(color), commands.TextureIndex(mask), tint, width, fill));
                commands.DrawFullscreen();
            });
            builder.Set(Target, builder.Copy("Copy Back", outlined, color));
        }
    }

    // Keeps the outline running: registers editor.SelectionOutline and adds its instance once the renderer and the
    // engine shaders are there, and hands the selection (selected actors and their descendants) to the scene draws
    // whenever it changes. Called from ScriptEntry.Update.
    internal static class SelectionOutlines
    {
        private const string OutlineShaderGuid = "30c154607e424e78b1e551d8f4fdc026";
        private const string UnlitShaderGuid = "389b08c5dee04ca29a50b11832169547";

        private static ResourceHandle _outlineShader;
        private static ResourceHandle _unlitShader;
        private static RuntimeMaterial? _maskMaterial;
        private static SelectionOutline? _feature;
        private static readonly List<ulong> _selected = new();
        private static readonly List<ulong> _sent = new();
        private static readonly List<ActorID> _children = new();

        public static ulong Shader { get; private set; }
        public static ulong MaskMaterial => _maskMaterial?.Id ?? 0;
        public static bool HasSelection => _sent.Count > 0;

        public static void Update()
        {
            if (!Load())
                return;
            if (_feature is null)
            {
                _feature = new SelectionOutline();
                if (!RenderFeatures.Add(_feature, new RenderFeatureOptions { Name = "Editor", Views = RenderViewKinds.Scene }))
                {
                    Debug.LogWarning("[Render] the editor's selection outline couldn't be added");
                    return;
                }
            }
            SyncSelection();
        }

        private static bool Load()
        {
            if (Shader != 0 && _maskMaterial is { IsValid: true })
            {
                if (!Resources.IsStale(_outlineShader))
                    return true;
                Resources.Release(_outlineShader);
                _outlineShader = default;
                Shader = 0;
            }
            uint type = Resources.FindType(Resources.ShaderType);
            if (type == 0)
                return false;
            if (!_outlineShader.IsValid)
                _outlineShader = Resources.Acquire(type, ResourceID.Parse(OutlineShaderGuid));
            if (!_unlitShader.IsValid)
                _unlitShader = Resources.Acquire(type, ResourceID.Parse(UnlitShaderGuid));
            if (Shader == 0 && _outlineShader.State == ResourceState.Ready)
                Shader = Resources.GetShader(_outlineShader);
            if (_maskMaterial is null && _unlitShader.State == ResourceState.Ready)
            {
                _maskMaterial = RuntimeMaterial.Create(Resources.GetShader(_unlitShader));
                _maskMaterial?.SetParam(0, new Vector4(1.0f, 1.0f, 1.0f, 1.0f));
            }
            return Shader != 0 && _maskMaterial is { IsValid: true };
        }

        private static void SyncSelection()
        {
            _selected.Clear();
            foreach (ActorID actor in SceneManager.SelectedActorsAndGroupMembers())
                AddWithChildren(actor);
            if (_selected.Count == _sent.Count && _selected.SequenceEqual(_sent))
                return;
            _sent.Clear();
            _sent.AddRange(_selected);
            MeshRenderer.SetEditorSelected(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_sent));
        }

        private static void AddWithChildren(ActorID actor)
        {
            if (_selected.Contains(actor))
                return;
            _selected.Add(actor);
            ActorTree.GetChildren(actor, _children);
            if (_children.Count == 0)
                return;
            ActorID[] children = _children.ToArray();
            foreach (ActorID child in children)
                AddWithChildren(child);
        }
    }
}
