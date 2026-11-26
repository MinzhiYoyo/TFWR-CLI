using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using BepInEx.Logging;
using TFWR.Cli.GameRunTime.Core.Http;

namespace TFWR.Cli.GameRunTime
{
    public sealed class BridgeServer : IDisposable
    {
        public const int FirstPort = 8787;
        public const int LastPort = 8797;
        public const int MaxBodyBytes = 2 * 1024 * 1024;

        private readonly ManualLogSource _log;
        private readonly Func<string> _tokenProvider;
        private readonly Router _router;

        private HttpListener _listener;
        private Thread _thread;
        private volatile bool _running;

        public BridgeServer(ManualLogSource log, Func<string> tokenProvider, Router router)
        {
            if (log == null)
            {
                throw new ArgumentNullException("log");
            }

            if (tokenProvider == null)
            {
                throw new ArgumentNullException("tokenProvider");
            }

            if (router == null)
            {
                throw new ArgumentNullException("router");
            }

            _log = log;
            _tokenProvider = tokenProvider;
            _router = router;
        }

        public int Port { get; private set; }

        public bool IsRunning
        {
            get { return _running; }
        }

        public bool Start()
        {
            if (_running)
            {
                return true;
            }

            for (var port = FirstPort; port <= LastPort; port++)
            {
                var listener = new HttpListener();
                listener.Prefixes.Add("http://127.0.0.1:" + port + "/");

                try
                {
                    listener.Start();
                    _listener = listener;
                    Port = port;
                    _running = true;
                    _thread = new Thread(AcceptLoop)
                    {
                        IsBackground = true,
                        Name = "TFWR CLI GameRunTime HTTP"
                    };
                    _thread.Start();
                    _log.LogInfo("HTTP bridge listening on http://127.0.0.1:" + port + "/");
                    return true;
                }
                catch (Exception exception)
                {
                    _log.LogWarning("Port " + port + " is unavailable: " + exception.Message);
                    try
                    {
                        listener.Close();
                    }
                    catch
                    {
                        // Ignore cleanup errors while probing ports.
                    }
                }
            }

            return false;
        }

        public void Stop()
        {
            _running = false;

            try
            {
                if (_listener != null)
                {
                    _listener.Stop();
                }
            }
            catch
            {
                // The listener may already be closed.
            }

            var thread = _thread;
            if (thread != null)
            {
                try
                {
                    thread.Join(2000);
                }
                catch
                {
                    // Best effort during shutdown.
                }
            }

            try
            {
                if (_listener != null)
                {
                    _listener.Close();
                }
            }
            catch
            {
                // Best effort during shutdown.
            }

            _thread = null;
            _listener = null;
            Port = 0;
        }

        public void Dispose()
        {
            Stop();
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                HttpListenerContext context;
                try
                {
                    context = _listener.GetContext();
                }
                catch (HttpListenerException)
                {
                    if (!_running)
                    {
                        return;
                    }

                    continue;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (InvalidOperationException)
                {
                    return;
                }

                try
                {
                    Handle(context);
                }
                catch (Exception exception)
                {
                    _log.LogError("Unhandled HTTP bridge error: " + exception);
                    TrySend(
                        context,
                        HttpStatus.InternalServerError,
                        Envelope.Fail("internal_error", "Unhandled bridge error."),
                        null);
                }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            var request = context.Request;

            if (!IsAuthorized(request))
            {
                Send(
                    context,
                    HttpStatus.Ok,
                    Envelope.Fail("unauthorized", "Missing or invalid X-TFWR-Token."));
                return;
            }

            BodyResult body;
            try
            {
                body = ReadBody(request);
            }
            catch (Exception exception)
            {
                _log.LogWarning("Could not read request body: " + exception.Message);
                Send(context, HttpStatus.BadRequest, Envelope.Fail("invalid_argument", "Could not read the request body."));
                return;
            }

            if (body.TooLarge)
            {
                Send(
                    context,
                    HttpStatus.PayloadTooLarge,
                    Envelope.Fail("payload_too_large", "The request body exceeds 2 MB."));
                return;
            }

            var match = _router.Match(request.HttpMethod, request.Url == null ? request.RawUrl : request.Url.AbsolutePath);
            if (match.Kind == RouteMatchKind.NotFound)
            {
                Send(context, HttpStatus.NotFound, Envelope.Fail("not_found", "Unknown route."));
                return;
            }

            if (match.Kind == RouteMatchKind.MethodNotAllowed)
            {
                var headers = new Dictionary<string, string>
                {
                    { "Allow", string.Join(", ", match.AllowedMethods) }
                };
                Send(
                    context,
                    HttpStatus.MethodNotAllowed,
                    Envelope.Fail("method_not_allowed", "Method not allowed for this route."),
                    headers);
                return;
            }

            var path = request.Url == null ? request.RawUrl : request.Url.AbsolutePath;
            var query = request.Url == null ? string.Empty : request.Url.Query.TrimStart('?');
            var routeRequest = new RouteRequest(request.HttpMethod, path, query, body.Text, match.PathParameters);
            var response = match.Handler(routeRequest);
            if (response.BodyBytes != null)
            {
                SendBytes(context, response.StatusCode, response.BodyBytes, response.ContentType, response.Headers);
            }
            else
            {
                Send(context, response.StatusCode, response.Json, response.Headers);
            }
        }

        private bool IsAuthorized(HttpListenerRequest request)
        {
            var path = request.Url == null ? request.RawUrl : request.Url.AbsolutePath;
            if (IsPingPath(path))
            {
                return true;
            }

            var expected = _tokenProvider();
            if (string.IsNullOrEmpty(expected))
            {
                return true;
            }

            var actual = request.Headers["X-TFWR-Token"];
            return string.Equals(actual, expected, StringComparison.Ordinal);
        }

        private static bool IsPingPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return false;
            }

            var normalized = path;
            while (normalized.Length > 1 && normalized[normalized.Length - 1] == '/')
            {
                normalized = normalized.Substring(0, normalized.Length - 1);
            }

            return string.Equals(normalized, "/ping", StringComparison.Ordinal);
        }

        private static BodyResult ReadBody(HttpListenerRequest request)
        {
            if (request.ContentLength64 > MaxBodyBytes)
            {
                return BodyResult.TooLargeResult();
            }

            using (var memory = new MemoryStream())
            {
                var buffer = new byte[8192];
                var total = 0;
                int read;
                while ((read = request.InputStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaxBodyBytes)
                    {
                        return BodyResult.TooLargeResult();
                    }

                    memory.Write(buffer, 0, read);
                }

                return BodyResult.FromText(Encoding.UTF8.GetString(memory.ToArray()));
            }
        }

        private void SendBytes(
            HttpListenerContext context,
            int statusCode,
            byte[] body,
            string contentType,
            IDictionary<string, string> headers = null)
        {
            var response = context.Response;
            try
            {
                response.StatusCode = statusCode;
                response.ContentType = string.IsNullOrEmpty(contentType)
                    ? "application/octet-stream"
                    : contentType;
                response.Headers["Cache-Control"] = "no-store";
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        response.Headers[header.Key] = header.Value;
                    }
                }

                var bytes = body ?? new byte[0];
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.OutputStream.Flush();
            }
            catch (Exception exception)
            {
                _log.LogDebug("Could not write HTTP binary response: " + exception.Message);
            }
            finally
            {
                CloseResponse(response);
            }
        }

        private void Send(
            HttpListenerContext context,
            int statusCode,
            string json,
            IDictionary<string, string> headers = null)
        {
            var response = context.Response;
            try
            {
                response.StatusCode = statusCode;
                response.ContentType = "application/json; charset=utf-8";
                response.ContentEncoding = new UTF8Encoding(false);
                response.Headers["Cache-Control"] = "no-store";
                if (headers != null)
                {
                    foreach (var header in headers)
                    {
                        response.Headers[header.Key] = header.Value;
                    }
                }

                var bytes = Encoding.UTF8.GetBytes(json ?? "{}");
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.OutputStream.Flush();
            }
            catch (Exception exception)
            {
                _log.LogDebug("Could not write HTTP response: " + exception.Message);
            }
            finally
            {
                CloseResponse(response);
            }
        }

        private static void CloseResponse(HttpListenerResponse response)
        {
            try
            {
                response.OutputStream.Close();
            }
            catch
            {
                // The client may have disconnected.
            }

            try
            {
                response.Close();
            }
            catch
            {
                // The client may have disconnected.
            }
        }
        private void TrySend(HttpListenerContext context, int statusCode, string json, IDictionary<string, string> headers)
        {
            try
            {
                Send(context, statusCode, json, headers);
            }
            catch
            {
                // Nothing else can be done for this connection.
            }
        }

        private sealed class BodyResult
        {
            private BodyResult(string text, bool tooLarge)
            {
                Text = text;
                TooLarge = tooLarge;
            }

            public string Text { get; private set; }

            public bool TooLarge { get; private set; }

            public static BodyResult FromText(string text)
            {
                return new BodyResult(text, false);
            }

            public static BodyResult TooLargeResult()
            {
                return new BodyResult(string.Empty, true);
            }
        }
    }
}
