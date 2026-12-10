// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A control enum found in a game-side assembly: its full name and its members with their [ControlFormer] names and
    // [Bind] defaults (read by attribute name, so it works for any load context's copy of the kit).
    public sealed record ControlEnumInfo(Type Type, string FullName, bool Marked, IReadOnlyList<ControlMember> Members)
    {
        public string Name => Type.Name;
    }

    // Finds the enums marked [Controls] (and any enum by name, for profiles whose enum lost the attribute), cached until
    // the project's scripts load again.
    public static class ControlEnums
    {
        public const string ControlsAttribute = "xg.ControlsAttribute";
        public const string BindAttribute = "xg.BindAttribute";
        public const string FormerAttribute = "xg.ControlFormerAttribute";

        private static List<ControlEnumInfo>? _marked;
        private static readonly Dictionary<string, ControlEnumInfo?> _byName = new(StringComparer.Ordinal);

        public static IReadOnlyList<ControlEnumInfo> Marked
        {
            get => _marked ??= Collect();
        }

        // Bumped every time the scripts load again, so open editors re-sync with the new enums.
        public static int Version { get; private set; }

        public static void Invalidate()
        {
            Version++;
            _marked = null;
            _byName.Clear();
        }

        // The enum with this full name, marked or not; null when no loaded assembly declares it.
        public static ControlEnumInfo? Find(string fullName)
        {
            if (fullName.Length == 0)
                return null;
            if (_byName.TryGetValue(fullName, out ControlEnumInfo? cached))
                return cached;
            ControlEnumInfo? found = Marked.FirstOrDefault(e => e.FullName == fullName);
            if (found is null)
            {
                foreach (Assembly assembly in ScriptBases.GameAssemblies())
                {
                    if (assembly.GetType(fullName, false) is Type { IsEnum: true } type)
                    {
                        found = Describe(type);
                        break;
                    }
                }
            }
            _byName[fullName] = found;
            return found;
        }

        // The enums a .cs file declares (matched by type name against the file's text, then by the file name).
        public static IReadOnlyList<ControlEnumInfo> DeclaredIn(string fullPath)
        {
            string text;
            try
            {
                text = File.ReadAllText(fullPath);
            }
            catch (IOException)
            {
                return Array.Empty<ControlEnumInfo>();
            }
            return Marked.Where(e => System.Text.RegularExpressions.Regex.IsMatch(text, $@"\benum\s+{System.Text.RegularExpressions.Regex.Escape(e.Name)}\b")).ToList();
        }

        // "MyControlID" -> "MyControl"; "PlayerControls" stays.
        public static string SuggestedName(string enumName)
        {
            foreach (string suffix in new[] { "ID", "Id", "Ids", "IDs" })
                if (enumName.Length > suffix.Length && enumName.EndsWith(suffix, StringComparison.Ordinal))
                    return enumName[..^suffix.Length];
            return enumName;
        }

        private static List<ControlEnumInfo> Collect()
        {
            Dictionary<string, ControlEnumInfo> found = new(StringComparer.Ordinal);
            foreach (Assembly assembly in ScriptBases.GameAssemblies())
            {
                foreach (Type type in LoadableTypes(assembly))
                {
                    if (!type.IsEnum || type.FullName is not string name || !HasAttribute(type.GetCustomAttributesData(), ControlsAttribute))
                        continue;
                    found.TryAdd(name, Describe(type));
                }
            }
            return found.Values.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static ControlEnumInfo Describe(Type type)
        {
            List<ControlMember> members = new();
            foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                IList<CustomAttributeData> attributes = field.GetCustomAttributesData();
                members.Add(new ControlMember(field.Name, Strings(attributes, FormerAttribute), Strings(attributes, BindAttribute)));
            }
            return new ControlEnumInfo(type, type.FullName ?? type.Name, HasAttribute(type.GetCustomAttributesData(), ControlsAttribute), members);
        }

        private static bool HasAttribute(IList<CustomAttributeData> attributes, string name) =>
            attributes.Any(a => a.AttributeType.FullName == name);

        private static List<string> Strings(IList<CustomAttributeData> attributes, string name)
        {
            List<string> values = new();
            foreach (CustomAttributeData data in attributes)
            {
                if (data.AttributeType.FullName != name)
                    continue;
                foreach (CustomAttributeTypedArgument argument in data.ConstructorArguments)
                {
                    if (argument.Value is IReadOnlyCollection<CustomAttributeTypedArgument> items)
                        values.AddRange(items.Select(i => i.Value as string).OfType<string>());
                    else if (argument.Value is string single)
                        values.Add(single);
                }
            }
            return values;
        }

        private static IEnumerable<Type> LoadableTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                return e.Types.Where(t => t is not null)!;
            }
            catch (Exception)
            {
                return Array.Empty<Type>();
            }
        }
    }
}
