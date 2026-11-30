// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    // MCP over HTTP on the loopback interface: POST /mcp with one message, answered with plain JSON. No sessions and no
    // event streams.
    public sealed class HTTPTransport : IDisposable
    {
        public const int MaxRequest = 1024 * 1024;
        public const int MaxConcurrent = 128;

        private readonly MCPServer _server;
        private readonly MCPConnections _connections;
        private readonly Action<string> _log;
        private readonly HttpListener _listener = new();
        private int _active;
        private volatile bool _closed;

        public HTTPTransport(MCPServer server, MCPConnections connections, int port, Action<string> log)
        {
            _server = server;
            _connections = connections;
            _log = log;
            Port = port;
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/mcp/");
        }

        public int Port { get; }

        // Throws HttpListenerException when the port is taken.
        public void Start()
        {
            _listener.Start();
            _ = Task.Run(Accept);
        }

        // Requests already being answered get up to grace to finish sending.
        public void Stop(TimeSpan grace)
        {
            DateTime end = DateTime.UtcNow + grace;
            while (Volatile.Read(ref _active) > 0 && DateTime.UtcNow < end)
                Thread.Sleep(5);
            Dispose();
        }

        public void Dispose()
        {
            if (_closed)
                return;
            _closed = true;
            _listener.Close();
        }

        private async Task Accept()
        {
            while (!_closed)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    if (!_closed)
                        _log($"The listener stopped: {e.Message}");
                    return;
                }
                _ = Task.Run(() => Serve(context));
            }
        }

        private async Task Serve(HttpListenerContext context)
        {
            Interlocked.Increment(ref _active);
            try
            {
                if (_active > MaxConcurrent)
                    await Send(context, 503, null).ConfigureAwait(false);
                else
                    await Answer(context).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException or InvalidOperationException)
            {
            }
            catch (Exception e)
            {
                _log($"A request failed: {e}");
            }
            finally
            {
                try
                {
                    context.Response.Close();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                }
                Interlocked.Decrement(ref _active);
            }
        }

        private async Task Answer(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            if (request.Headers["Origin"] is string origin && !IsOwn(origin) || !IsOwn("http://" + request.UserHostName))
            {
                await Send(context, 403, null).ConfigureAwait(false);
                return;
            }
            if (request.Url?.AbsolutePath.TrimEnd('/') != "/mcp")
            {
                await Send(context, 404, null).ConfigureAwait(false);
                return;
            }
            const string scheme = "Bearer ";
            string header = request.Headers["Authorization"] ?? string.Empty;
            MCPCaller? caller = header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ? _connections.Find(header[scheme.Length..].Trim()) : null;
            if (caller is not { Accepted: true })
            {
                await Send(context, 401, null).ConfigureAwait(false);
                return;
            }
            if (request.HttpMethod != "POST")
            {
                context.Response.AddHeader("Allow", "POST");
                await Send(context, 405, null).ConfigureAwait(false);
                return;
            }
            if (request.Headers["MCP-Protocol-Version"] is string version && !MCPServer.Versions.Contains(version))
            {
                await Send(context, 400, JSONRPC.Error(null, JSONRPC.InvalidRequest, $"Unsupported protocol version {version}.")).ConfigureAwait(false);
                return;
            }
            if (request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) != true)
            {
                await Send(context, 415, null).ConfigureAwait(false);
                return;
            }
            string? body = await Read(request).ConfigureAwait(false);
            if (body is null)
            {
                await Send(context, 413, null).ConfigureAwait(false);
                return;
            }
            caller.LastCall = DateTime.UtcNow;
            JsonObject? response = await _server.Handle(caller, body).ConfigureAwait(false);
            int status = response is null ? 202 : response["error"] is JsonObject error && IsMalformed(error) ? 400 : 200;
            await Send(context, status, response).ConfigureAwait(false);
        }

        private bool IsOwn(string origin) =>
            string.Equals(origin, $"http://127.0.0.1:{Port}", StringComparison.OrdinalIgnoreCase);

        private static bool IsMalformed(JsonObject error) =>
            error["code"]!.GetValue<int>() is JSONRPC.ParseError or JSONRPC.InvalidRequest;

        private static async Task<string?> Read(HttpListenerRequest request)
        {
            if (request.ContentLength64 > MaxRequest)
                return null;
            using MemoryStream body = new();
            byte[] buffer = new byte[16384];
            int read;
            while ((read = await request.InputStream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            {
                if (body.Length + read > MaxRequest)
                    return null;
                body.Write(buffer, 0, read);
            }
            return Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length);
        }

        private static async Task Send(HttpListenerContext context, int status, JsonObject? body)
        {
            context.Response.StatusCode = status;
            context.Response.AddHeader("Cache-Control", "no-store");
            if (body is null)
            {
                context.Response.ContentLength64 = 0;
                return;
            }
            byte[] bytes = Encoding.UTF8.GetBytes(body.ToJsonString(JSONRPC.Compact));
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            await context.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        }
    }
}
