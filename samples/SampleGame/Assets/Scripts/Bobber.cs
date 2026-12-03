using xg;

namespace SampleGame
{
    // The data that Bobber keeps per actor, in a native pool. Data structs must be unmanaged (no references).
    // [HideInInspector] fields stay out of the Inspector and aren't saved with the scene.
    public struct BobData : IComponentData
    {
        public Wave Wave;

        [HideInInspector]
        public float Time;

        [HideInInspector]
        public float RestY;

        [HideInInspector]
        public int Started;
    }

    // OnDataUpdate example (ECS-style). A ComponentDataSet<T> keeps its fields in native pools instead of the object;
    // IComponentDataUpdate<TSelf, TWrite, TRead> registers a static OnDataUpdate that gets every element by ref, plus a
    // read-only copy of other data the actor has (here its TransformData). Elements are updated in parallel jobs when
    // there are many, so OnDataUpdate must not touch objects: engine data like transforms is read-only there, and
    // changes to it go through context.Commands, which play back on the main thread. Runs during play only.
    // See the "Bobbers" row and "Blocky" in Scenes/Showcase.
    [ComponentIcon("Effects", Color = "#60C0A0")]
    [ComponentDescription("Bobs its actor up and down along a sine wave during play, around the height it had when play started.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Bobber : ComponentDataSet<BobData>, IComponentDataUpdate<Bobber, BobData, TransformData>
    {
        public static void OnDataUpdate(ref BobData data, in TransformData transform, in DataUpdateContext context)
        {
            if (data.Started == 0)
            {
                data.Started = 1;
                data.RestY = transform.PositionY;
            }
            data.Time += context.DeltaTime;
            TransformData moved = transform;
            moved.PositionY = data.RestY + data.Wave.Sample(data.Time);
            context.Commands.SetLocalTransform(context.Actor, moved);
        }

        protected override void OnAttached()
        {
            if (Data1.Wave.Frequency == 0.0f && Data1.Wave.Amplitude == 0.0f)
                Data1.Wave = new Wave { Amplitude = 0.5f, Frequency = 0.5f };
        }
    }
}
