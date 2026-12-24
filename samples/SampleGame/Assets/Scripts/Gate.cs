using System.Threading.Tasks;
using xg;
using xg.math;

namespace SampleGame
{
    // A gate that slides up, opened by the Choreo Graph sample (Choreo/GateShow.xcg). A slot of the graph asks for an
    // actor with this component, so Open gets it as slot.Object. The parameters after the context show in the Inspector.
    [ComponentIcon("Lock", Color = "#D77A9B")]
    [ComponentDescription("A gate that a Choreo Graph can open.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Gate : Component
    {
        [NotchTags("m")]
        [Tooltip("How far it slides up")]
        public float Height = 3.0f;

        private bool _isOpen;

        [Step("Open Gate", Category = "Sample", Note = "Slides the gate up")]
        public static async Task Open(SlotRef<Gate> slot, StepContext context, [Range(0.1f, 10.0f)] float seconds = 1.0f)
        {
            Gate gate = slot.Object;
            Transform transform = slot.Get<Transform>()!;
            Vector3 from = transform.LocalPosition;
            const int moves = 60;
            for (int i = 1; i <= moves; i++)
            {
                await context.Wait(seconds / moves);
                transform.LocalPosition = new Vector3(from.x, from.y + gate.Height * i / moves, from.z);
            }
            gate._isOpen = true;
            Debug.Log($"[Project] {slot.Actor!.Name} is open");
        }

        [Condition("Gate Is Open", Category = "Sample")]
        public bool IsOpen() => _isOpen;
    }
}
