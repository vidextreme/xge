using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using xg;

namespace GameDemoModule
{
    // The NativeAOT test module's own component: counts its updates for the [Actors] check.
    internal sealed class DemoEnemy : IComponentUpdate<DemoEnemy>
    {
        public int UpdateCount;

        public static void OnUpdate(DemoEnemy component, float deltaTime) => component.UpdateCount++;
    }

    public static class GameDemoModuleEntry
    {
        [UnmanagedCallersOnly(EntryPoint = "XG_Init", CallConvs = new[] { typeof(CallConvCdecl) })]
        public static int Init(nint enginePtr, uint moduleID)
        {
            ScriptRuntime.Initialize(enginePtr, moduleID);

            // Example: register a managed log callback
            ScriptRuntime.AddLogCallback(OnLog);
            Console.WriteLine("wow");

            _enemy = Actor.Create("demo enemy").AddComponent<DemoEnemy>();
            if (Environment.GetEnvironmentVariable("XG_RESOURCE_TEST") == "1")
            {
                Resources.RegisterTestType("test.demo");
                ResourceHandle shared = Resources.Acquire(Resources.FindType("test.shared"), ResourceID.Parse("a0000000000000000000000000000001/c0000000000000000000000000000001"));
                Debug.Log($"[Resources] NativeAOT shared handle {shared.Value:x}, state {shared.State}");
            }
            return 1;
        }

        static DemoEnemy _enemy = null!;
        static bool _reported;
        static long _frames;

        [UnmanagedCallersOnly(EntryPoint = "XG_Update")]
        public static void Update(float dt)
        {
            long frames = ++_frames;
            if (!_reported && frames >= 60)
            {
                _reported = true;
                Debug.Log($"[Actors] NativeAOT: {ActorRegistry.Count} actor(s) after {frames} frames: DemoEnemy updated {_enemy.UpdateCount} times");
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "XG_Shutdown")]
        public static void Shutdown()
        {
            ScriptRuntime.Shutdown();
        }

        private static void OnLog(MessageType type, IntPtr msgPtr)
        {
            string msg = Marshal.PtrToStringAnsi(msgPtr) ?? string.Empty;
            // Console.WriteLine($"[{type}] {msg} waasdadsds");
        }

        [UnmanagedCallersOnly(EntryPoint = "XG_OnMessage", CallConvs = new[] { typeof(CallConvCdecl) })]
        public static void OnMessage(nint typeName, nint payload, int payloadSize)
        {

        }
    }
}
