// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;

namespace xg
{
    // Marks a static, parameterless method in a game project's scripts to run once when the scripts load.
    [AttributeUsage(AttributeTargets.Method)]
    [ScriptBase("No component: static methods marked [GameInit], [GameUpdate] and [GameShutdown] run when the game scripts load, every frame, and when they unload for good.",
        Label = "Static class", Order = 40)]
    public sealed class GameInitAttribute : Attribute
    {
    }

    // Marks a static method taking (float deltaTime) to run every frame. With a [DispatchGroup] it runs in that group, with
    // the component updates: in play mode only, and at the game's time scale.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class GameUpdateAttribute : Attribute
    {
    }

    // Marks a static method taking (float fixedDeltaTime) to run once per fixed step (EngineConfig.FixedUpdateHz) while
    // the game runs, before the physics step.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class GameFixedUpdateAttribute : Attribute
    {
    }

    // Marks a static, parameterless method to run when the scripts unload for good (not for a hot reload).
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class GameShutdownAttribute : Attribute
    {
    }

    // Marks a static, parameterless method to run when the scripts load again after a hot reload, instead of the
    // [GameInit] methods. Actors and component values are already restored; statics start fresh.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class GameReloadAttribute : Attribute
    {
    }

    // Marks a static, parameterless method to run when the scripts unload for a hot reload, instead of the
    // [GameShutdown] methods. Actors stay; their component values are captured right before.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class GameUnloadAttribute : Attribute
    {
    }

    // Runtime behind a game project's generated ScriptEntry: initializes the engine bindings for the module, registers
    // the [RenderFeature] types and calls the [GameInit]/[GameUpdate]/[GameShutdown] methods found in the project's
    // script assembly.
    public static class GameScriptHost
    {
        private static readonly List<Action> _init = new();
        private static readonly List<Action<float>> _update = new();
        private static readonly List<Action> _shutdown = new();
        private static readonly List<Action> _reload = new();
        private static readonly List<Action> _unload = new();
        private static readonly List<Type> _renderFeatureTypes = new();

        public static Assembly? ScriptAssembly { get; private set; }

        // Set by the editor before Init when the scripts load for a hot reload, and before Shutdown when they unload
        // for one.
        public static bool IsReload { get; set; }
        public static bool IsUnloading { get; set; }

        public static bool Init(nint engine, uint moduleID, Assembly scripts)
        {
            ScriptRuntime.Initialize(engine, moduleID);
            ScriptAssembly = scripts;
            RuntimeKits.Load(scripts);
            if (IsReload || !DebuggerWait.Begin())
                Start(scripts);
            return true;
        }

        private static void Start(Assembly scripts)
        {
            Collect(scripts);
            RenderFeatures.RegisterTypes(_renderFeatureTypes);
            _renderFeatureTypes.Clear();
            foreach (Action init in IsReload ? _reload : _init)
                Invoke(init);
            if (!IsReload && ScriptRuntime.StartScene is { IsZero: false } startScene)
                SceneLoader.Load(startScene);
        }

        public static void Update(float deltaTime)
        {
            if (DebuggerWait.IsWaiting)
            {
                if (DebuggerWait.Update(deltaTime) && ScriptAssembly is { } scripts)
                    Start(scripts);
                return;
            }
            foreach (Action<float> update in _update)
            {
                try
                {
                    update(deltaTime);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        public static void Shutdown()
        {
            foreach (Action shutdown in IsUnloading ? _unload : _shutdown)
                Invoke(shutdown);
            Moods.Clear(ScriptRuntime.ModuleID);
            DispatchGraph.ClearScenes(ScriptRuntime.ModuleID);
            _init.Clear();
            _update.Clear();
            _shutdown.Clear();
            _reload.Clear();
            _unload.Clear();
            ScriptRuntime.Shutdown();
        }

        private static void Collect(Assembly scripts)
        {
            Type[] types;
            try
            {
                types = scripts.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t is not null).ToArray()!;
            }

            foreach (Type type in types)
            {
                if (type.IsDefined(typeof(RenderFeatureAttribute), false))
                    _renderFeatureTypes.Add(type);
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (method.IsDefined(typeof(GameInitAttribute)) && method.GetParameters().Length == 0)
                        _init.Add(method.CreateDelegate<Action>());
                    if (method.IsDefined(typeof(GameUpdateAttribute)) && IsUpdateSignature(method))
                    {
                        Action<float> update = method.CreateDelegate<Action<float>>();
                        if (Dispatch.GroupOf(method) is { } group)
                            DispatchGraph.Add(new StaticStep(Dispatch.NameOf(method), group, DispatchStepKind.Update, DispatchStep.ObjectPhase, update));
                        else
                            _update.Add(update);
                    }
                    if (method.IsDefined(typeof(GameFixedUpdateAttribute)) && IsUpdateSignature(method))
                        DispatchGraph.Add(new StaticStep(Dispatch.NameOf(method), Dispatch.GroupOf(method), DispatchStepKind.FixedUpdate, DispatchStep.ObjectPhase, method.CreateDelegate<Action<float>>()));
                    if (method.IsDefined(typeof(GameShutdownAttribute)) && method.GetParameters().Length == 0)
                        _shutdown.Add(method.CreateDelegate<Action>());
                    if (method.IsDefined(typeof(GameReloadAttribute)) && method.GetParameters().Length == 0)
                        _reload.Add(method.CreateDelegate<Action>());
                    if (method.IsDefined(typeof(GameUnloadAttribute)) && method.GetParameters().Length == 0)
                        _unload.Add(method.CreateDelegate<Action>());
                }
            }
        }

        private static bool IsUpdateSignature(MethodInfo method)
        {
            ParameterInfo[] parameters = method.GetParameters();
            return parameters.Length == 1 && parameters[0].ParameterType == typeof(float);
        }

        private static void Invoke(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }
    }
}
