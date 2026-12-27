// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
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
                "Controls play mode. Everything that happens in play is undone by stop. Play and stop take effect after the current frame; project_info shows the state. While paused, step runs game frames of 1/60 s. timeScale makes the game slower or faster until stop.",
                CommandKind.RunTool, MCPTool.Arguments(
                    ("action", "string", "play, pause, resume, step or stop."),
                    ("frames", "integer", "step: how many frames (default 1, up to 600), one per editor frame."),
                    ("timeScale", "number", "Time.Scale: 1 is normal, 0.25 slow motion, 0 stands still. With play, or alone while the game runs.")),
                Run) { Preview = Preview });
        }

        private static string Preview(MCPArguments arguments)
        {
            float? scale = Scale(arguments);
            string action = arguments.Text("action") ?? string.Empty;
            if (action.Length == 0 && scale is not null)
                return PlayMode.IsActive ? $"Set Time.Scale to {scale}." : throw new MCPException("timeScale needs a running game. Give it with play.");
            if (action == "stop" && scale is not null)
                throw new MCPException("stop sets Time.Scale back to 1 itself.");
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
                "play" => scale is null ? "Start play mode." : $"Start play mode with Time.Scale {scale}.",
                "pause" => "Pause play mode.",
                "resume" => "Resume play mode.",
                "step" => $"Run {Frames(arguments)} game frame(s).",
                _ => "Stop play mode. Everything that happened in it is undone.",
            };
        }

        private static float? Scale(MCPArguments arguments)
        {
            if (arguments.Node("timeScale") is not { } node)
                return null;
            double scale = SceneEditCommands.Finite(node, "timeScale");
            return scale is >= 0.0 and <= 100.0 ? (float)scale : throw new MCPException("timeScale is 0 to 100.");
        }

        private static int Frames(MCPArguments arguments) => arguments.Range("frames", 1, 1, MaxSteps);

        private static JsonNode Run(MCPArguments arguments)
        {
            Preview(arguments);
            if (Scale(arguments) is float scale)
                Time.Scale = scale;
            if (arguments.Text("action") is null)
                return new JsonObject { ["timeScale"] = Scale(arguments), ["frames"] = PlayMode.Frames };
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
