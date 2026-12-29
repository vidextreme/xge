// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using xg.math;

namespace xg
{
    // Where a feature's passes go in the base pipeline (XG_RenderGap in xgRenderPass.h).
    public enum RenderGap : uint
    {
        AfterOpaque = 0,
        BeforePost = 1,
        AfterPost = 2,
        Overlay = 3,
        // Before the scene is lit; runs before all others (RenderGapOrder).
        BeforeLighting = 4,
    }

    // A set of gaps (a feature type's allowed gaps); None means All: the gaps where the view colour holds the lit scene.
    [Flags]
    public enum RenderGaps : uint
    {
        None = 0,
        AfterOpaque = 1u << 0,
        BeforePost = 1u << 1,
        AfterPost = 1u << 2,
        Overlay = 1u << 3,
        All = 0xFu,
        BeforeLighting = 1u << 4,
    }

    public static class RenderGapOrder
    {
        // Every gap in the order they run, which isn't the order of their values.
        public static IReadOnlyList<RenderGap> Gaps { get; } = Enum.GetValues<RenderGap>().OrderBy(gap => gap.RunOrder()).ToArray();

        // Lower runs first (XG_RenderGapRunOrder).
        public static int RunOrder(this RenderGap gap) => gap == RenderGap.BeforeLighting ? 0 : (int)gap + 1;

        // Whether a type with these allowed gaps may go in a gap.
        public static bool Allows(this RenderGaps allowed, RenderGap gap) =>
            ((allowed == RenderGaps.None ? RenderGaps.All : allowed) & (RenderGaps)(1u << (int)gap)) != 0;
    }

    [Flags]
    public enum RenderViewKinds : uint
    {
        Scene = 1u << 0,
        Game = 1u << 1,
        Preview = 1u << 2,
        Thumbnail = 1u << 3,
        All = 0xFu,
    }

    public enum RenderLoad : uint
    {
        Load = 0,
        Clear = 1,
        DontCare = 2,
    }

    // What a feature does with a slot's entry (XG_RenderSlotAccess).
    public enum RenderSlotAccess : uint
    {
        Read = 1,
        Write = 2,
        ReadWrite = 3,
    }

    // The kind of texture a slot takes (XG_RenderFormatClass). HDR is the float view colour before the output transform
    // (AfterOpaque, BeforePost), LDR the sRGB colour after it (AfterPost, Overlay).
    public enum RenderFormatClass : uint
    {
        Any = 0,
        Color = 1,
        Depth = 2,
        HDR = 3,
        LDR = 4,
    }

    // XG_RenderDrawObjectsFlags.
    [Flags]
    public enum RenderDrawObjectsFlags : uint
    {
        None = 0,
        // Only the draws selected in the editor (MeshRenderer.SetEditorSelected).
        Selected = 1u << 0,
        // Clears colour (transparent black) and depth instead of loading them; RenderTexture.None as depth makes one.
        Clear = 1u << 1,
    }

    public enum RenderFeatureState
    {
        Unknown = -1,
        Disabled = 0,
        Enabled = 1,
        // Disabled after a callback threw, returned an error or misused the API; Enabled = true retries it.
        Failed = 2,
    }

    // A version of a graph texture, valid only during the frame's setup and execute.
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct RenderTexture
    {
        public readonly uint Index;
        public readonly uint Version;

        public bool IsValid => Index != uint.MaxValue;
        public static RenderTexture None => new(uint.MaxValue, 0);

        public RenderTexture(uint index, uint version)
        {
            Index = index;
            Version = version;
        }

        public override string ToString() => IsValid ? $"#{Index} v{Version}" : "none";
    }

    // The view a feature is set up for (XG_RenderViewInfo).
    [StructLayout(LayoutKind.Sequential)]
    public struct RenderViewInfo
    {
        public uint Size;
        public RenderViewKinds Kind;
        public uint Width;
        public uint Height;
        public ulong ViewId;
        public ulong Frame;
        // Row-major for row vectors (v * M), left-handed, depth 0..1. With TAA shifted by a part of a pixel, as the depth is.
        public Matrix4x4 ViewProjection;
    }

    // A slot of a feature: a public RenderSlot field or property with [Slot]. The registry fills it in on every instance;
    // setup passes it to RenderFeatureBuilder.Get and Set.
    public readonly struct RenderSlot
    {
        private readonly uint _number;

        internal RenderSlot(uint index)
        {
            _number = index + 1;
        }

        public bool IsValid => _number != 0;
        public uint Index => _number - 1;

        public override string ToString() => IsValid ? $"slot {Index}" : "unassigned slot";
    }

    // Makes a RenderFeature class a feature type: Id is its stable id ("game.Bloom"), Default its gap, Allowed the gaps
    // instances may go in (None = any), Views the view kinds it runs for. Icon is the editor's icon for it: a built-in
    // icon name ("Effects") or a project image path, with an optional "#RRGGBB" IconColor.
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class RenderFeatureAttribute : Attribute
    {
        public RenderFeatureAttribute(string id)
        {
            Id = id;
        }

        public string Id { get; }
        public string? DisplayName { get; set; }
        public RenderGap Default { get; set; } = RenderGap.AfterOpaque;
        public RenderGaps Allowed { get; set; } = RenderGaps.None;
        public RenderViewKinds Views { get; set; } = RenderViewKinds.All;
        public string? Icon { get; set; }
        public string? IconColor { get; set; }
    }

    // A slot of a feature type, on a public RenderSlot field or a public RenderSlot property with any setter
    // ({ get; private set; } keeps the compiler from warning that nothing assigns it). Slot indices follow declaration
    // order, fields first, then properties. Default is the entry it binds to unless the instance binds it elsewhere:
    // "xg.View.Color", "xg.View.Depth", "xg.View.Velocity" (read slots), an entry another feature publishes, or "new:<name>" (write slots).
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class SlotAttribute : Attribute
    {
        public SlotAttribute(RenderSlotAccess access)
        {
            Access = access;
        }

        public RenderSlotAccess Access { get; }
        public RenderFormatClass Format { get; set; } = RenderFormatClass.Any;
        public string Default { get; set; } = "xg.View.Color";
        // A read slot whose entry isn't available gives RenderTexture.None instead of failing the feature.
        public bool Optional { get; set; }
        // The slot's name (default: the field's or property's name).
        public string? Name { get; set; }
    }

    // A render feature: a class with [RenderFeature] is a feature type, and each object of it is an instance. Setup runs
    // for every view the instance accepts, at its gap, and declares passes through the builder. Instances come from
    // code (RenderFeatures.Add) or, later, from pipeline assets (made with the parameterless constructor).
    public abstract class RenderFeature
    {
        // The renderer's handle (0 while not added, or for an instance the renderer made).
        public ulong Handle { get; internal set; }

        // The instance name given to RenderFeatures.Add (tells two instances of one type apart).
        public string? Name { get; internal set; }

        public bool Enabled
        {
            get => State == RenderFeatureState.Enabled;
            set => RenderFeatures.SetEnabled(Handle, value);
        }

        public RenderFeatureState State => RenderFeatures.GetState(Handle);

        // Declares this view's passes. Throwing (or misusing the builder) disables the instance and logs once.
        protected internal abstract void Setup(RenderFeatureBuilder builder);

        // True while Setup runs on the view's settings (the instance's values with the mood zones at the camera blended in).
        internal bool InSetup { get; set; }

        internal virtual RenderSettingsLayout? SettingsLayout => null;
        internal virtual void EncodeSettings(Span<byte> data) { }
        internal virtual void LoadSettings(ReadOnlySpan<byte> data) { }
    }

    // Where an instance goes and what its slots bind to; unset members take the type's.
    public sealed class RenderFeatureOptions
    {
        public string? Name { get; set; }
        public RenderGap? Gap { get; set; }
        public RenderViewKinds Views { get; set; }
        public int Order { get; set; }
        // Slot name -> entry ("Source" -> "game.WaterMask", "Destination" -> "new:game.WaterMaskSoft").
        public Dictionary<string, string>? Bindings { get; set; }
    }

    public sealed record RenderFeatureSlotInfo(string Name, RenderSlotAccess Access, RenderFormatClass Format, string Default, bool Optional);

    // A registered feature type of any module (RenderFeatures.GetTypes).
    public sealed record RenderFeatureTypeInfo(ulong Handle, string Id, string DisplayName, uint Owner, RenderGap DefaultGap, RenderGaps AllowedGaps,
        RenderViewKinds Views, bool Creatable, int InstanceCount, IReadOnlyList<RenderFeatureSlotInfo> Slots, bool Builtin,
        IReadOnlyList<RenderFeatureSettingInfo> Settings, uint SettingsSize, string Icon = "", string IconColor = "");

    // What a [RenderFeature] class declares (RenderFeatures.Describe).
    public sealed class RenderFeatureDescriptor
    {
        internal RenderFeatureDescriptor(Type type, RenderFeatureAttribute attribute, List<(RenderFeatureSlotInfo Slot, MemberInfo Member)> slots,
            RenderSettingsLayout? settings)
        {
            SettingsLayout = settings;
            Settings = settings?.Settings ?? Array.Empty<RenderFeatureSettingInfo>();
            Type = type;
            Id = attribute.Id;
            DisplayName = attribute.DisplayName ?? attribute.Id;
            Default = attribute.Default;
            Allowed = attribute.Allowed;
            Views = attribute.Views;
            Icon = attribute.Icon ?? string.Empty;
            IconColor = attribute.IconColor ?? string.Empty;
            Slots = slots.Select(s => s.Slot).ToArray();
            Members = slots.Select(s => s.Member).ToArray();
        }

        public Type Type { get; }
        public string Id { get; }
        public string DisplayName { get; }
        public RenderGap Default { get; }
        public RenderGaps Allowed { get; }
        public RenderViewKinds Views { get; }
        public string Icon { get; }
        public string IconColor { get; }
        public IReadOnlyList<RenderFeatureSlotInfo> Slots { get; }
        // The settings of a RenderFeature<TSettings> type (empty otherwise).
        public IReadOnlyList<RenderFeatureSettingInfo> Settings { get; }
        internal MemberInfo[] Members { get; }
        internal RenderSettingsLayout? SettingsLayout { get; }

        // Gives every [Slot] member of an instance its slot.
        internal void AssignSlots(RenderFeature feature)
        {
            for (int i = 0; i < Members.Length; i++)
            {
                if (Members[i] is FieldInfo field)
                    field.SetValue(feature, new RenderSlot((uint)i));
                else if (Members[i] is PropertyInfo property)
                    property.SetValue(feature, new RenderSlot((uint)i));
            }
        }
    }

    // Declares a feature's passes for one view; valid only during RenderFeature.Setup.
    public readonly unsafe struct RenderFeatureBuilder
    {
        private readonly RenderFeatures.SetupApi* _api;
        private readonly nint _context;

        internal RenderFeatureBuilder(RenderFeatures.SetupApi* api, nint context)
        {
            _api = api;
            _context = context;
        }

        public RenderViewInfo View
        {
            get
            {
                RenderViewInfo view = default;
                view.Size = (uint)sizeof(RenderViewInfo);
                _api->GetView(_context, &view);
                return view;
            }
        }

        // The latest version of the entry a slot is bound to (None for an optional slot whose entry isn't available, or
        // a write slot bound to a new entry).
        public RenderTexture Get(RenderSlot slot) => _api->Get(_context, slot.IsValid ? slot.Index : uint.MaxValue);

        // Publishes a newer version through a write slot, for the features after this one.
        public bool Set(RenderSlot slot, RenderTexture texture) => _api->Set(_context, slot.IsValid ? slot.Index : uint.MaxValue, texture) != 0;

        // A transient colour texture in the view colour format: scale times the view's size.
        public RenderTexture CreateTexture(string name, float scale = 1.0f) => CreateTexture(name, 0, 0, scale);

        // A float texture wherever the feature runs (a DrawObjects target after the output transform).
        public RenderTexture CreateFloatTexture(string name, float scale = 1.0f) => CreateTexture(name, 0, 0, scale, RenderFormatClass.HDR);

        public RenderTexture CreateTexture(string name, uint width, uint height, float scale = 1.0f) => CreateTexture(name, width, height, scale, RenderFormatClass.Any);

        private RenderTexture CreateTexture(string name, uint width, uint height, float scale, RenderFormatClass format)
        {
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
            {
                RenderFeatures.TextureDescAbi desc = new()
                {
                    Size = (uint)sizeof(RenderFeatures.TextureDescAbi),
                    Format = (uint)format,
                    Width = width,
                    Height = height,
                    Scale = scale,
                    Name = text,
                };
                return _api->CreateTexture(_context, &desc);
            }
        }

        // A raster pass (one colour write, an execute callback).
        public RenderPassBuilder AddPass(string name)
        {
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return new RenderPassBuilder(_api, _context, _api->AddPass(_context, text));
        }

        // A compute pass (storage writes of transient textures, Read for inputs, an execute that binds a //@pass compute
        // shader and dispatches). An invalid builder against an older renderer.
        public RenderPassBuilder AddComputePass(string name)
        {
            if (_api->Size < RenderFeatures.SetupApiComputeEnd || _api->AddComputePass == null)
                return new RenderPassBuilder(_api, _context, uint.MaxValue);
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return new RenderPassBuilder(_api, _context, _api->AddComputePass(_context, text));
        }

        // A built-in pass that copies source into destination (same size); returns the written version.
        public RenderTexture Copy(string name, RenderTexture source, RenderTexture destination)
        {
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return _api->Copy(_context, text, source, destination);
        }

        // Half of source's size (rounded up) through the engine's 13-tap downsample filter, in source's format (HDR or
        // sRGB colour). Chain it for a mip pyramid. RenderTexture.None when the renderer has no filters.
        public RenderTexture Downsample(string name, RenderTexture source)
        {
            if (!HasFilters)
                return RenderTexture.None;
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return _api->Downsample(_context, text, source);
        }

        // A separable Gaussian blur of source at its size (two passes); radius in source texels, 0..64.
        public RenderTexture Blur(string name, RenderTexture source, float radius)
        {
            if (!HasFilters)
                return RenderTexture.None;
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return _api->Blur(_context, text, source, radius);
        }

        // A new texture at base's size: base plus weight times source scaled up through a 3x3 tent filter. One step back
        // up a mip chain, or the composite of a glow onto the view colour.
        public RenderTexture Upsample(string name, RenderTexture source, RenderTexture baseTexture, float weight = 1.0f)
        {
            if (!HasFilters)
                return RenderTexture.None;
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                return _api->Upsample(_context, text, source, baseTexture, weight);
        }

        // A built-in pass that draws the view's scene draws again on top of color (the HDR view colour) and depth (the
        // view's depth): those whose shader has any of tags (ShaderPassTags bits, 0 = Forward), with material (a renderer
        // material, Resources.ResolveMaterial) in place of their own when it isn't 0. Returns the written colour and
        // sets depth to the written version (publish both with Set). RenderTexture.None against an older renderer.
        public RenderTexture DrawObjects(string name, RenderTexture color, ref RenderTexture depth, uint tags = 0, ulong material = 0,
            RenderDrawObjectsFlags flags = RenderDrawObjectsFlags.None)
        {
            if (_api->Size < RenderFeatures.SetupApiObjectsEnd || _api->DrawObjects == null)
                return RenderTexture.None;
            RenderFeatures.DrawObjectsDescAbi desc = new()
            {
                Size = (uint)sizeof(RenderFeatures.DrawObjectsDescAbi),
                Tags = tags,
                Material = material,
                Color = color,
                Depth = depth,
                Flags = (uint)flags,
            };
            RenderTexture written = depth;
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            RenderTexture result;
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
                result = _api->DrawObjects(_context, text, &desc, &written);
            depth = written;
            return result;
        }

        // This frame's history texture of name (write it) and last frame's (read it; RenderTexture.None on the first frame,
        // after a size change or a skipped frame). The renderer keeps the pair per instance and view. False against an
        // older renderer or on misuse.
        public bool History(string name, out RenderTexture current, out RenderTexture previous, float scale = 1.0f, bool hdr = false)
        {
            current = RenderTexture.None;
            previous = RenderTexture.None;
            if (_api->Size < RenderFeatures.SetupApiHistoryEnd || _api->GetHistory == null)
                return false;
            Span<byte> bytes = stackalloc byte[RenderFeatures.Utf8Capacity(name)];
            fixed (byte* text = RenderFeatures.Utf8(name, bytes))
            {
                RenderFeatures.TextureDescAbi desc = new()
                {
                    Size = (uint)sizeof(RenderFeatures.TextureDescAbi),
                    Format = (uint)(hdr ? RenderFormatClass.HDR : RenderFormatClass.Any),
                    Scale = scale,
                    Name = text,
                };
                RenderTexture now = RenderTexture.None;
                RenderTexture before = RenderTexture.None;
                int result = _api->GetHistory(_context, &desc, &now, &before);
                current = now;
                previous = before;
                return result != 0;
            }
        }

        private bool HasFilters => _api->Size >= RenderFeatures.SetupApiFiltersEnd && _api->Upsample != null;
    }

    public readonly unsafe struct RenderPassBuilder
    {
        private readonly RenderFeatures.SetupApi* _api;
        private readonly nint _context;
        private readonly uint _pass;

        internal RenderPassBuilder(RenderFeatures.SetupApi* api, nint context, uint pass)
        {
            _api = api;
            _context = context;
            _pass = pass;
        }

        public bool IsValid => _pass != uint.MaxValue;

        public bool Read(RenderTexture texture) => _api->Read(_context, _pass, texture) != 0;

        // Compute passes: a storage write of a transient texture; RenderLoad.Load keeps its contents for the shader to
        // read back. Returns the written version.
        public RenderTexture WriteStorage(RenderTexture texture, RenderLoad load)
        {
            if (_api->Size < RenderFeatures.SetupApiComputeEnd || _api->WriteStorage == null)
                return RenderTexture.None;
            return _api->WriteStorage(_context, _pass, texture, (uint)load);
        }

        // The colour attachment (one per pass); returns the written version. clear is linear colour for RenderLoad.Clear.
        public RenderTexture WriteColor(RenderTexture texture, RenderLoad load, Color clear = default)
        {
            float* values = stackalloc float[4] { clear.r, clear.g, clear.b, clear.a };
            return _api->WriteColor(_context, _pass, texture, (uint)load, values);
        }

        // Runs when the graph executes the pass (never for a culled pass), on the render thread of this frame.
        public bool SetExecute(Action<RenderPassCommands> execute)
        {
            ArgumentNullException.ThrowIfNull(execute);
            ulong index = RenderFeatures.StoreExecute(execute);
            return _api->SetExecute(_context, _pass, &RenderFeatures.ExecuteTrampoline, 0, index) != 0;
        }
    }

    // Records a pass's commands; valid only during its execute callback.
    public readonly unsafe struct RenderPassCommands
    {
        private readonly RenderFeatures.CommandApi* _api;
        private readonly nint _context;

        internal RenderPassCommands(RenderFeatures.CommandApi* api, nint context)
        {
            _api = api;
            _context = context;
        }

        // A shader built with //@pass fullscreen, or //@pass compute in a compute pass (Resources.GetShader).
        public bool BindShader(ulong shaderId) => _api->BindShader(_context, shaderId) != 0;

        // Up to 128 bytes (XGPassConstants in pass.common.hlsli).
        public bool PushConstants<T>(in T constants) where T : unmanaged
        {
            fixed (T* data = &constants)
                return _api->PushConstants(_context, data, (uint)sizeof(T)) != 0;
        }

        public bool Draw(uint vertexCount) => _api->Draw(_context, vertexCount) != 0;
        public bool DrawFullscreen() => Draw(3);

        // The bindless index of a texture the pass reads (uint.MaxValue for one it doesn't).
        public uint TextureIndex(RenderTexture texture) => _api->TextureIndex(_context, texture);

        public (uint Width, uint Height) TargetSize
        {
            get
            {
                uint width = 0, height = 0;
                _api->GetTargetSize(_context, &width, &height);
                return (width, height);
            }
        }

        // Compute passes: runs the bound compute shader over the thread groups (false against an older renderer).
        public bool Dispatch(uint groupsX, uint groupsY, uint groupsZ = 1) =>
            HasCompute && _api->Dispatch(_context, groupsX, groupsY, groupsZ) != 0;

        // Enough groups of groupSize x groupSize threads to cover the pass's target size.
        public bool DispatchOverTarget(uint groupSize = 8)
        {
            (uint width, uint height) = TargetSize;
            return Dispatch((width + groupSize - 1) / groupSize, (height + groupSize - 1) / groupSize);
        }

        // The storage index of a texture the pass writes (uint.MaxValue for one it doesn't), as compute.common.hlsli expects.
        public uint StorageIndex(RenderTexture texture) => HasCompute ? _api->StorageIndex(_context, texture) : uint.MaxValue;

        private bool HasCompute => _api->Size >= RenderFeatures.CommandApiComputeEnd && _api->StorageIndex != null;
    }

    // The render feature registry for this module: its [RenderFeature] types (registered when the module's scripts load,
    // or on first use) and the instances it adds. Everything of a module goes when it unloads (ScriptRuntime.Shutdown
    // calls UnregisterAll; the engine drops whatever is left).
    public static unsafe partial class RenderFeatures
    {
        private const string NativeLib = "xgScriptNative";
        private const DynamicallyAccessedMemberTypes FeatureMembers = DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties
            | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;

        private sealed class TypeEntry
        {
            public TypeEntry(RenderFeatureDescriptor descriptor, [DynamicallyAccessedMembers(FeatureMembers)] Type type)
            {
                Descriptor = descriptor;
                Type = type;
            }

            public RenderFeatureDescriptor Descriptor { get; }
            [DynamicallyAccessedMembers(FeatureMembers)]
            public Type Type { get; }
            public ulong Handle;
            public GCHandle Self;
        }

        private static readonly Dictionary<Type, TypeEntry> _types = new();
        private static readonly List<RenderFeature> _features = new();
        private static readonly Dictionary<RenderFeature, GCHandle> _handles = new();
        private static readonly List<Action<RenderPassCommands>> _executes = new();
        private static ulong _executeFrame = ulong.MaxValue;

        // Instances this module added from code.
        public static IReadOnlyList<RenderFeature> Added => _features;

        // XG_RenderFeatureTypeSection.
        private const uint SectionFlag = 1u << 2;

        // Reads a [RenderFeature] class: its attribute and [Slot] fields, in declaration order. Throws ArgumentException
        // for a class that isn't a valid feature type.
        public static RenderFeatureDescriptor Describe([DynamicallyAccessedMembers(FeatureMembers)] Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            if (!typeof(RenderFeature).IsAssignableFrom(type) || type.IsAbstract)
                throw new ArgumentException($"{type.FullName} isn't a concrete RenderFeature", nameof(type));
            RenderFeatureAttribute attribute = type.GetCustomAttribute<RenderFeatureAttribute>(false)
                ?? throw new ArgumentException($"{type.FullName} has no [RenderFeature]", nameof(type));
            if (string.IsNullOrWhiteSpace(attribute.Id))
                throw new ArgumentException($"{type.FullName}: [RenderFeature] needs an id", nameof(type));
            if (!attribute.Allowed.Allows(attribute.Default))
                throw new ArgumentException($"{type.FullName}: the allowed gaps don't include the default gap {attribute.Default}", nameof(type));

            List<(RenderFeatureSlotInfo, MemberInfo)> slots = new();
            IEnumerable<MemberInfo> members = type.GetFields(BindingFlags.Instance | BindingFlags.Public).InDeclarationOrder().Cast<MemberInfo>()
                .Concat(type.GetProperties(BindingFlags.Instance | BindingFlags.Public).InDeclarationOrder());
            foreach (MemberInfo member in members)
            {
                SlotAttribute? slot = member.GetCustomAttribute<SlotAttribute>();
                if (slot is null)
                    continue;
                bool writable = member switch
                {
                    FieldInfo field => field.FieldType == typeof(RenderSlot) && !field.IsInitOnly,
                    PropertyInfo property => property.PropertyType == typeof(RenderSlot) && property.SetMethod is not null && property.GetIndexParameters().Length == 0,
                    _ => false,
                };
                if (!writable)
                    throw new ArgumentException($"{type.FullName}.{member.Name}: [Slot] goes on a writable RenderSlot field or property", nameof(type));
                string name = string.IsNullOrWhiteSpace(slot.Name) ? member.Name : slot.Name;
                if (slots.Any(s => s.Item1.Name == name))
                    throw new ArgumentException($"{type.FullName}: two slots are named {name}", nameof(type));
                slots.Add((new RenderFeatureSlotInfo(name, slot.Access, slot.Format, slot.Default, slot.Optional), member));
            }
            if (slots.Count > 16)
                throw new ArgumentException($"{type.FullName} has {slots.Count} slots (at most 16)", nameof(type));
            if (attribute.Id.StartsWith("xg.", StringComparison.Ordinal))
                throw new ArgumentException($"{type.FullName}: ids starting with \"xg.\" belong to the engine", nameof(type));
            return new RenderFeatureDescriptor(type, attribute, slots, SettingsLayoutOf(type));
        }

        [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "RenderFeature<TSettings> annotates TSettings, which keeps its fields and constructor.")]
        private static RenderSettingsLayout? SettingsLayoutOf(Type type)
        {
            for (Type? t = type; t is not null; t = t.BaseType)
                if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(RenderFeature<>))
                    return RenderSettingsLayout.Of(t.GetGenericArguments()[0]);
            return null;
        }

        public static ulong RegisterType<[DynamicallyAccessedMembers(FeatureMembers)] T>() where T : RenderFeature => RegisterType(typeof(T));

        // Registers a [RenderFeature] class with the renderer; returns its handle (the existing one when it's already
        // registered), 0 on failure (logged).
        public static ulong RegisterType([DynamicallyAccessedMembers(FeatureMembers)] Type type)
        {
            if (_types.TryGetValue(type, out TypeEntry? existing))
                return existing.Handle;
            if (ScriptRuntime._enginePtr == 0)
                return 0;
            RenderFeatureDescriptor descriptor;
            try
            {
                descriptor = Describe(type);
            }
            catch (ArgumentException e)
            {
                Debug.LogError($"[Render] {e.Message}");
                return 0;
            }

            TypeEntry entry = new(descriptor, type);
            entry.Self = GCHandle.Alloc(entry);
            int slotCount = descriptor.Slots.Count;
            SlotDescAbi* slots = stackalloc SlotDescAbi[Math.Max(slotCount, 1)];
            RenderSettingsLayout? layout = descriptor.SettingsLayout;
            int settingCount = layout?.Settings.Count ?? 0;
            SettingDescAbi* settings = stackalloc SettingDescAbi[Math.Max(settingCount, 1)];
            byte* defaults = stackalloc byte[RenderSettingsLayout.MaxSize];
            List<nint> strings = new();
            try
            {
                for (int i = 0; i < slotCount; i++)
                {
                    RenderFeatureSlotInfo slot = descriptor.Slots[i];
                    slots[i] = new SlotDescAbi
                    {
                        Size = (uint)sizeof(SlotDescAbi),
                        Access = (uint)slot.Access,
                        Format = (uint)slot.Format,
                        Flags = slot.Optional ? 1u : 0u,
                        Name = Utf8Alloc(slot.Name, strings),
                        Default = Utf8Alloc(slot.Default, strings),
                    };
                }
                for (int i = 0; i < settingCount; i++)
                {
                    RenderFeatureSettingInfo setting = layout!.Settings[i];
                    settings[i] = new SettingDescAbi
                    {
                        Size = (uint)sizeof(SettingDescAbi),
                        Type = (uint)setting.Type,
                        Offset = setting.Offset,
                        Flags = setting.Flags,
                        Name = Utf8Alloc(setting.Name, strings),
                        DisplayName = Utf8Alloc(setting.DisplayName, strings),
                        Min = setting.Min,
                        Max = setting.Max,
                    };
                }
                if (layout is not null)
                    layout.Encode(layout.CreateDefaults(), new Span<byte>(defaults, (int)layout.Size));
                FeatureTypeDescAbi desc = new()
                {
                    Size = (uint)sizeof(FeatureTypeDescAbi),
                    DefaultGap = (uint)descriptor.Default,
                    AllowedGaps = (uint)descriptor.Allowed,
                    ViewKinds = (uint)descriptor.Views,
                    Id = Utf8Alloc(descriptor.Id, strings),
                    DisplayName = Utf8Alloc(descriptor.DisplayName, strings),
                    Slots = slots,
                    SlotCount = (uint)slotCount,
                    Setup = &SetupTrampoline,
                    Create = &CreateTrampoline,
                    Destroy = &DestroyTrampoline,
                    User = GCHandle.ToIntPtr(entry.Self),
                    Settings = layout is null ? null : settings,
                    SettingCount = (uint)settingCount,
                    SettingsSize = layout?.Size ?? 0,
                    SettingDefaults = layout is null ? null : defaults,
                    Icon = descriptor.Icon.Length > 0 ? Utf8Alloc(descriptor.Icon, strings) : null,
                    IconColor = descriptor.IconColor.Length > 0 ? Utf8Alloc(descriptor.IconColor, strings) : null,
                };
                entry.Handle = XG_RenderRegisterFeatureType(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &desc);
            }
            finally
            {
                foreach (nint text in strings)
                    Marshal.FreeHGlobal(text);
            }
            if (entry.Handle == 0)
            {
                entry.Self.Free();
                return 0;
            }
            _types[type] = entry;
            return entry.Handle;
        }

        // Registers every [RenderFeature] class among types (the game script host calls it with the project's types).
        public static void RegisterTypes(IEnumerable<Type> types)
        {
            foreach (Type type in types)
                if (!type.IsAbstract && typeof(RenderFeature).IsAssignableFrom(type) && type.IsDefined(typeof(RenderFeatureAttribute), false))
                    RegisterFound(type);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Feature types come from the module's own loaded assembly.")]
        private static void RegisterFound(Type type) => RegisterType(type);

        // Unregisters a type of this module; the renderer removes every instance of it.
        public static void UnregisterType(Type type)
        {
            if (!_types.Remove(type, out TypeEntry? entry))
                return;
            for (int i = _features.Count - 1; i >= 0; i--)
                if (_features[i].GetType() == type)
                    Forget(_features[i]);
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderUnregisterFeatureType(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, entry.Handle);
            entry.Self.Free();
        }

        // Adds an instance this module made (registering its type first when needed); returns false on failure (logged).
        [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "An instance's type keeps its constructor and fields while the instance exists.")]
        public static bool Add(RenderFeature feature, RenderFeatureOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(feature);
            if (feature.Handle != 0 || ScriptRuntime._enginePtr == 0)
                return false;
            ulong type = RegisterType(feature.GetType());
            if (type == 0)
                return false;
            _types[feature.GetType()].Descriptor.AssignSlots(feature);
            GCHandle handle = GCHandle.Alloc(feature);
            Span<byte> settings = stackalloc byte[(int)(feature.SettingsLayout?.Size ?? 0)];
            feature.EncodeSettings(settings);
            ulong result = AddInstance(type, options, GCHandle.ToIntPtr(handle), settings);
            if (result == 0)
            {
                handle.Free();
                return false;
            }
            feature.Handle = result;
            feature.Name = options?.Name;
            _features.Add(feature);
            _handles[feature] = handle;
            return true;
        }

        // Adds an instance of any module's registered type, made by that type; returns its handle, 0 on failure.
        public static ulong Add(string typeId, RenderFeatureOptions? options = null)
        {
            ulong type = FindType(typeId);
            if (type == 0)
            {
                Debug.LogError($"[Render] no render feature type \"{typeId}\" is registered");
                return 0;
            }
            return AddInstance(type, options, 0, default);
        }

        // The handle of a registered type of any module (0 when there is none).
        public static ulong FindType(string typeId)
        {
            if (ScriptRuntime._enginePtr == 0 || string.IsNullOrEmpty(typeId))
                return 0;
            Span<byte> bytes = stackalloc byte[Utf8Capacity(typeId)];
            fixed (byte* text = Utf8(typeId, bytes))
                return XG_RenderFindFeatureType(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, text);
        }

        public static void Remove(RenderFeature feature)
        {
            if (feature.Handle == 0)
                return;
            if (ScriptRuntime._enginePtr != 0)
                XG_RenderRemoveFeature(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature.Handle);
            Forget(feature);
        }

        public static void Remove(ulong feature)
        {
            RenderFeature? owned = _features.Find(f => f.Handle == feature);
            if (owned is not null)
                Remove(owned);
            else if (feature != 0 && ScriptRuntime._enginePtr != 0)
                XG_RenderRemoveFeature(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature);
        }

        public static void UnregisterAll()
        {
            for (int i = _features.Count - 1; i >= 0; i--)
                Remove(_features[i]);
            foreach (Type type in _types.Keys.ToArray())
                UnregisterType(type);
            _executes.Clear();
        }

        public static void SetEnabled(ulong feature, bool enabled)
        {
            if (feature != 0 && ScriptRuntime._enginePtr != 0)
                XG_RenderSetFeatureEnabled(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature, enabled ? 1u : 0u);
        }

        public static RenderFeatureState GetState(ulong feature)
        {
            if (feature == 0 || ScriptRuntime._enginePtr == 0)
                return RenderFeatureState.Unknown;
            return (RenderFeatureState)XG_RenderGetFeatureState(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature);
        }

        // Every registered type of every module, in registration order.
        public static List<RenderFeatureTypeInfo> GetTypes() => ReadTypes(sections: false);

        // The sections of a mood that belong to no feature: xg.Environment and xg.OutputTransform.
        public static List<RenderFeatureTypeInfo> GetSections() => ReadTypes(sections: true);

        private static List<RenderFeatureTypeInfo> ReadTypes(bool sections)
        {
            List<RenderFeatureTypeInfo> result = new();
            if (ScriptRuntime._enginePtr == 0)
                return result;
            uint count = XG_RenderGetFeatureTypes(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, null, 0);
            if (count == 0)
                return result;
            TypeInfoAbi[] infos = new TypeInfoAbi[count];
            for (int i = 0; i < infos.Length; i++)
                infos[i].Size = (uint)sizeof(TypeInfoAbi);
            fixed (TypeInfoAbi* data = infos)
                count = Math.Min(count, XG_RenderGetFeatureTypes(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, data, count));
            for (int i = 0; i < count; i++)
            {
                TypeInfoAbi info = infos[i];
                if (((info.Flags & SectionFlag) != 0) != sections)
                    continue;
                result.Add(new RenderFeatureTypeInfo(info.Type, Text(info.Id), Text(info.DisplayName), info.Owner, (RenderGap)info.DefaultGap,
                    (RenderGaps)info.AllowedGaps, (RenderViewKinds)info.ViewKinds, (info.Flags & 1u) != 0, (int)info.InstanceCount, SlotsOf(info.Type, info.SlotCount),
                    (info.Flags & 2u) != 0, SettingsOfType(info.Type, info.SettingCount), info.SettingsSize, Text(info.Icon), Text(info.IconColor)));
            }
            return result;
        }

        private static List<RenderFeatureSettingInfo> SettingsOfType(ulong type, uint count)
        {
            List<RenderFeatureSettingInfo> settings = new();
            for (uint i = 0; i < count; i++)
            {
                SettingDescAbi desc = new() { Size = (uint)sizeof(SettingDescAbi) };
                if (XG_RenderGetFeatureTypeSetting(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type, i, &desc) == 0)
                    break;
                settings.Add(new RenderFeatureSettingInfo(Text(desc.Name), Text(desc.DisplayName), (RenderSettingType)desc.Type, desc.Offset, desc.Min, desc.Max, desc.Flags));
            }
            return settings;
        }

        // The type of an added instance of any module (0 when there is none).
        public static ulong GetFeatureType(ulong feature) =>
            feature == 0 || ScriptRuntime._enginePtr == 0 ? 0 : XG_RenderGetFeatureType(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature);

        // The settings an instance's type declares (empty for none or an unknown instance).
        public static List<RenderFeatureSettingInfo> GetSettingsOf(ulong feature)
        {
            ulong type = GetFeatureType(feature);
            return type == 0 ? new() : SettingsOfType(type, RenderSettingsLayout.MaxSettings);
        }

        // A copy of an instance's settings block (empty for none).
        public static byte[] GetSettingsData(ulong feature)
        {
            if (feature == 0 || ScriptRuntime._enginePtr == 0)
                return Array.Empty<byte>();
            byte* buffer = stackalloc byte[RenderSettingsLayout.MaxSize];
            uint size = XG_RenderGetFeatureSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature, buffer, RenderSettingsLayout.MaxSize);
            return new ReadOnlySpan<byte>(buffer, (int)Math.Min(size, (uint)RenderSettingsLayout.MaxSize)).ToArray();
        }

        // Writes bytes at offset into an instance's settings block; the renderer clamps the settings they touch.
        public static bool SetSettingsData(ulong feature, uint offset, ReadOnlySpan<byte> data)
        {
            if (feature == 0 || ScriptRuntime._enginePtr == 0 || data.IsEmpty)
                return false;
            fixed (byte* bytes = data)
                return XG_RenderSetFeatureSettings(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature, offset, bytes, (uint)data.Length) != 0;
        }

        // Sets one setting of any instance by name from its components (one for Float, Int and Bool; missing components
        // keep their values). False when the instance has no such setting.
        public static bool SetSetting(ulong feature, string name, params ReadOnlySpan<float> values)
        {
            RenderFeatureSettingInfo? setting = GetSettingsOf(feature).Find(s => s.Name == name);
            if (setting is null || values.IsEmpty)
                return false;
            Span<byte> data = stackalloc byte[(int)setting.Size];
            if (setting.Type is RenderSettingType.Int or RenderSettingType.Bool)
            {
                int number = setting.Type == RenderSettingType.Bool ? (values[0] != 0.0f ? 1 : 0) : (int)values[0];
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data, number);
                return SetSettingsData(feature, setting.Offset, data);
            }
            byte[] current = GetSettingsData(feature);
            if (current.Length >= setting.Offset + setting.Size)
                current.AsSpan((int)setting.Offset, (int)setting.Size).CopyTo(data);
            for (int i = 0; i < values.Length && i * 4 < data.Length; i++)
                System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(data.Slice(i * 4), values[i]);
            return SetSettingsData(feature, setting.Offset, data);
        }

        public static bool SetSetting(ulong feature, string name, bool value) => SetSetting(feature, name, value ? 1.0f : 0.0f);
        public static bool SetSetting(ulong feature, string name, Color value) => SetSetting(feature, name, value.r, value.g, value.b, value.a);
        public static bool SetSetting(ulong feature, string name, Vector2 value) => SetSetting(feature, name, value.x, value.y);
        public static bool SetSetting(ulong feature, string name, Vector3 value) => SetSetting(feature, name, value.x, value.y, value.z);
        public static bool SetSetting(ulong feature, string name, Vector4 value) => SetSetting(feature, name, value.x, value.y, value.z, value.w);

        // A copy of an instance's settings block as a camera at position sees it through the mood zones (MoodZone).
        public static byte[] GetSettingsDataAt(ulong feature, Vector3 position)
        {
            if (feature == 0 || ScriptRuntime._enginePtr == 0)
                return Array.Empty<byte>();
            byte* buffer = stackalloc byte[RenderSettingsLayout.MaxSize];
            float* at = stackalloc float[3] { position.x, position.y, position.z };
            uint size = XG_RenderGetFeatureSettingsAt(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, feature, at, buffer, RenderSettingsLayout.MaxSize);
            return new ReadOnlySpan<byte>(buffer, (int)Math.Min(size, (uint)RenderSettingsLayout.MaxSize)).ToArray();
        }

        // One setting of any instance as floats (Int and Bool as one value), or null when there is no such setting.
        public static float[]? GetSetting(ulong feature, string name) => ReadSetting(feature, name, GetSettingsData(feature));

        // GetSetting as a camera at position sees it through the mood zones.
        public static float[]? GetSettingAt(ulong feature, string name, Vector3 position) => ReadSetting(feature, name, GetSettingsDataAt(feature, position));

        // The same for a section of GetSections (by id).
        internal static float[]? GetSectionSettingAt(string section, string name, Vector3 position)
        {
            ulong type = FindType(section);
            return type == 0 ? null : ReadSetting(SettingsOfType(type, RenderSettingsLayout.MaxSettings), name, GetSettingsDataAt(type, position));
        }

        private static float[]? ReadSetting(ulong feature, string name, byte[] data) => ReadSetting(GetSettingsOf(feature), name, data);

        private static float[]? ReadSetting(List<RenderFeatureSettingInfo> settings, string name, byte[] data)
        {
            RenderFeatureSettingInfo? setting = settings.Find(s => s.Name == name);
            if (setting is null || data.Length < setting.Offset + setting.Size)
                return null;
            ReadOnlySpan<byte> value = data.AsSpan((int)setting.Offset, (int)setting.Size);
            if (setting.Type is RenderSettingType.Int or RenderSettingType.Bool)
                return new[] { (float)System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(value) };
            float[] result = new float[setting.Size / 4];
            for (int i = 0; i < result.Length; i++)
                result[i] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(value.Slice(i * 4));
            return result;
        }

        private static List<RenderFeatureSlotInfo> SlotsOf(ulong type, uint count)
        {
            List<RenderFeatureSlotInfo> slots = new();
            for (uint i = 0; i < count; i++)
            {
                SlotDescAbi desc = new() { Size = (uint)sizeof(SlotDescAbi) };
                if (XG_RenderGetFeatureTypeSlot(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type, i, &desc) == 0)
                    break;
                slots.Add(new RenderFeatureSlotInfo(Text(desc.Name), (RenderSlotAccess)desc.Access, (RenderFormatClass)desc.Format, Text(desc.Default),
                    (desc.Flags & 1u) != 0));
            }
            return slots;
        }

        private static ulong AddInstance(ulong type, RenderFeatureOptions? options, nint user, ReadOnlySpan<byte> settings)
        {
            List<nint> strings = new();
            try
            {
                nint* bindings = null;
                uint bindingCount = 0;
                if (options?.Bindings is { Count: > 0 } map)
                {
                    List<RenderFeatureSlotInfo> slots = SlotsOfType(type);
                    bindingCount = (uint)slots.Count;
                    nint array = Marshal.AllocHGlobal(sizeof(nint) * Math.Max(slots.Count, 1));
                    strings.Add(array);
                    bindings = (nint*)array;
                    for (int i = 0; i < slots.Count; i++)
                        bindings[i] = map.TryGetValue(slots[i].Name, out string? entry) ? (nint)Utf8Alloc(entry, strings) : 0;
                    foreach (string name in map.Keys)
                        if (!slots.Any(s => s.Name == name))
                            Debug.LogWarning($"[Render] binding for an unknown slot \"{name}\" ignored");
                }
                fixed (byte* settingsData = settings)
                {
                    FeatureDescAbi desc = new()
                    {
                        Size = (uint)sizeof(FeatureDescAbi),
                        Gap = options?.Gap is RenderGap gap ? (uint)gap : uint.MaxValue,
                        ViewKinds = (uint)(options?.Views ?? 0),
                        Order = options?.Order ?? 0,
                        Name = string.IsNullOrEmpty(options?.Name) ? null : Utf8Alloc(options!.Name, strings),
                        Bindings = (byte**)bindings,
                        BindingCount = bindingCount,
                        User = user,
                        Settings = settings.IsEmpty ? null : settingsData,
                        SettingsSize = (uint)settings.Length,
                    };
                    return XG_RenderAddFeature(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, type, &desc);
                }
            }
            finally
            {
                foreach (nint text in strings)
                    Marshal.FreeHGlobal(text);
            }
        }

        private static List<RenderFeatureSlotInfo> SlotsOfType(ulong type)
        {
            foreach (RenderFeatureTypeInfo info in GetTypes())
                if (info.Handle == type)
                    return info.Slots.ToList();
            return new();
        }

        private static void Forget(RenderFeature feature)
        {
            feature.Handle = 0;
            _features.Remove(feature);
            if (_handles.Remove(feature, out GCHandle handle))
                handle.Free();
        }

        internal static int Utf8Capacity(string? text) => Encoding.UTF8.GetMaxByteCount(text?.Length ?? 0) + 1;

        internal static Span<byte> Utf8(string? text, Span<byte> buffer)
        {
            int length = Encoding.UTF8.GetBytes(text ?? string.Empty, buffer);
            buffer[length] = 0;
            return buffer;
        }

        private static byte* Utf8Alloc(string? text, List<nint> owned)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            nint memory = Marshal.AllocHGlobal(bytes.Length + 1);
            owned.Add(memory);
            Marshal.Copy(bytes, 0, memory, bytes.Length);
            ((byte*)memory)[bytes.Length] = 0;
            return (byte*)memory;
        }

        private static string Text(byte* text) => text is null ? string.Empty : Marshal.PtrToStringUTF8((nint)text) ?? string.Empty;

        internal static ulong StoreExecute(Action<RenderPassCommands> execute)
        {
            _executes.Add(execute);
            return (ulong)(_executes.Count - 1);
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int SetupTrampoline(nint user, SetupApi* api, nint context)
        {
            try
            {
                if (GCHandle.FromIntPtr(user).Target is not RenderFeature feature)
                    return 1;
                RenderFeatureBuilder builder = new(api, context);
                bool viewSettings = false;
                if (feature.SettingsLayout is not null && api->Size >= (uint)(8 + 10 * sizeof(nint)) && api->GetSettings is not null)
                {
                    uint size = 0;
                    void* data = api->GetSettings(context, &size);
                    if (data is not null)
                    {
                        feature.LoadSettings(new ReadOnlySpan<byte>(data, (int)size));
                        viewSettings = true;
                    }
                }
                ulong frame = builder.View.Frame;
                if (frame != _executeFrame)
                {
                    _executes.Clear();
                    _executeFrame = frame;
                }
                feature.InSetup = viewSettings;
                try
                {
                    feature.Setup(builder);
                }
                finally
                {
                    feature.InSetup = false;
                }
                return 0;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 1;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static nint CreateTrampoline(nint typeUser)
        {
            try
            {
                if (GCHandle.FromIntPtr(typeUser).Target is not TypeEntry entry)
                    return 0;
                if (Activator.CreateInstance(entry.Type) is not RenderFeature feature)
                    return 0;
                entry.Descriptor.AssignSlots(feature);
                return GCHandle.ToIntPtr(GCHandle.Alloc(feature));
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 0;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void DestroyTrampoline(nint typeUser, nint instance)
        {
            if (instance != 0)
                GCHandle.FromIntPtr(instance).Free();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        internal static int ExecuteTrampoline(nint user, ulong data, CommandApi* api, nint context)
        {
            try
            {
                if (data >= (ulong)_executes.Count)
                    return 1;
                _executes[(int)data](new RenderPassCommands(api, context));
                return 0;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 1;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SlotDescAbi
        {
            public uint Size;
            public uint Access;
            public uint Format;
            public uint Flags;
            public byte* Name;
            public byte* Default;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FeatureTypeDescAbi
        {
            public uint Size;
            public uint DefaultGap;
            public uint AllowedGaps;
            public uint ViewKinds;
            public byte* Id;
            public byte* DisplayName;
            public SlotDescAbi* Slots;
            public uint SlotCount;
            public uint Flags;
            public delegate* unmanaged[Cdecl]<nint, SetupApi*, nint, int> Setup;
            public delegate* unmanaged[Cdecl]<nint, nint> Create;
            public delegate* unmanaged[Cdecl]<nint, nint, void> Destroy;
            public nint User;
            public SettingDescAbi* Settings;
            public uint SettingCount;
            public uint SettingsSize;
            public void* SettingDefaults;
            public byte* Icon;
            public byte* IconColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SettingDescAbi
        {
            public uint Size;
            public uint Type;
            public uint Offset;
            public uint Flags;
            public byte* Name;
            public byte* DisplayName;
            public float Min;
            public float Max;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct FeatureDescAbi
        {
            public uint Size;
            public uint Gap;
            public uint ViewKinds;
            public int Order;
            public byte* Name;
            public byte** Bindings;
            public uint BindingCount;
            public uint Flags;
            public nint User;
            public void* Settings;
            public uint SettingsSize;
            public uint Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TypeInfoAbi
        {
            public uint Size;
            public uint Owner;
            public ulong Type;
            public uint DefaultGap;
            public uint AllowedGaps;
            public uint ViewKinds;
            public uint SlotCount;
            public uint InstanceCount;
            public uint Flags;
            public byte* Id;
            public byte* DisplayName;
            public uint SettingCount;
            public uint SettingsSize;
            public byte* Icon;
            public byte* IconColor;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct TextureDescAbi
        {
            public uint Size;
            public uint Format;
            public uint Width;
            public uint Height;
            public float Scale;
            public uint Reserved;
            public byte* Name;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct SetupApi
        {
            public uint Size;
            public uint Reserved;
            public delegate* unmanaged[Cdecl]<nint, RenderViewInfo*, int> GetView;
            public delegate* unmanaged[Cdecl]<nint, uint, RenderTexture> Get;
            public delegate* unmanaged[Cdecl]<nint, uint, RenderTexture, int> Set;
            public delegate* unmanaged[Cdecl]<nint, TextureDescAbi*, RenderTexture> CreateTexture;
            public delegate* unmanaged[Cdecl]<nint, byte*, uint> AddPass;
            public delegate* unmanaged[Cdecl]<nint, uint, RenderTexture, int> Read;
            public delegate* unmanaged[Cdecl]<nint, uint, RenderTexture, uint, float*, RenderTexture> WriteColor;
            public delegate* unmanaged[Cdecl]<nint, uint, delegate* unmanaged[Cdecl]<nint, ulong, CommandApi*, nint, int>, nint, ulong, int> SetExecute;
            public delegate* unmanaged[Cdecl]<nint, byte*, RenderTexture, RenderTexture, RenderTexture> Copy;
            public delegate* unmanaged[Cdecl]<nint, uint*, void*> GetSettings;
            public delegate* unmanaged[Cdecl]<nint, byte*, RenderTexture, RenderTexture> Downsample;
            public delegate* unmanaged[Cdecl]<nint, byte*, RenderTexture, float, RenderTexture> Blur;
            public delegate* unmanaged[Cdecl]<nint, byte*, RenderTexture, RenderTexture, float, RenderTexture> Upsample;
            public delegate* unmanaged[Cdecl]<nint, byte*, uint> AddComputePass;
            public delegate* unmanaged[Cdecl]<nint, uint, RenderTexture, uint, RenderTexture> WriteStorage;
            public delegate* unmanaged[Cdecl]<nint, byte*, DrawObjectsDescAbi*, RenderTexture*, RenderTexture> DrawObjects;
            public delegate* unmanaged[Cdecl]<nint, TextureDescAbi*, RenderTexture*, RenderTexture*, int> GetHistory;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct DrawObjectsDescAbi
        {
            public uint Size;
            public uint Tags;
            public ulong Material;
            public RenderTexture Color;
            public RenderTexture Depth;
            public uint Flags;
            public uint Reserved;
        }

        // The byte sizes of the setup and command tables up to each appended group of calls.
        internal static readonly uint SetupApiFiltersEnd = (uint)(8 + 13 * sizeof(nint));
        internal static readonly uint SetupApiComputeEnd = (uint)(8 + 15 * sizeof(nint));
        internal static readonly uint SetupApiObjectsEnd = (uint)(8 + 16 * sizeof(nint));
        internal static readonly uint SetupApiHistoryEnd = (uint)(8 + 17 * sizeof(nint));
        internal static readonly uint CommandApiComputeEnd = (uint)(8 + 7 * sizeof(nint));

        [StructLayout(LayoutKind.Sequential)]
        internal struct CommandApi
        {
            public uint Size;
            public uint Reserved;
            public delegate* unmanaged[Cdecl]<nint, ulong, int> BindShader;
            public delegate* unmanaged[Cdecl]<nint, void*, uint, int> PushConstants;
            public delegate* unmanaged[Cdecl]<nint, uint, int> Draw;
            public delegate* unmanaged[Cdecl]<nint, RenderTexture, uint> TextureIndex;
            public delegate* unmanaged[Cdecl]<nint, uint*, uint*, int> GetTargetSize;
            public delegate* unmanaged[Cdecl]<nint, uint, uint, uint, int> Dispatch;
            public delegate* unmanaged[Cdecl]<nint, RenderTexture, uint> StorageIndex;
        }

        // Managed sizes of the render feature ABI structs, for RenderLayout.Validate.
        internal static (RenderTypeId Id, string Name, int ManagedSize)[] ManagedSizes() =>
        [
            (RenderTypeId.RenderFeatureTypeDesc, "XG_RenderFeatureTypeDesc", sizeof(FeatureTypeDescAbi)),
            (RenderTypeId.RenderViewInfo, "XG_RenderViewInfo", sizeof(RenderViewInfo)),
            (RenderTypeId.RenderTextureDesc, "XG_RenderTextureDesc", sizeof(TextureDescAbi)),
            (RenderTypeId.RenderSetupApi, "XG_RenderSetupApi", sizeof(SetupApi)),
            (RenderTypeId.RenderCommandApi, "XG_RenderCommandApi", sizeof(CommandApi)),
            (RenderTypeId.RenderSlotDesc, "XG_RenderSlotDesc", sizeof(SlotDescAbi)),
            (RenderTypeId.RenderFeatureDesc, "XG_RenderFeatureDesc", sizeof(FeatureDescAbi)),
            (RenderTypeId.RenderFeatureTypeInfo, "XG_RenderFeatureTypeInfo", sizeof(TypeInfoAbi)),
            (RenderTypeId.RenderSettingDesc, "XG_RenderSettingDesc", sizeof(SettingDescAbi)),
            (RenderTypeId.RenderPipelineEntry, "XG_RenderPipelineEntry", sizeof(PipelineEntryAbi)),
            (RenderTypeId.RenderFeatureInfo, "XG_RenderFeatureInfo", sizeof(FeatureInfoAbi)),
            (RenderTypeId.RenderDrawObjectsDesc, "XG_RenderDrawObjectsDesc", sizeof(DrawObjectsDescAbi)),
            (RenderTypeId.RenderTexture, "XG_RenderTexture", sizeof(RenderTexture)),
            (RenderTypeId.SceneRenderSettings, "SceneRenderSettings", sizeof(SceneRenderSettings)),
        ];

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderRegisterFeatureType")]
        private static partial ulong XG_RenderRegisterFeatureType(nint engine, uint moduleId, FeatureTypeDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderUnregisterFeatureType")]
        private static partial void XG_RenderUnregisterFeatureType(nint engine, uint moduleId, ulong type);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderFindFeatureType")]
        private static partial ulong XG_RenderFindFeatureType(nint engine, uint moduleId, byte* id);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureTypes")]
        private static partial uint XG_RenderGetFeatureTypes(nint engine, uint moduleId, TypeInfoAbi* infos, uint capacity);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureTypeSlot")]
        private static partial uint XG_RenderGetFeatureTypeSlot(nint engine, uint moduleId, ulong type, uint slot, SlotDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderAddFeature")]
        private static partial ulong XG_RenderAddFeature(nint engine, uint moduleId, ulong type, FeatureDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderRemoveFeature")]
        private static partial void XG_RenderRemoveFeature(nint engine, uint moduleId, ulong feature);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetFeatureEnabled")]
        private static partial void XG_RenderSetFeatureEnabled(nint engine, uint moduleId, ulong feature, uint enabled);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureState")]
        private static partial int XG_RenderGetFeatureState(nint engine, uint moduleId, ulong feature);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureTypeSetting")]
        private static partial uint XG_RenderGetFeatureTypeSetting(nint engine, uint moduleId, ulong type, uint setting, SettingDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureType")]
        private static partial ulong XG_RenderGetFeatureType(nint engine, uint moduleId, ulong feature);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureSettings")]
        private static partial uint XG_RenderGetFeatureSettings(nint engine, uint moduleId, ulong feature, void* data, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderGetFeatureSettingsAt")]
        private static partial uint XG_RenderGetFeatureSettingsAt(nint engine, uint moduleId, ulong feature, float* position, void* data, uint size);

        [LibraryImport(NativeLib, EntryPoint = "XG_RenderSetFeatureSettings")]
        private static partial uint XG_RenderSetFeatureSettings(nint engine, uint moduleId, ulong feature, uint offset, void* data, uint size);
    }
}
