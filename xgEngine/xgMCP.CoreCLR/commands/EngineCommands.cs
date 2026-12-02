// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using xg;
using xg.mcp;

namespace xgMCP.CoreCLR
{
    // engine_status and hsm_get.
    internal static unsafe partial class EngineCommands
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct ModuleInfo
        {
            public byte* Id;
            public byte* Group;
            public byte* Parent;
            public uint ModuleID;
            public byte Paused;
            public byte Valid;
        }

        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("engine_status",
                "Engine version, renderer, frame time, actors, draws and job workers.",
                CommandKind.Read, MCPTool.Arguments(), _ => Status()));
            host.Add(new MCPTool("hsm_get",
                "The script module tree (HSM): every module with its parent, group and paused state.",
                CommandKind.Read, MCPTool.Arguments(), _ => Modules()));
        }

        private static JsonNode Status()
        {
            int draws = MeshRenderer.DrawCount(out int materialDraws);
            return new JsonObject
            {
                ["version"] = ScriptRuntime.EngineVersion,
                ["renderer"] = Marshal.PtrToStringUTF8((nint)XG_MCPGetRenderer(Commands.Engine)) is { Length: > 0 } renderer ? renderer : "none",
                ["frames"] = Commands.Frames,
                ["frameMilliseconds"] = Math.Round(Commands.FrameTime * 1000.0, 2),
                ["framesPerSecond"] = Commands.FrameTime > 0.0f ? Math.Round(1.0 / Commands.FrameTime, 1) : 0.0,
                ["actors"] = CountActors(),
                ["meshDraws"] = draws,
                ["materialDraws"] = materialDraws,
                ["jobWorkers"] = Jobs.WorkerCount,
                ["actorUpdatesPaused"] = ScriptRuntime.ActorUpdatesPaused,
                ["payloadMode"] = ScriptRuntime.PayloadMode.ToString(),
            };
        }

        private static int CountActors()
        {
            List<ActorID> pending = new();
            List<ActorID> children = new();
            ActorTree.GetRoots(pending);
            int count = 0;
            while (pending.Count > 0)
            {
                ActorID actor = pending[^1];
                pending.RemoveAt(pending.Count - 1);
                count++;
                children.Clear();
                ActorTree.GetChildren(actor, children);
                pending.AddRange(children);
            }
            return count;
        }

        private static JsonNode Modules() => new JsonObject { ["modules"] = new JsonArray(Visited().ToArray()) };

        internal static List<ModuleRow> Rows() => Visited().Select(m => new ModuleRow((string)m["id"]!, (uint)m["moduleId"]!, (string?)m["parent"],
            (string?)m["group"], (bool)m["paused"]!)).ToList();

        private static List<JsonNode> Visited()
        {
            List<JsonNode> modules = new();
            GCHandle handle = GCHandle.Alloc(modules);
            try
            {
                XG_MCPVisitModules(Commands.Engine, Commands.ModuleID, &Visit, GCHandle.ToIntPtr(handle));
            }
            finally
            {
                handle.Free();
            }
            return modules;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void Visit(ModuleInfo* info, nint user)
        {
            if (GCHandle.FromIntPtr(user).Target is not List<JsonNode> modules)
                return;
            modules.Add(new JsonObject
            {
                ["id"] = Marshal.PtrToStringUTF8((nint)info->Id),
                ["moduleId"] = info->ModuleID,
                ["parent"] = Marshal.PtrToStringUTF8((nint)info->Parent),
                ["group"] = Marshal.PtrToStringUTF8((nint)info->Group),
                ["paused"] = info->Paused != 0,
                ["valid"] = info->Valid != 0,
            });
        }

        [LibraryImport("xgMCP.Native")]
        private static partial byte* XG_MCPGetRenderer(nint engine);

        [LibraryImport("xgMCP.Native")]
        private static partial void XG_MCPVisitModules(nint engine, uint sourceID, delegate* unmanaged[Cdecl]<ModuleInfo*, nint, void> visit, nint user);
    }
}
