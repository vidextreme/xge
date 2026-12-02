// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    public enum AgentEventKind
    {
        // The program is ready: Session and, in Text, the model.
        Started,
        // Response text: a piece while it streams (Final false), or a whole block (Final true).
        Text,
        ToolUse,
        ToolResult,
        // The turn is over: IsError, Text (the final text or the error), Session, Cost.
        TurnEnded,
        Error,
        // The process ended: Code, and in Text the last lines it wrote to stderr.
        Exited,
    }

    public sealed class AgentEvent
    {
        public AgentEventKind Kind { get; init; }
        public string? Session { get; init; }
        public string? MessageId { get; init; }
        public int Block { get; init; }
        public string Text { get; init; } = string.Empty;
        public bool Final { get; init; }
        public string ToolId { get; init; } = string.Empty;
        public string ToolName { get; init; } = string.Empty;
        // Tool arguments as compact JSON.
        public string Input { get; init; } = string.Empty;
        public bool IsError { get; init; }
        public double Cost { get; init; }
        public int Code { get; init; }
    }

    // An agent program the prompt panel talks to. Events are queued by the agent and taken by Poll on the main thread.
    public interface IAgent : IDisposable
    {
        bool IsRunning { get; }
        // Throws when the program can't be started.
        void Start();
        void Send(string text);
        // Ends the turn now. The process stops; the conversation goes on in a new one that resumes the session.
        void Interrupt();
        void Stop();
        int Poll(List<AgentEvent> into);
    }

    // What to start: a program, its arguments and folder.
    public sealed class AgentLaunch
    {
        public string Program { get; init; } = string.Empty;
        public List<string> Arguments { get; init; } = new();
        public string WorkingDirectory { get; init; } = string.Empty;
    }

    // The program's arguments from the settings text: split like a command line, then {name} placeholders replaced, so a
    // value with spaces stays one argument.
    public static class AgentCommandLine
    {
        public const string DefaultArguments =
            "-p --input-format stream-json --output-format stream-json --verbose --include-partial-messages " +
            "--mcp-config {mcpConfig} --strict-mcp-config --allowedTools mcp__xge --tools \"\"";

        public const string DefaultResumeArguments = "--resume {session}";

        public const string DefaultPlanArguments = "--permission-mode plan";

        public static List<string> Split(string text)
        {
            List<string> result = new();
            StringBuilder current = new();
            bool quoted = false;
            bool started = false;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '"')
                {
                    quoted = !quoted;
                    started = true;
                }
                else if (c == '\\' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    current.Append('"');
                    started = true;
                    i++;
                }
                else if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (started)
                        result.Add(current.ToString());
                    current.Clear();
                    started = false;
                }
                else
                {
                    current.Append(c);
                    started = true;
                }
            }
            if (started)
                result.Add(current.ToString());
            return result;
        }

        // resume is added only when there is a session to resume, plan only while Plan First is on.
        public static List<string> Build(string arguments, string resume, IReadOnlyDictionary<string, string> values, string? plan = null)
        {
            List<string> result = Split(arguments);
            if (values.TryGetValue("session", out string? session) && !string.IsNullOrEmpty(session))
                result.AddRange(Split(resume));
            if (!string.IsNullOrWhiteSpace(plan))
                result.AddRange(Split(plan));
            for (int i = 0; i < result.Count; i++)
                foreach ((string name, string value) in values)
                    result[i] = result[i].Replace("{" + name + "}", value, StringComparison.Ordinal);
            return result;
        }

        // The line that sends a user message.
        public static string UserMessage(string text) => new JsonObject
        {
            ["type"] = "user",
            ["message"] = new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            },
        }.ToJsonString(JSONRPC.Compact);
    }

    // Turns the program's line-delimited JSON output into events. One instance per process: it remembers which messages
    // streamed their text, so their whole blocks aren't added twice.
    public sealed class StreamJSONParser
    {
        private readonly HashSet<string> _streamed = new(StringComparer.Ordinal);
        private string? _message;

        public void Parse(string line, List<AgentEvent> into)
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart()[0] != '{')
                return;
            JsonObject? root;
            try
            {
                root = JsonNode.Parse(line) as JsonObject;
            }
            catch (JsonException)
            {
                return;
            }
            if (root is null)
                return;
            string? session = JSONRPC.Text(root["session_id"]);
            switch (JSONRPC.Text(root["type"]))
            {
                case "system" when JSONRPC.Text(root["subtype"]) == "init":
                    into.Add(new AgentEvent { Kind = AgentEventKind.Started, Session = session, Text = JSONRPC.Text(root["model"]) ?? string.Empty });
                    if (root["mcp_servers"] is JsonArray servers)
                        foreach (JsonObject server in servers.OfType<JsonObject>())
                            if (JSONRPC.Text(server["status"]) is "failed" or "needs-auth")
                                into.Add(new AgentEvent { Kind = AgentEventKind.Error, Text = $"The agent couldn't connect to {JSONRPC.Text(server["name"])} ({JSONRPC.Text(server["status"])})." });
                    break;
                case "stream_event":
                    StreamEvent(root["event"] as JsonObject, into);
                    break;
                case "assistant":
                    Assistant(root["message"] as JsonObject, into);
                    break;
                case "user":
                    ToolResults(root["message"] as JsonObject, into);
                    break;
                case "result":
                    into.Add(new AgentEvent
                    {
                        Kind = AgentEventKind.TurnEnded,
                        Session = session,
                        IsError = root["is_error"] is JsonValue error && error.TryGetValue(out bool failed) && failed,
                        Text = JSONRPC.Text(root["result"]) ?? Errors(root["errors"]) ?? JSONRPC.Text(root["subtype"]) ?? string.Empty,
                        Cost = root["total_cost_usd"] is JsonValue cost && cost.TryGetValue(out double usd) ? usd : 0.0,
                    });
                    break;
            }
        }

        private void StreamEvent(JsonObject? e, List<AgentEvent> into)
        {
            switch (JSONRPC.Text(e?["type"]))
            {
                case "message_start":
                    _message = JSONRPC.Text(e!["message"]?["id"]);
                    break;
                case "content_block_delta" when e!["delta"] is JsonObject delta && JSONRPC.Text(delta["type"]) == "text_delta" && _message is not null:
                    _streamed.Add(_message);
                    into.Add(new AgentEvent
                    {
                        Kind = AgentEventKind.Text,
                        MessageId = _message,
                        Block = e["index"] is JsonValue index && index.TryGetValue(out int block) ? block : 0,
                        Text = JSONRPC.Text(delta["text"]) ?? string.Empty,
                    });
                    break;
            }
        }

        private void Assistant(JsonObject? message, List<AgentEvent> into)
        {
            if (message?["content"] is not JsonArray content)
                return;
            string id = JSONRPC.Text(message["id"]) ?? string.Empty;
            for (int i = 0; i < content.Count; i++)
            {
                if (content[i] is not JsonObject block)
                    continue;
                switch (JSONRPC.Text(block["type"]))
                {
                    case "text" when !_streamed.Contains(id):
                        into.Add(new AgentEvent { Kind = AgentEventKind.Text, MessageId = id, Block = i, Final = true, Text = JSONRPC.Text(block["text"]) ?? string.Empty });
                        break;
                    case "tool_use":
                        into.Add(new AgentEvent
                        {
                            Kind = AgentEventKind.ToolUse,
                            MessageId = id,
                            ToolId = JSONRPC.Text(block["id"]) ?? string.Empty,
                            ToolName = JSONRPC.Text(block["name"]) ?? string.Empty,
                            Input = block["input"]?.ToJsonString(JSONRPC.Compact) ?? string.Empty,
                        });
                        break;
                }
            }
        }

        private static void ToolResults(JsonObject? message, List<AgentEvent> into)
        {
            if (message?["content"] is not JsonArray content)
                return;
            foreach (JsonObject block in content.OfType<JsonObject>())
                if (JSONRPC.Text(block["type"]) == "tool_result")
                    into.Add(new AgentEvent
                    {
                        Kind = AgentEventKind.ToolResult,
                        ToolId = JSONRPC.Text(block["tool_use_id"]) ?? string.Empty,
                        Text = ResultText(block["content"]),
                        IsError = block["is_error"] is JsonValue error && error.TryGetValue(out bool failed) && failed,
                    });
        }

        private static string ResultText(JsonNode? content)
        {
            if (JSONRPC.Text(content) is string text)
                return text;
            if (content is not JsonArray parts)
                return string.Empty;
            return string.Join("\n", parts.OfType<JsonObject>().Select(p => JSONRPC.Text(p["type"]) switch
            {
                "text" => JSONRPC.Text(p["text"]) ?? string.Empty,
                "image" => "[image]",
                string other => $"[{other}]",
                null => string.Empty,
            }));
        }

        private static string? Errors(JsonNode? errors) =>
            errors is JsonArray list && list.Count > 0 ? string.Join("\n", list.Select(e => JSONRPC.Text(e) ?? e?.ToJsonString() ?? string.Empty)) : null;
    }

    // An agent program over stdin and stdout, one JSON object per line. Output is read on a background thread.
    public sealed class StdioAgent : IAgent
    {
        private const int ErrorLines = 12;

        private readonly AgentLaunch _launch;
        private readonly ConcurrentQueue<AgentEvent> _events = new();
        private readonly Queue<string> _errors = new();
        private Process? _process;
        private StreamWriter? _input;

        public StdioAgent(AgentLaunch launch) => _launch = launch;

        public bool IsRunning => _process is { HasExited: false };

        public void Start()
        {
            string program = _launch.Program;
            bool script = Path.GetExtension(program).ToLowerInvariant() is ".cmd" or ".bat";
            ProcessStartInfo info = new()
            {
                FileName = script ? Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe" : program,
                WorkingDirectory = _launch.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            if (script)
            {
                info.ArgumentList.Add("/c");
                info.ArgumentList.Add(program);
            }
            foreach (string argument in _launch.Arguments)
                info.ArgumentList.Add(argument);
            Process process = Process.Start(info) ?? throw new InvalidOperationException($"{program} didn't start.");
            _process = process;
            _input = process.StandardInput;
            _input.AutoFlush = true;
            StreamReader output = process.StandardOutput;
            StreamReader error = process.StandardError;
            Task.Run(() => ReadOutput(process, output));
            Task.Run(() => ReadErrors(error));
        }

        public void Send(string text)
        {
            if (_input is null || !IsRunning)
                throw new InvalidOperationException("The agent isn't running.");
            _input.WriteLine(AgentCommandLine.UserMessage(text));
        }

        public void Interrupt() => Stop();

        public void Stop()
        {
            Process? process = _process;
            if (process is null)
                return;
            try
            {
                _input?.Close();
            }
            catch (IOException)
            {
            }
            try
            {
                if (!process.HasExited)
                    process.Kill(true);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
            }
            _input = null;
        }

        public int Poll(List<AgentEvent> into)
        {
            int count = 0;
            while (_events.TryDequeue(out AgentEvent? e))
            {
                into.Add(e);
                count++;
            }
            return count;
        }

        public void Dispose()
        {
            Stop();
            _process?.Dispose();
            _process = null;
        }

        private void ReadOutput(Process process, StreamReader output)
        {
            StreamJSONParser parser = new();
            List<AgentEvent> parsed = new();
            try
            {
                while (output.ReadLine() is string line)
                {
                    parser.Parse(line, parsed);
                    foreach (AgentEvent e in parsed)
                        _events.Enqueue(e);
                    parsed.Clear();
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
            int code = -1;
            try
            {
                process.WaitForExit();
                code = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
            }
            string errors;
            lock (_errors)
                errors = string.Join("\n", _errors);
            _events.Enqueue(new AgentEvent { Kind = AgentEventKind.Exited, Code = code, Text = errors });
        }

        private void ReadErrors(StreamReader error)
        {
            try
            {
                while (error.ReadLine() is string line)
                    lock (_errors)
                    {
                        _errors.Enqueue(line.Length > 400 ? line[..400] : line);
                        while (_errors.Count > ErrorLines)
                            _errors.Dequeue();
                    }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
            }
        }
    }

    // Plays recorded output lines instead of a program, for checking the panel: each Send plays the lines up to and
    // including the next result line, one every Interval. Lines starting with # are skipped.
    public sealed class ReplayAgent : IAgent
    {
        private readonly List<string> _lines;
        private readonly StreamJSONParser _parser = new();
        private readonly Func<long> _clock;
        private int _next;
        private int _end;
        private long _due;
        private bool _running;
        private bool _stopped;
        private bool _exited;

        public ReplayAgent(IEnumerable<string> lines, Func<long>? clock = null)
        {
            _lines = lines.Where(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith('#')).ToList();
            _clock = clock ?? (() => Environment.TickCount64);
        }

        public long Interval { get; set; } = 60;
        public bool IsRunning => _running;
        // Playing pauses after a line that gave an event HoldOn accepts, until Held is cleared.
        public Func<AgentEvent, bool>? HoldOn { get; set; }
        public bool Held { get; set; }

        public void Start() => _running = true;

        public void Send(string text)
        {
            if (!_running)
                throw new InvalidOperationException("The agent isn't running.");
            _end = _next;
            while (_end < _lines.Count && !_lines[_end++].Contains("\"type\":\"result\"", StringComparison.Ordinal))
            {
            }
            _due = _clock();
        }

        public void Interrupt() => Stop();

        public void Stop()
        {
            if (!_running)
                return;
            _running = false;
            _stopped = true;
            _next = _end;
        }

        public int Poll(List<AgentEvent> into)
        {
            int before = into.Count;
            if (!_running)
            {
                if (_stopped && !_exited)
                {
                    _exited = true;
                    into.Add(new AgentEvent { Kind = AgentEventKind.Exited, Code = 0 });
                }
                return into.Count - before;
            }
            if (Held)
            {
                _due = _clock();
                return 0;
            }
            while (_next < _end && _clock() >= _due)
            {
                int first = into.Count;
                _parser.Parse(_lines[_next++], into);
                _due += Interval;
                if (HoldOn is { } hold && into.Skip(first).Any(hold))
                {
                    Held = true;
                    break;
                }
            }
            return into.Count - before;
        }

        public void Dispose() => Stop();
    }
}
