// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace xgEditor.CoreCLR
{
    // How much of the processor the editor uses: every thread together against the main thread alone, from the time the
    // system says they ran. Main thread only.
    internal sealed partial class CpuUse
    {
        private const double SampleMilliseconds = 250.0;
        // The system counts in steps of about 16 ms, so the use is taken over a whole second.
        private const int SamplesKept = 5;
        private const double Full = 0.9;
        private const double Half = 0.5;

        private readonly record struct Sample(long At, double Process, double Thread);

        private readonly Queue<Sample> _samples = new();

        public static int Threads => Environment.ProcessorCount;

        public bool Known { get; private set; }
        // Of all threads the processor has, 0..1.
        public double All { get; private set; }
        // Of one thread, 0..1.
        public double Main { get; private set; }
        // The main thread has no room left while the others do.
        public bool MainIsLimit => Known && Main >= Full && All < Half;

        public string Meaning => MainIsLimit ? "The main thread is full while the others have room: Parallel groups would help"
            : All >= 0.8 ? "Most of the processor is in use"
            : Main < Full && All < Half ? "The processor has room. If the frame rate is low, look at the GPU frame"
            : "The work is shared between the threads";

        public void Update()
        {
            long now = Stopwatch.GetTimestamp();
            if (_samples.Count > 0 && Stopwatch.GetElapsedTime(_samples.Last().At, now).TotalMilliseconds < SampleMilliseconds)
                return;
            if (!Native.GetCpuTimes(out double process, out double thread))
                return;
            _samples.Enqueue(new Sample(now, process, thread));
            while (_samples.Count > SamplesKept)
                _samples.Dequeue();
            Sample first = _samples.Peek();
            double passed = Stopwatch.GetElapsedTime(first.At, now).TotalMilliseconds;
            Known = _samples.Count > 2;
            if (!Known)
                return;
            All = Math.Clamp((process - first.Process) / (passed * Threads), 0.0, 1.0);
            Main = Math.Clamp((thread - first.Thread) / passed, 0.0, 1.0);
        }

        private static partial class Native
        {
            [LibraryImport("xgEditorKernel", EntryPoint = "XG_EditorGetCpuTimes")]
            [return: MarshalAs(UnmanagedType.U1)]
            public static partial bool GetCpuTimes(out double processMs, out double threadMs);
        }
    }
}
