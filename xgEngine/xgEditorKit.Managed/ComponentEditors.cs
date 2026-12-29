// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.imui;

namespace xg.editor
{
    // Draws one data struct of a data component in place of the default field list (the Camera card). Gets the boxed
    // element and returns the element to store (the same box when nothing changed).
    public interface IComponentDataEditor
    {
        // Full name of the data struct it draws ("xg.CameraData").
        string DataType { get; }
        object OnGUI(ActorID actor, object data);
    }

    // An extra card under a component's card in the Inspector (the camera preview).
    public interface IComponentPreview
    {
        // Full name of the component type it previews ("xg.Camera").
        string ComponentType { get; }
        string Title { get; }
        Icon Icon => Icon.Eye;
        void OnGUI(ActorID actor, object component);
        // The Inspector stopped showing it (free render views and the like).
        void Release() { }
    }

    // Chips at the right end of a card's header. A data editor adds them to its component's card, a preview to its own.
    public interface ICardBadges
    {
        // Calls Gui.CardBadge for each.
        void AddBadges(ActorID actor);
    }

    // The registered data editors and previews, matched by type full name so copies of a type in other load contexts
    // find them too. The editor registers its own at startup. A project's Editor scripts get theirs registered
    // automatically: any class with a parameterless constructor that implements IComponentDataEditor or
    // IComponentPreview, e.g.
    //     public sealed class OrbiterPreview : IComponentPreview { public string ComponentType => "SampleGame.Orbiter"; ... }
    // Those sit over the editor's own for the same type and go away again when the scripts reload.
    public static class ComponentEditors
    {
        private static readonly Dictionary<string, IComponentDataEditor> _data = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, IComponentPreview> _previews = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, IComponentDataEditor> _assemblyData = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, IComponentPreview> _assemblyPreviews = new(StringComparer.Ordinal);

        public static void Register(IComponentDataEditor editor) => _data[editor.DataType] = editor;

        public static void Register(IComponentPreview preview) => _previews[preview.ComponentType] = preview;

        // Registers one instance of every IComponentDataEditor and IComponentPreview class in assembly (an Editor
        // scripts assembly); returns how many. Failures are logged and skipped.
        public static int RegisterAssembly(Assembly assembly)
        {
            int count = 0;
            foreach (Type type in LoadableTypes(assembly))
            {
                if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters || type.GetConstructor(Type.EmptyTypes) is null)
                    continue;
                bool isData = typeof(IComponentDataEditor).IsAssignableFrom(type);
                bool isPreview = typeof(IComponentPreview).IsAssignableFrom(type);
                if (!isData && !isPreview)
                    continue;
                try
                {
                    object instance = Activator.CreateInstance(type)!;
                    if (instance is IComponentDataEditor data)
                        _assemblyData[data.DataType] = data;
                    if (instance is IComponentPreview preview)
                        _assemblyPreviews[preview.ComponentType] = preview;
                    count++;
                }
                catch (Exception e)
                {
                    Debug.LogError($"[Inspector] Could not create component editor {type.FullName}: {(e.InnerException ?? e).Message}");
                }
            }
            return count;
        }

        // Drops (and releases) everything RegisterAssembly added from assembly.
        public static void UnregisterAssembly(Assembly assembly)
        {
            foreach (string key in _assemblyData.Where(p => p.Value.GetType().Assembly == assembly).Select(p => p.Key).ToList())
                _assemblyData.Remove(key);
            foreach (string key in _assemblyPreviews.Where(p => p.Value.GetType().Assembly == assembly).Select(p => p.Key).ToList())
            {
                try
                {
                    _assemblyPreviews[key].Release();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
                _assemblyPreviews.Remove(key);
            }
        }

        public static IComponentDataEditor? DataEditor(Type dataType)
        {
            if (dataType.FullName is not string name)
                return null;
            return _assemblyData.TryGetValue(name, out IComponentDataEditor? own) ? own
                : _data.TryGetValue(name, out IComponentDataEditor? editor) ? editor : null;
        }

        public static IComponentPreview? Preview(Type componentType)
        {
            if (componentType.FullName is not string name)
                return null;
            return _assemblyPreviews.TryGetValue(name, out IComponentPreview? own) ? own
                : _previews.TryGetValue(name, out IComponentPreview? preview) ? preview : null;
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
        }
    }
}
