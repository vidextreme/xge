using System.Reflection;
using xg;

namespace SampleGame
{
    // Game-wide hooks without an actor. Any static method marked [GameInit] runs when the project's scripts load,
    // [GameUpdate] (float deltaTime) runs every frame of play, and [GameShutdown] runs when the scripts unload.
    // A hot reload calls [GameUnload] and [GameReload] methods instead of Shutdown and Init, when there are any.
    // Here they time the ball game and take it from level to level. The levels after the first come from the DLCFun kit,
    // found by name: a game built without the kit has no such type and simply ends after level 1.
    public static class GameRunner
    {
        private const float NextLevelDelay = 3.0f;

        private static float _played;
        private static float _levelStart;
        private static float _nextIn;
        private static ResourceGUID _next;
        private static bool _loading;

        [GameInit]
        public static void Init()
        {
            Debug.Log("[Project] SampleGame initialized");
        }

        [GameUpdate]
        public static void Update(float deltaTime)
        {
            _played += deltaTime;
            if (_next.IsZero || _loading || (_nextIn -= deltaTime) > 0.0f)
                return;
            _loading = true;
            LoadNext();
        }

        [GameShutdown]
        public static void Shutdown()
        {
            Debug.Log("[Project] SampleGame shut down");
        }

        public static void FinishLevel(int level)
        {
            int things = StickyBall.Current?.Count ?? 0;
            float size = StickyBall.Current?.Diameter ?? 0.0f;
            Debug.Log($"[Project] Level {level} done in {_played - _levelStart:0.0} s with {things} thing(s) on a {size:0.00} m ball");
            string[] extra = ExtraLevels();
            if (level < 1 || level > extra.Length)
            {
                Debug.Log("[Project] That was the last level");
                return;
            }
            _next = AssetReference.FromText(extra[level - 1]).Guid;
            _nextIn = NextLevelDelay;
        }

        private static string[] ExtraLevels()
        {
            Type? pack = Type.GetType("xg.SampleKits.DLCFun.LevelPack, xg.SampleKits.DLCFun");
            return pack?.GetField("Levels", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as string[] ?? [];
        }

        // The old level is switched off, not destroyed: Stop can switch actors back on, but can't bring destroyed ones back.
        private static void LoadNext()
        {
            List<ActorID> old = new();
            ActorTree.GetRoots(old);
            Operation<List<Actor>> load = SceneLoader.LoadAsync(_next);
            load.Completed += done =>
            {
                _loading = false;
                _next = default;
                if (done.Status != OperationStatus.Succeeded)
                    return;
                foreach (ActorID actor in old)
                    ActorTree.SetActive(actor, false);
                _levelStart = _played;
                Debug.Log("[Project] Next level");
            };
        }
    }
}
