// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // play.
    internal static class PlayCommands
    {
        private const int MaxSteps = 600;

        private static int _steps;

        public static void Register(CommandHost host)
        {
            _steps = 0;
            host.Add(new MCPTool("play",
                "Controls play mode. Everything that happens in play is undone by stop. Play and stop take effect after the current frame; project_info shows the state. While paused, step runs game frames of 1/60 s.",
                CommandKind.RunTool, MCPTool.Arguments(
                    ("action", "string", "play, pause, resume, step or stop."),
                    ("frames", "integer", "step: how many frames (default 1, up to 600), one per editor frame.")),
                Run) { Preview = Preview });
        }

        private static string Preview(MCPArguments arguments)
        {
            string action = arguments.Text("action") ?? string.Empty;
            PlayState wanted = action switch
            {
                "play" => PlayState.Edit,
                "pause" => PlayState.Playing,
                "resume" or "step" => PlayState.Paused,
                "stop" => PlayMode.IsActive ? PlayMode.State : PlayState.Playing,
                _ => throw new MCPException("Unknown action. Expected: play, pause, resume, step or stop."),
            };
            if (PlayMode.State != wanted)
                throw new MCPException($"{action} isn't possible now: the editor is in state {PlayMode.State}.");
            return action switch
            {
                "play" => "Start play mode.",
                "pause" => "Pause play mode.",
                "resume" => "Resume play mode.",
                "step" => $"Run {Frames(arguments)} game frame(s).",
                _ => "Stop play mode. Everything that happened in it is undone.",
            };
        }

        private static int Frames(MCPArguments arguments) => arguments.Range("frames", 1, 1, MaxSteps);

        private static JsonNode Run(MCPArguments arguments)
        {
            Preview(arguments);
            _steps = 0;
            switch (arguments.Text("action"))
            {
                case "play":
                    PlayMode.Play();
                    break;
                case "pause":
                    PlayMode.Pause();
                    break;
                case "resume":
                    PlayMode.Resume();
                    break;
                case "step":
                    _steps = Frames(arguments);
                    break;
                default:
                    PlayMode.Stop();
                    break;
            }
            return new JsonObject { ["requested"] = arguments.Text("action"), ["frames"] = PlayMode.Frames };
        }

        public static void Update()
        {
            if (_steps == 0)
                return;
            if (PlayMode.State != PlayState.Paused)
            {
                _steps = 0;
                return;
            }
            _steps--;
            PlayMode.Step();
        }
    }
}
