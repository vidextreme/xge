// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    // Base for field attributes that an editor PropertyDrawer can target with [CustomPropertyDrawer(typeof(...))].
    // Attributes are runtime metadata only; drawers live in editor assemblies (Assets/**/Editor/).
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter, Inherited = true, AllowMultiple = false)]
    public abstract class PropertyAttribute : Attribute
    {
        public int Order { get; set; }
    }

    // Shows a float or int field as a slider between Min and Max.
    public sealed class RangeAttribute : PropertyAttribute
    {
        public RangeAttribute(float min, float max)
        {
            Min = min;
            Max = max;
        }

        public float Min { get; }
        public float Max { get; }
    }

    // Notch tags of a number field: one tag per element, comma separated, drawn in a shaded notch at the left of each
    // element ("x,y,z", "deg", "min,max"). An entry may carry its colour: "near=#c8a040, far=#a060c8". Tags without one
    // use the axis colours for x/y/z/w and r/g/b/a (also with a unit after the letter, "x°"), and otherwise a stable
    // colour derived from the text. Labels only: the value is never converted. Without this attribute, no tags are drawn.
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
    public sealed class NotchTagsAttribute : Attribute
    {
        public NotchTagsAttribute(string tags) => Tags = tags;
        public string Tags { get; }
    }

    // Draws a Vector4 (or Vector3) field as a colour: a swatch with a picker, then its r/g/b(/a) elements.
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = false)]
    public sealed class ColorFieldAttribute : Attribute
    {
    }

    // A uint collision layer (0..31) drawn as a list of the project's layer names.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class PhysicsLayerAttribute : PropertyAttribute
    {
    }

    // A uint of collision layers, one bit each, drawn as a list of the project's layer names to tick.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class PhysicsLayersAttribute : PropertyAttribute
    {
    }

    // A model AssetReference of a collider: the picker lists only models with the collision the struct's ModeField
    // (a ColliderMeshMode) needs.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class CollisionMeshAttribute : PropertyAttribute
    {
        public string ModeField { get; set; } = "Mode";
        // The ResourceGUID field that holds the picked mesh or submesh (zero = the whole model); empty picks models only.
        public string ItemField { get; set; } = "MeshItem";
    }

    // Shows a whole number as a row of buttons, one per value:
    //     [Segments(1024, 2048, 4096)] public uint Resolution;
    public sealed class SegmentsAttribute : PropertyAttribute
    {
        public SegmentsAttribute(params int[] values) => Values = values;
        public int[] Values { get; }
    }

    // The number of sun cascades and their splits (EnvironmentData): the Inspector draws them as buttons and as a bar with
    // dividers. Changing the number goes back to the balanced splits.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class ShadowCascadesAttribute : PropertyAttribute
    {
    }

    [AttributeUsage(AttributeTargets.Field)]
    public sealed class ShadowCascadeSplitsAttribute : PropertyAttribute
    {
    }

    // Marks the ResourceGUID field that holds a Collider Mesh's collision item. The [CollisionMesh] picker sets it (the
    // drill-down from the model to a mesh or submesh), so it draws no row of its own.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class CollisionItemAttribute : PropertyAttribute
    {
        public string MeshField { get; set; } = "Mesh";
        public string ModeField { get; set; } = "Mode";
    }

    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter, AllowMultiple = false)]
    public sealed class TooltipAttribute : Attribute
    {
        public TooltipAttribute(string tooltip) => Tooltip = tooltip;
        public string Tooltip { get; }
    }

    // Draws a bold header label above the field.
    [AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
    public sealed class HeaderAttribute : Attribute
    {
        public HeaderAttribute(string header) => Header = header;
        public string Header { get; }
    }

    // Hides a public field from the Inspector.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class HideInInspectorAttribute : Attribute
    {
    }

    // Shows the field in the Inspector only while another field of the same object or struct has one of these values:
    //     [ShowIf(nameof(Type), LightType.Point)] public float Radius;
    // With several objects selected, all of them must have it. The field keeps its value while it is hidden.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class ShowIfAttribute : Attribute
    {
        public ShowIfAttribute(string field, params object[] values)
        {
            Field = field;
            Values = values;
        }

        public string Field { get; }
        public object[] Values { get; }
    }

    // Shows a non-public field in the Inspector.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeFieldAttribute : Attribute
    {
    }

    // The kind of asset an AssetReference field accepts in the Inspector's picker: "mesh", "material", "image",
    // "shader" (the Navigator's asset kinds, lower case).
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class AssetTypeAttribute : Attribute
    {
        public AssetTypeAttribute(string kind) => Kind = kind;
        public string Kind { get; }
    }

    // Draws a button under the component's card in the Inspector that calls this method on the live component, in edit
    // and play mode. Put it on a parameterless instance method (any access) of a component class:
    //     [InspectorButton("Reset Phase", Tooltip = "Start the orbit over")] void ResetPhase() { Phase = 0; }
    // Label defaults to the method name ("ResetPhase" -> "Reset Phase"). Metadata only: the editor draws it, and the
    // compiler drops it from player builds (XGE_EDITOR undefined). Wrap a method that only the editor needs in
    // #if XGE_EDITOR.
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
    [System.Diagnostics.Conditional("XGE_EDITOR")]
    public sealed class InspectorButtonAttribute : Attribute
    {
        public InspectorButtonAttribute(string? label = null) => Label = label;
        public string? Label { get; }
        public string? Tooltip { get; set; }
    }

    // What a component class is for, in a sentence or two: what it does, what it needs and what its fields mean together.
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class ComponentDescriptionAttribute : Attribute
    {
        public ComponentDescriptionAttribute(string description) => Description = description;
        public string Description { get; }
    }

    // Editor icon of a component class (Inspector tabs and cards, Add Component list); also lists the class under Add
    // Component. Icon is a built-in icon name ("Physics", "Camera") or a PNG/BMP/TGA path: absolute, relative to the game
    // project folder, or relative to gameroot/editor. Color tints a built-in icon ("#RRGGBB").
    [AttributeUsage(AttributeTargets.Class, Inherited = true)]
    public sealed class ComponentIconAttribute : Attribute
    {
        public ComponentIconAttribute(string icon) => Icon = icon;
        public string Icon { get; }
        public string? Color { get; set; }
    }
}
