// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Microsoft.CSharp.RuntimeBinder;

namespace xgEditor.CoreCLR
{
    // Attaches a running Visual Studio to a process through its automation objects, which every instance lists in
    // Windows' running object table as "!VisualStudio.DTE.<version>:<process id>". Safe to call on any thread.
    public static partial class VisualStudioDebugger
    {
        private const string MonikerPrefix = "!VisualStudio.DTE.";
        // The debug engine "Managed (.NET Core, .NET 5+)".
        private const string CoreEngine = "{2E36F1D4-B23C-435D-AB41-18E608940038}";
        private const int CallRejected = unchecked((int)0x80010001);
        private const int RetryLater = unchecked((int)0x8001010A);
        private const int RetryMilliseconds = 250;

        public enum Outcome
        {
            Attached,
            NotOpen,
            Failed,
        }

        // Attaches the instance that has the solution open. Visual Studio refuses calls while it is busy, so those are
        // repeated until the timeout or a cancel.
        public static Outcome Attach(string solution, int processId, TimeSpan timeout, CancellationToken cancel, out string error)
        {
            error = string.Empty;
            if (!OperatingSystem.IsWindows())
                return Outcome.NotOpen;
            Stopwatch clock = Stopwatch.StartNew();
            while (true)
            {
                bool busy = false;
                try
                {
                    if (Find(solution, ref busy) is { } studio)
                    {
                        if (AttachTo(studio, processId))
                            return Outcome.Attached;
                        error = $"it doesn't list process {processId}";
                    }
                    else if (!busy)
                    {
                        return Outcome.NotOpen;
                    }
                    else
                    {
                        error = "it is busy";
                    }
                }
                catch (COMException e) when (e.HResult is CallRejected or RetryLater)
                {
                    error = "it is busy";
                }
                catch (Exception e) when (e is COMException or RuntimeBinderException or InvalidCastException or ArgumentException)
                {
                    error = e.Message.Trim();
                    return Outcome.Failed;
                }
                if (clock.Elapsed >= timeout || cancel.WaitHandle.WaitOne(RetryMilliseconds))
                    return Outcome.Failed;
            }
        }

        // EnvDTE80.Process2: late binding only finds the older interface, which can't choose the debug engine.
        [ComImport, Guid("95AC1923-6EAA-427C-B43E-6274A8CA6C95"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
        private interface IProcess2
        {
            [DispId(1001)]
            void Attach2(object engines);
        }

        private static bool AttachTo(dynamic studio, int processId)
        {
            foreach (dynamic process in studio.Debugger.LocalProcesses)
            {
                if ((int)process.ProcessID != processId)
                    continue;
                ((IProcess2)(object)process).Attach2(CoreEngine);
                return true;
            }
            return false;
        }

        [SupportedOSPlatform("windows")]
        private static object? Find(string solution, ref bool busy)
        {
            if (GetRunningObjectTable(0, out nint tablePointer) != 0)
                return null;
            IRunningObjectTable table = Take<IRunningObjectTable>(tablePointer);
            if (CreateBindCtx(0, out nint contextPointer) != 0)
                return null;
            IBindCtx context = Take<IBindCtx>(contextPointer);
            table.EnumRunning(out IEnumMoniker monikers);
            IMoniker[] next = new IMoniker[1];
            while (monikers.Next(1, next, 0) == 0)
            {
                next[0].GetDisplayName(context, null, out string name);
                if (!name.StartsWith(MonikerPrefix, StringComparison.Ordinal) || table.GetObject(next[0], out object studio) != 0)
                    continue;
                try
                {
                    string open = ((dynamic)studio).Solution.FullName;
                    if (open.Length > 0 && string.Equals(Path.GetFullPath(open), Path.GetFullPath(solution), StringComparison.OrdinalIgnoreCase))
                        return studio;
                }
                catch (COMException e) when (e.HResult is CallRejected or RetryLater)
                {
                    busy = true;
                }
                catch (Exception e) when (e is COMException or RuntimeBinderException)
                {
                }
            }
            return null;
        }

        [SupportedOSPlatform("windows")]
        private static T Take<T>(nint pointer)
        {
            try
            {
                return (T)Marshal.GetObjectForIUnknown(pointer);
            }
            finally
            {
                Marshal.Release(pointer);
            }
        }

        [LibraryImport("ole32.dll")]
        private static partial int GetRunningObjectTable(uint reserved, out nint table);

        [LibraryImport("ole32.dll")]
        private static partial int CreateBindCtx(uint reserved, out nint context);
    }
}
