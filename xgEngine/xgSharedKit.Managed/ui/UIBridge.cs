// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json.Nodes;
using xg.math;

namespace xg.ui
{
    // The editor's door to the open documents and types of another module, which has its own copy of this kit. Only .NET's
    // own types cross it: text, numbers and delegates. A game never calls it.
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Editor only.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Editor only.")]
    public static class UIBridge
    {
        // While the game isn't played: documents that are set up show in the Game view.
        public static void EditTick() => UIRuntime.EditTick();

        // The asset as it is being edited; null goes back to the built file.
        public static void SetEdited(string guid, string? json)
        {
            if (json is null)
                UIFiles.Edited.Remove(guid);
            else
                UIFiles.Edited[guid] = json;
            AssetChanged(guid);
        }

        public static void AssetChanged(string guid)
        {
            if (ResourceID.TryParse(guid, out ResourceID id))
                UIRuntime.AssetChanged(id.File);
        }

        public static void SetDefaultTheme(string guid) => UITheme.DefaultGuid = ResourceID.TryParse(guid, out ResourceID id) ? id.File : default;

        // The error of a path for a slot of slotType (a component type key, empty for any actor), or null.
        public static string? CheckPath(string slotType, bool item, string path, bool method)
        {
            if (!UIPath.TryParse(path, out UIPath? parsed))
                return "isn't \"Slot > Component.Member\"";
            UIMembers.Check(slotType.Length > 0 ? TypeOfKey(slotType) : null, item, parsed, method, ComponentNamed, out string? error);
            return error;
        }

        public static bool HasType(string key) => TypeOfKey(key) is not null;

        private static Type? TypeOfKey(string key) => ActorRegistry.FindOwnType(key, false) ?? Assemblies().Select(a => a.GetType(key.Split(',')[0], false)).FirstOrDefault(t => t is not null);

        private static Type? ComponentNamed(string name)
        {
            foreach (Assembly assembly in Assemblies())
                foreach (Type type in assembly.GetTypes())
                    if ((type.Name == name || type.FullName == name) && !type.IsAbstract && typeof(IComponent).IsAssignableFrom(type))
                        return type;
            return null;
        }

        private static IEnumerable<Assembly> Assemblies()
        {
            Assembly kit = typeof(UIBridge).Assembly;
            string name = kit.GetName().Name!;
            foreach (Assembly assembly in System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(kit)!.Assemblies)
                if (assembly == kit || !assembly.IsDynamic && assembly.GetReferencedAssemblies().Any(a => a.Name == name))
                    yield return assembly;
        }

        // What can be read (or called) from a component or item type: [{path, type, writable}], two levels deep.
        // type "" lists the component types: [{path, type}].
        public static string Members(string type, bool methods)
        {
            JsonArray list = new();
            if (type.Length == 0)
            {
                foreach (Type component in Assemblies().SelectMany(a => a.GetTypes()).Where(t => t is { IsAbstract: false, IsPublic: true } && typeof(IComponent).IsAssignableFrom(t)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                    list.Add(new JsonObject { ["path"] = component.Name, ["type"] = ActorRegistryKey(component) });
                return list.ToJsonString();
            }
            if ((TypeOfKey(type) ?? ComponentNamed(type)) is not { } start)
                return "[]";
            const BindingFlags all = BindingFlags.Public | BindingFlags.Instance;
            if (methods)
            {
                foreach (MethodInfo method in start.GetMethods(all).Where(m => !m.IsSpecialName && m.DeclaringType != typeof(object) && m.DeclaringType != typeof(Component) && m.GetParameters().Length <= 1).OrderBy(m => m.Name, StringComparer.Ordinal))
                    list.Add(new JsonObject { ["path"] = method.Name, ["type"] = method.GetParameters() is [var only] ? only.ParameterType.Name : string.Empty });
                return list.ToJsonString();
            }
            void Add(Type from, string prefix, int depth)
            {
                foreach (MemberInfo member in from.GetMembers(all))
                {
                    if (member is not (FieldInfo or PropertyInfo) || member.DeclaringType == typeof(Component) || UIMembers.Find(from, member.Name) is null)
                        continue;
                    Type kind = UIMembers.TypeOf(member);
                    string path = prefix + member.Name;
                    if (depth < 2 && !kind.IsPrimitive && !kind.IsEnum && kind != typeof(string) && kind.Assembly == from.Assembly && !typeof(IComponent).IsAssignableFrom(kind))
                        Add(kind, path + ".", depth + 1);
                    list.Add(new JsonObject { ["path"] = path, ["type"] = kind.Name, ["writable"] = UIMembers.CanWrite(member) });
                }
            }
            Add(start, string.Empty, 0);
            return list.ToJsonString();
        }

        private static string ActorRegistryKey(Type type) => $"{type.FullName}, {type.Assembly.GetName().Name}";

        // What a path reads from an actor now, as JSON (a number, a text or a bool); null when it reads nothing.
        public static string? Read(ulong actor, string path)
        {
            if (!UIPath.TryParse(path, out UIPath? parsed) || Actor.Known(new ActorID(actor)) is not { } found || !UIMembers.TryRead(found, parsed, out object? value))
                return null;
            return (value switch
            {
                bool on => JsonValue.Create(on),
                string text => JsonValue.Create(text),
                xg.math.Color color => UICatalog.WriteColor(UIValue.Of(color.r, color.g, color.b, color.a)),
                Enum choice => JsonValue.Create(choice.ToString()),
                IConvertible number => JsonValue.Create(Convert.ToDouble(number, System.Globalization.CultureInfo.InvariantCulture)),
                _ => JsonValue.Create(value!.ToString() ?? string.Empty),
            }).ToJsonString();
        }

        // The open documents, topmost first: [{id, name, asset, actor, order, modal, size, scale}].
        public static string Documents()
        {
            JsonArray list = new();
            foreach (UIView view in UI.Open)
            {
                (float width, float height, float scale) = view.Size;
                UIDocument? component = UIRuntime.Documents.Find(d => ReferenceEquals(d.View, view));
                list.Add(new JsonObject
                {
                    ["id"] = view.Native,
                    ["asset"] = view.AssetGuid,
                    ["actor"] = component is { IsAttached: true } ? component.Actor.Name : string.Empty,
                    ["order"] = view.Options.Order,
                    ["space"] = view.Options.Space.ToString(),
                    ["modal"] = view.Data.Modal,
                    ["hidden"] = view.Hidden,
                    ["preview"] = view.IsPreview,
                    ["width"] = JSONNumber.Write(width),
                    ["height"] = JSONNumber.Write(height),
                    ["scale"] = JSONNumber.Write(scale),
                });
            }
            return list.ToJsonString();
        }

        // {device, cursor, pointerOverUI, typing, focus: {document, element}, hover, elements}
        public static string Status()
        {
            UIStatus status = UI.Status;
            JsonNode? Name(uint document, uint element) => UIRuntime.Views.Find(v => v.Native == document) is { } view && view.FindNative(element) is { } found
                ? new JsonObject { ["document"] = document, ["element"] = found.Id, ["name"] = found.Data.Title } : null;
            return new JsonObject
            {
                ["device"] = status.Device.ToString(),
                ["cursor"] = status.Cursor.ToString(),
                ["pointerOverUI"] = status.PointerOverUI,
                ["typing"] = status.Typing,
                ["focus"] = Name(status.FocusDocument, status.FocusElement),
                ["hover"] = Name(status.HoverDocument, status.HoverElement),
                ["documents"] = status.Documents,
                ["elements"] = status.Elements,
                ["viewWidth"] = JSONNumber.Write(status.ViewWidth),
                ["viewHeight"] = JSONNumber.Write(status.ViewHeight),
                ["layoutMs"] = JSONNumber.Write(MathF.Round(status.LayoutMs, 3)),
                ["drawMs"] = JSONNumber.Write(MathF.Round(status.DrawMs, 3)),
            }.ToJsonString();
        }

        // The elements of an open document: [{path, id, type, rect, shown, states, text, value}]. Null when it isn't open.
        public static string? Elements(uint document)
        {
            if (UIRuntime.Views.Find(v => v.Native == document) is not { } view)
                return null;
            JsonArray list = new();
            void Add(UIScope scope, string prefix)
            {
                foreach (UIElement element in scope.Elements.Values)
                {
                    UIElementInfo info = Placed(element);
                    string path = prefix + element.Data.Title;
                    JsonObject json = new()
                    {
                        ["path"] = path,
                        ["id"] = element.Id,
                        ["type"] = element.Type.ToString(),
                        ["rect"] = new JsonArray(JSONNumber.Write(info.X), JSONNumber.Write(info.Y), JSONNumber.Write(info.Width), JSONNumber.Write(info.Height)),
                        ["shown"] = info.IsShown,
                    };
                    string[] states = Enum.GetValues<UIState>().Where(s => s is not (UIState.Normal or UIState.Count) && info.Is(s)).Select(s => s.ToString()).ToArray();
                    if (states.Length > 0)
                        json["states"] = new JsonArray(states.Select(s => (JsonNode?)s).ToArray());
                    if (UICatalog.Get(UIProperty.Text).IsFor(element.Type))
                        json["text"] = element.GetText(UIProperty.Text);
                    if (UICatalog.Get(UIProperty.Value).IsFor(element.Type))
                        json["value"] = JSONNumber.Write(element.GetNumber(UIProperty.Value));
                    if (element is ScrollView)
                        json["scroll"] = new JsonArray(JSONNumber.Write(info.ScrollX), JSONNumber.Write(info.ScrollY));
                    if (element is ListView rows)
                        json["items"] = rows.Count;
                    list.Add(json);
                    if (scope.InsideOf(element) is { } inner)
                        Add(inner, path + "/");
                    if (element is ListView items)
                        foreach ((int index, UIScope item) in items.Items.OrderBy(i => i.Key))
                            Add(item, $"{path}[{index}]/");
                }
            }
            Add(view.Scope, string.Empty);
            return list.ToJsonString();
        }

        // The element at a point in UI pixels: "path", or empty.
        public static string ElementAt(uint document, float x, float y) =>
            UIRuntime.Views.Find(v => v.Native == document)?.HitTest(x, y) is { } element ? $"{element.Data.Title} ({element.Id})" : string.Empty;

        // The nearest World or Texture document on a ray: {document, element, path, position, point, distance, blockedBy?}.
        // blockedBy is the actor before it that stops the pointer. direction all zero: the ray through a point of the Game
        // view, x and y from 0 to 1. Null when it meets none.
        public static string? Raycast(float[] origin, float[] direction, float maxDistance)
        {
            Ray ray = new(new Vector3(origin[0], origin[1], origin[2]), new Vector3(direction[0], direction[1], direction[2]));
            if (direction.All(v => v == 0.0f) && !UI.TryScreenRay(origin[0], origin[1], out ray))
                return null;
            if (!UI.Raycast(ray, out UIHit hit, maxDistance))
                return null;
            JsonObject json = new()
            {
                ["document"] = hit.Document.Native,
                ["element"] = hit.Element?.Id,
                ["path"] = hit.Element?.Data.Title,
                ["position"] = new JsonArray(JSONNumber.Write(hit.Position.x), JSONNumber.Write(hit.Position.y)),
                ["point"] = new JsonArray(JSONNumber.Write(hit.Point.x), JSONNumber.Write(hit.Point.y), JSONNumber.Write(hit.Point.z)),
                ["distance"] = JSONNumber.Write(hit.Distance),
            };
            if (UIRuntime.Documents.Find(d => ReferenceEquals(d.View, hit.Document)) is { } component)
            {
                if (component.MaxDistance > 0.0f && hit.Distance > component.MaxDistance)
                    json["tooFar"] = true;
                List<PhysicsHit> solids = new();
                if (component.BlockedBySolids && Physics.RaycastAll(ray, solids, hit.Distance, component.BlockingLayers) > 0)
                    foreach (PhysicsHit solid in solids)
                        if (solid.Actor.Value != component.Actor.ID.Value && solid.Distance < hit.Distance - 0.001f
                            && !UIRuntime.Areas.Exists(a => a.Actor.ID.Value == solid.Actor.Value && a.Texture.Equals(component.Texture)))
                        {
                            json["blockedBy"] = Actor.Known(solid.Actor)?.Name ?? solid.Actor.Value.ToString();
                            break;
                        }
            }
            return json.ToJsonString();
        }

        // Clicks at a point of a document, in UI pixels.
        public static string Click(uint document, float x, float y)
        {
            if (UIRuntime.Views.Find(v => v.Native == document) is not { } view)
                return "That document isn't open";
            UIPointer pointer = new() { X = x, Y = y, Inside = 1 };
            view.SendPointer(pointer);
            view.SendPointer(pointer with { Buttons = 1 });
            view.SendPointer(pointer);
            return string.Empty;
        }

        // Sends input to one document: press, focus, text, submit, back, up, down, left, right, next, previous.
        // Returns what is wrong, or empty.
        public static string Send(uint document, string action, string element, string text)
        {
            if (UIRuntime.Views.Find(v => v.Native == document) is not { } view)
                return "That document isn't open";
            UIElement? target = element.Length == 0 ? null : view.FindById(element) ?? view.Find(element) ?? view.AllElements.FirstOrDefault(e => e.Id == element || e.Name == element);
            if (element.Length > 0 && target is null)
                return $"There is no element \"{element}\" in it";
            switch (action)
            {
                case "press":
                    if (target is null)
                        return "press needs an element";
                    UIElementInfo info = Placed(target);
                    if (!info.IsShown || info.Is(UIState.Disabled))
                        return $"{target} {(info.IsShown ? "is disabled" : "isn't shown")}";
                    UIPointer pointer = new() { X = info.X + info.Width * 0.5f, Y = info.Y + info.Height * 0.5f, Inside = 1 };
                    if (view.HitTest(pointer.X, pointer.Y, true) is { } hit && !ReferenceEquals(hit, target) && !IsIn(hit, target))
                        return $"{hit} covers {target}";
                    view.SendPointer(pointer);
                    view.SendPointer(pointer with { Buttons = 1 });
                    view.SendPointer(pointer);
                    return string.Empty;
                case "scroll":
                    if (target is not ScrollView scroll)
                        return "scroll needs a Scroll or a List";
                    string[] to = text.Split(',');
                    scroll.ScrollTo(float.Parse(to[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(to[1], System.Globalization.CultureInfo.InvariantCulture));
                    return string.Empty;
                case "focus":
                    if (target is null)
                        view.ClearFocus();
                    else
                        target.Focus();
                    return string.Empty;
                case "text":
                    target?.Focus();
                    view.SendText(text);
                    return string.Empty;
                default:
                    if (!Enum.TryParse(action, true, out UICommand command) || command == UICommand.None)
                        return $"There is no action \"{action}\"";
                    target?.Focus();
                    view.SendCommand(command);
                    return string.Empty;
            }
        }

        // Where it shows: its place from the layout, moved with its own offset and the ones around it.
        private static UIElementInfo Placed(UIElement element)
        {
            UIElementInfo info = element.Info;
            for (UIElement? at = element; at is not null; at = at.Parent)
                (info.X, info.Y) = (info.X + at.GetNumber(UIProperty.OffsetX), info.Y + at.GetNumber(UIProperty.OffsetY));
            return info;
        }

        private static bool IsIn(UIElement element, UIElement ancestor)
        {
            for (UIElement? at = element; at is not null; at = at.Parent)
                if (ReferenceEquals(at, ancestor))
                    return true;
            return false;
        }
    }
}
