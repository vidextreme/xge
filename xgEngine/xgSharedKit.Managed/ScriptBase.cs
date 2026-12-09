// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    public enum ScriptBaseKind
    {
        Base = 0,
        Interface = 1,
        Lifecycle = 2,
    }

    // Marks what a new script can start from: a type to derive from (Base), an interface to implement (Interface) or a
    // virtual method to override (Lifecycle). The editor's Create Script dialog lists every marked type and method of
    // the engine and the project, with Label (default: the type or method name) and Description as its tooltip, sorted
    // by Order. Requires limits an interface or lifecycle method to scripts whose base derives from that type (a
    // lifecycle method always needs its declaring type). Planned entries are listed but can't be picked: the runtime
    // doesn't call them yet.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Interface | AttributeTargets.Struct | AttributeTargets.Method, Inherited = false)]
    public sealed class ScriptBaseAttribute : Attribute
    {
        public ScriptBaseAttribute(string description) => Description = description;

        public string Description { get; }
        public ScriptBaseKind Kind { get; set; }
        public string? Label { get; set; }
        public int Order { get; set; }
        public Type? Requires { get; set; }
        public bool Planned { get; set; }
    }
}
