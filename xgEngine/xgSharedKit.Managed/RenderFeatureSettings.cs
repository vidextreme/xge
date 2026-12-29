// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using xg.math;

namespace xg
{
    // The value kind of a render feature setting (XG_RenderSettingType in xgRenderPass.h).
    public enum RenderSettingType : uint
    {
        Float = 1,
        Int = 2,
        Bool = 3,
        Float2 = 4,
        Float3 = 5,
        Float4 = 6,
        // Linear RGBA.
        Color = 7,
        // An asset GUID (ResourceGUID, 16 bytes); never clamped or blended by volumes. Its RenderAssetKind says what
        // editors offer for it.
        Asset = 8,
    }

    // What an Asset setting refers to (XG_RenderAssetKind).
    public enum RenderAssetKind : uint
    {
        Any = 0,
        // A //@pass fullscreen shader.
        PassShader = 1,
        Material = 2,
        // A //@pass compute shader.
        ComputeShader = 3,
    }

    // Optional details of a setting: a public field of a feature's settings struct. Min < Max clamps the value (every
    // component of a vector); Name renames it (default: the field's name).
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SettingAttribute : Attribute
    {
        public float Min { get; set; }
        public float Max { get; set; }
        public string? DisplayName { get; set; }
        public string? Name { get; set; }
        // Moods may override it. Settings without it belong to the pipeline only.
        public bool InMood { get; set; }
    }

    // A setting of a registered feature type (RenderFeatures.GetTypes, GetSettingsOf).
    public sealed record RenderFeatureSettingInfo(string Name, string DisplayName, RenderSettingType Type, uint Offset, float Min, float Max, uint Flags = 0)
    {
        // XG_RenderSettingFlags.
        internal const uint InMoodFlag = 1u << 8;

        public uint Size => RenderSettingsLayout.SizeOf(Type);
        // Whether moods may override it.
        public bool InMood => (Flags & InMoodFlag) != 0;
        public RenderAssetKind AssetKind => Type == RenderSettingType.Asset ? (RenderAssetKind)(Flags & 0xFFu) : RenderAssetKind.Any;
    }

    // A render feature with settings: TSettings is a struct whose public fields (float, int, bool, Vector2, Vector3,
    // Vector4, Color; in declaration order) are the settings, and whose parameterless constructor or field initializers
    // give the defaults. The renderer owns each added instance's values, so pipeline assets and other code can change
    // them; Settings reads and writes them (setup reads the current values the same way).
    public abstract class RenderFeature<[DynamicallyAccessedMembers(RenderSettingsLayout.Members)] TSettings> : RenderFeature where TSettings : struct
    {
        private TSettings _settings = Activator.CreateInstance<TSettings>();

        // The instance's values: the renderer's copy once added, else the local one (passed to RenderFeatures.Add).
        // Out-of-range values are clamped by the renderer when set. Inside Setup it reads this view's values, with the
        // mood zones at the view's camera blended in.
        public TSettings Settings
        {
            get
            {
                if (Handle != 0 && !InSetup)
                {
                    byte[] data = RenderFeatures.GetSettingsData(Handle);
                    if (data.Length == Layout.Size)
                        _settings = (TSettings)Layout.Decode(data);
                }
                return _settings;
            }
            set
            {
                _settings = value;
                if (Handle == 0)
                    return;
                Span<byte> data = stackalloc byte[(int)Layout.Size];
                Layout.Encode(_settings, data);
                RenderFeatures.SetSettingsData(Handle, 0, data);
            }
        }

        private static RenderSettingsLayout Layout => RenderSettingsLayout.Of(typeof(TSettings));

        internal override RenderSettingsLayout? SettingsLayout => Layout;

        internal override void EncodeSettings(Span<byte> data) => Layout.Encode(_settings, data);

        internal override void LoadSettings(ReadOnlySpan<byte> data)
        {
            if (data.Length == Layout.Size)
                _settings = (TSettings)Layout.Decode(data);
        }
    }

    // How a settings struct maps onto a settings block: fields in declaration order, each 4-byte aligned and packed.
    internal sealed class RenderSettingsLayout
    {
        internal const DynamicallyAccessedMemberTypes Members = DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicParameterlessConstructor;
        internal const int MaxSettings = 32;
        internal const int MaxSize = 256;

        private static readonly Dictionary<Type, RenderSettingsLayout> _layouts = new();

        private readonly FieldInfo[] _fields;
        [DynamicallyAccessedMembers(Members)]
        private readonly Type _type;

        private RenderSettingsLayout([DynamicallyAccessedMembers(Members)] Type type, FieldInfo[] fields, RenderFeatureSettingInfo[] settings, uint size)
        {
            _type = type;
            _fields = fields;
            Settings = settings;
            Size = size;
        }

        public IReadOnlyList<RenderFeatureSettingInfo> Settings { get; }
        public uint Size { get; }

        public static uint SizeOf(RenderSettingType type) => type switch
        {
            RenderSettingType.Float or RenderSettingType.Int or RenderSettingType.Bool => 4,
            RenderSettingType.Float2 => 8,
            RenderSettingType.Float3 => 12,
            RenderSettingType.Float4 or RenderSettingType.Color or RenderSettingType.Asset => 16,
            _ => 0,
        };

        public static RenderSettingType? TypeOf(Type field)
        {
            if (field == typeof(float)) return RenderSettingType.Float;
            if (field == typeof(int)) return RenderSettingType.Int;
            if (field == typeof(bool)) return RenderSettingType.Bool;
            if (field == typeof(Vector2)) return RenderSettingType.Float2;
            if (field == typeof(Vector3)) return RenderSettingType.Float3;
            if (field == typeof(Vector4)) return RenderSettingType.Float4;
            if (field == typeof(Color)) return RenderSettingType.Color;
            return null;
        }

        // The layout of a settings struct; throws ArgumentException for one that can't be a settings block.
        public static RenderSettingsLayout Of([DynamicallyAccessedMembers(Members)] Type type)
        {
            lock (_layouts)
            {
                if (_layouts.TryGetValue(type, out RenderSettingsLayout? cached))
                    return cached;
            }
            if (!type.IsValueType)
                throw new ArgumentException($"{type.FullName}: render feature settings are a struct", nameof(type));
            List<FieldInfo> fields = new();
            List<RenderFeatureSettingInfo> settings = new();
            uint offset = 0;
            foreach (FieldInfo field in type.GetFields(BindingFlags.Instance | BindingFlags.Public).InDeclarationOrder())
            {
                RenderSettingType kind = TypeOf(field.FieldType)
                    ?? throw new ArgumentException($"{type.FullName}.{field.Name}: {field.FieldType.Name} isn't a setting type (float, int, bool, Vector2, Vector3, Vector4, Color)", nameof(type));
                SettingAttribute? attribute = field.GetCustomAttribute<SettingAttribute>();
                string name = string.IsNullOrWhiteSpace(attribute?.Name) ? field.Name : attribute!.Name!;
                if (settings.Any(s => s.Name == name))
                    throw new ArgumentException($"{type.FullName}: two settings are named {name}", nameof(type));
                settings.Add(new RenderFeatureSettingInfo(name, attribute?.DisplayName ?? name, kind, offset, attribute?.Min ?? 0.0f, attribute?.Max ?? 0.0f,
                    attribute?.InMood == true ? RenderFeatureSettingInfo.InMoodFlag : 0u));
                fields.Add(field);
                offset += SizeOf(kind);
            }
            if (settings.Count == 0)
                throw new ArgumentException($"{type.FullName} has no public fields to use as settings", nameof(type));
            if (settings.Count > MaxSettings || offset > MaxSize)
                throw new ArgumentException($"{type.FullName}: {settings.Count} settings in {offset} bytes (at most {MaxSettings} in {MaxSize})", nameof(type));
            RenderSettingsLayout layout = new(type, fields.ToArray(), settings.ToArray(), offset);
            lock (_layouts)
                _layouts[type] = layout;
            return layout;
        }

        public object CreateDefaults() => Activator.CreateInstance(_type)!;

        public void Encode(object settings, Span<byte> data)
        {
            data.Slice(0, (int)Size).Clear();
            for (int i = 0; i < _fields.Length; i++)
            {
                Span<byte> target = data.Slice((int)Settings[i].Offset);
                switch (_fields[i].GetValue(settings))
                {
                    case float value: WriteFloats(target, value); break;
                    case int value: BinaryPrimitives.WriteInt32LittleEndian(target, value); break;
                    case bool value: BinaryPrimitives.WriteInt32LittleEndian(target, value ? 1 : 0); break;
                    case Vector2 value: WriteFloats(target, value.x, value.y); break;
                    case Vector3 value: WriteFloats(target, value.x, value.y, value.z); break;
                    case Vector4 value: WriteFloats(target, value.x, value.y, value.z, value.w); break;
                    case Color value: WriteFloats(target, value.r, value.g, value.b, value.a); break;
                }
            }
        }

        public object Decode(ReadOnlySpan<byte> data)
        {
            object settings = CreateDefaults();
            for (int i = 0; i < _fields.Length; i++)
            {
                ReadOnlySpan<byte> source = data.Slice((int)Settings[i].Offset);
                object value = Settings[i].Type switch
                {
                    RenderSettingType.Float => ReadFloat(source, 0),
                    RenderSettingType.Int => BinaryPrimitives.ReadInt32LittleEndian(source),
                    RenderSettingType.Bool => BinaryPrimitives.ReadInt32LittleEndian(source) != 0,
                    RenderSettingType.Float2 => new Vector2(ReadFloat(source, 0), ReadFloat(source, 1)),
                    RenderSettingType.Float3 => new Vector3(ReadFloat(source, 0), ReadFloat(source, 1), ReadFloat(source, 2)),
                    RenderSettingType.Float4 => new Vector4(ReadFloat(source, 0), ReadFloat(source, 1), ReadFloat(source, 2), ReadFloat(source, 3)),
                    _ => new Color(ReadFloat(source, 0), ReadFloat(source, 1), ReadFloat(source, 2), ReadFloat(source, 3)),
                };
                _fields[i].SetValue(settings, value);
            }
            return settings;
        }

        private static void WriteFloats(Span<byte> target, params ReadOnlySpan<float> values)
        {
            for (int i = 0; i < values.Length; i++)
                BinaryPrimitives.WriteSingleLittleEndian(target.Slice(i * 4), values[i]);
        }

        private static float ReadFloat(ReadOnlySpan<byte> source, int index) => BinaryPrimitives.ReadSingleLittleEndian(source.Slice(index * 4));
    }
}
