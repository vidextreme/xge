using System.Reflection;
using xg;

namespace SampleGame
{
    // Game-wide hooks without an actor. Any static method marked [GameInit] runs when the project's scripts load,
    // [GameUpdate] (float deltaTime) runs every frame of play, and [GameShutdown] runs when the scripts unload.
    // A hot reload calls [GameUnload] and [GameReload] methods instead of Shutdown and Init, when there are any.
    // Here they take the ball game from the main menu to its levels and back, and open the ball game's UI next to every
    // level. The levels after the first come from the DLCFun kit, found by name: a game built without the kit has no such
    // type and simply ends after level 1.
    public static class GameRunner
    {
        private static readonly ResourceGUID _menuScene = AssetReference.FromText("6af41b592c734edd81e73c1202617837").Guid;
        private static readonly ResourceGUID _uiScene = AssetReference.FromText("6bbb25dfad6e45aa9b7f0adf062e8e33").Guid;
        private static readonly ResourceGUID _firstLevel = AssetReference.FromText("2ab1ba361f1e5a738230772c486c321b").Guid;

        // Root actors of the scenes opened here. Unlike those of the scene that play started with, they can be destroyed.
        private static readonly List<Actor> _opened = new();
        private static ulong _lastFrame;
        private static int _wanted = -1;
        private static bool _loading;

        // The level in play, from 1.
        public static int Level => Goal.Current?.Level ?? 1;

        public static int LevelCount => 1 + Extra("Levels").Length;

        public static bool CameFromLevel { get; private set; }

        [GameInit]
        public static void Init()
        {
            Debug.Log("[Project] SampleGame initialized");
        }

        [GameUpdate]
        public static void Update(float deltaTime)
        {
            ForgetLastPlay();
            if (_loading || Time.Scale <= 0.0f)
                return;
            if (_wanted >= 0)
                Change();
            else if (StickyBall.Current is not null && BallHUD.Current is null)
                Open(_uiScene, null);
        }

        [GameShutdown]
        public static void Shutdown()
        {
            Debug.Log("[Project] SampleGame shut down");
        }

        public static string LevelName(int level)
        {
            string[] names = Extra("Names");
            return level <= 1 ? "Toy Room" : level - 2 < names.Length ? names[level - 2] : $"Level {level}";
        }

        public static void FinishLevel(int level)
        {
            Debug.Log($"[Project] Level {level} done with {StickyBall.Current?.Count ?? 0} thing(s) on a {StickyBall.Current?.Diameter ?? 0.0f:0.00} m ball");
            BallHUD.Current?.Finish(level < LevelCount);
        }

        // 0 is the main menu. Happens once time runs again.
        public static void GoTo(int level) => _wanted = Math.Clamp(level, 0, LevelCount);

        // Closing the program would close the editor too, so there it only says so.
        public static void Quit()
        {
            if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "xgEditor.CoreCLR"))
                Debug.Log("[Project] Quit: a built game closes here");
            else
                ScriptRuntime.RequestQuit();
        }

        private static string[] Extra(string field)
        {
            Type? pack = Type.GetType("xg.SampleKits.DLCFun.LevelPack, xg.SampleKits.DLCFun");
            return pack?.GetField(field, BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string[] ?? [];
        }

        // Statics outlive Stop in the editor. A gap in the frames with none of the opened actors left is a new play.
        private static void ForgetLastPlay()
        {
            ulong frame = Time.FrameCount;
            bool gap = frame > _lastFrame + 1;
            _lastFrame = frame;
            _opened.RemoveAll(actor => !actor.IsValid);
            if (!gap || _opened.Count > 0)
                return;
            _wanted = -1;
            _loading = false;
            CameFromLevel = false;
        }

        // The scene that play started with is switched off, not destroyed: Stop can switch actors back on, but can't bring
        // destroyed ones back.
        private static void Change()
        {
            int level = _wanted;
            _wanted = -1;
            CameFromLevel = level == 0;
            ResourceGUID scene = level == 0 ? _menuScene : level == 1 ? _firstLevel : AssetReference.FromText(Extra("Levels")[level - 2]).Guid;
            List<ActorID> old = new();
            ActorTree.GetRoots(old);
            List<Actor> opened = new(_opened);
            Open(scene, () =>
            {
                foreach (Actor actor in opened)
                {
                    _opened.Remove(actor);
                    old.Remove(actor.ID);
                    if (actor.IsValid)
                        actor.Destroy();
                }
                foreach (ActorID actor in old)
                    ActorTree.SetActive(actor, false);
                Debug.Log(level == 0 ? "[Project] Main menu" : $"[Project] Level {level}");
            });
        }

        private static void Open(ResourceGUID scene, Action? then)
        {
            _loading = true;
            Operation<List<Actor>> load = SceneLoader.LoadAsync(scene);
            load.Completed += done =>
            {
                _loading = false;
                if (done.Status != OperationStatus.Succeeded)
                    return;
                then?.Invoke();
                _opened.AddRange(load.Result!);
            };
        }
    }
}
