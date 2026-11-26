using System;
using System.Collections.Generic;

namespace TFWR.Cli.GameRunTime.Core.Http
{
    public enum RouteMatchKind
    {
        NotFound,
        MethodNotAllowed,
        Found
    }

    public sealed class RouteRequest
    {
        private Dictionary<string, string> _query;

        public RouteRequest(string method, string path, string queryString, string body)
            : this(method, path, queryString, body, null)
        {
        }

        public RouteRequest(
            string method,
            string path,
            string queryString,
            string body,
            IEnumerable<KeyValuePair<string, string>> pathParameters)
        {
            Method = (method ?? string.Empty).ToUpperInvariant();
            Path = path ?? "/";
            QueryString = queryString ?? string.Empty;
            Body = body ?? string.Empty;
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            if (pathParameters != null)
            {
                foreach (var pair in pathParameters)
                {
                    parameters[pair.Key] = pair.Value;
                }
            }

            PathParameters = parameters;
        }

        public string Method { get; private set; }

        public string Path { get; private set; }

        public string QueryString { get; private set; }

        public string Body { get; private set; }

        public IReadOnlyDictionary<string, string> PathParameters { get; private set; }

        public IReadOnlyDictionary<string, string> Query
        {
            get
            {
                if (_query == null)
                {
                    _query = ParseQuery(QueryString);
                }

                return _query;
            }
        }

        private static Dictionary<string, string> ParseQuery(string queryString)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(queryString))
            {
                return result;
            }

            var parts = queryString.Split('&');
            foreach (var part in parts)
            {
                if (part.Length == 0)
                {
                    continue;
                }

                var separator = part.IndexOf('=');
                var key = separator < 0 ? part : part.Substring(0, separator);
                var value = separator < 0 ? string.Empty : part.Substring(separator + 1);
                key = Decode(key);
                value = Decode(value);
                if (key.Length == 0)
                {
                    continue;
                }

                result[key] = value;
            }

            return result;
        }

        private static string Decode(string value)
        {
            return Uri.UnescapeDataString(value.Replace("+", " "));
        }
    }

    public sealed class ApiResponse
    {
        public ApiResponse(int statusCode, string json)
            : this(statusCode, json, null)
        {
        }

        public ApiResponse(int statusCode, string json, IDictionary<string, string> headers)
        {
            StatusCode = statusCode;
            Json = json ?? "{}";
            Headers = headers ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public ApiResponse(int statusCode, byte[] bodyBytes, string contentType)
        {
            StatusCode = statusCode;
            Json = "{}";
            BodyBytes = bodyBytes ?? new byte[0];
            ContentType = string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType;
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public int StatusCode { get; private set; }

        public string Json { get; private set; }

        public byte[] BodyBytes { get; private set; }

        public string ContentType { get; private set; }

        public IDictionary<string, string> Headers { get; private set; }
    }

    public sealed class RouteMatch
    {
        private RouteMatch(RouteMatchKind kind)
        {
            Kind = kind;
            AllowedMethods = new List<string>();
            PathParameters = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        public RouteMatchKind Kind { get; private set; }

        public Func<RouteRequest, ApiResponse> Handler { get; private set; }

        public IReadOnlyList<string> AllowedMethods { get; private set; }

        public IReadOnlyDictionary<string, string> PathParameters { get; private set; }

        public static RouteMatch Found(Func<RouteRequest, ApiResponse> handler)
        {
            return Found(handler, null);
        }

        public static RouteMatch Found(
            Func<RouteRequest, ApiResponse> handler,
            IDictionary<string, string> pathParameters)
        {
            var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            if (pathParameters != null)
            {
                foreach (var pair in pathParameters)
                {
                    parameters[pair.Key] = pair.Value;
                }
            }

            return new RouteMatch(RouteMatchKind.Found)
            {
                Handler = handler,
                PathParameters = parameters
            };
        }

        public static RouteMatch NotFound()
        {
            return new RouteMatch(RouteMatchKind.NotFound);
        }

        public static RouteMatch MethodNotAllowed(List<string> allowedMethods)
        {
            return new RouteMatch(RouteMatchKind.MethodNotAllowed) { AllowedMethods = allowedMethods };
        }
    }

    public sealed class Router
    {
        private readonly List<Route> _routes = new List<Route>();

        public Router Add(string method, string path, Func<RouteRequest, ApiResponse> handler)
        {
            return AddRoute(method, path, false, handler);
        }

        /// <summary>
        /// Adds a path template such as /jobs/{id}/output. Values are exposed
        /// through RouteRequest.PathParameters; exact routes always win.
        /// </summary>
        public Router AddPattern(string method, string path, Func<RouteRequest, ApiResponse> handler)
        {
            return AddRoute(method, path, true, handler);
        }

        private Router AddRoute(string method, string path, bool pattern, Func<RouteRequest, ApiResponse> handler)
        {
            if (string.IsNullOrEmpty(method))
            {
                throw new ArgumentException("method is required", "method");
            }

            if (string.IsNullOrEmpty(path))
            {
                throw new ArgumentException("path is required", "path");
            }

            if (handler == null)
            {
                throw new ArgumentNullException("handler");
            }

            _routes.Add(new Route(method.ToUpperInvariant(), NormalizePath(path), handler, pattern));
            return this;
        }

        public RouteMatch Match(string method, string rawUrl)
        {
            var normalizedMethod = (method ?? string.Empty).ToUpperInvariant();
            var path = ExtractPath(rawUrl);
            var allowed = new List<string>();

            // Exact routes take precedence so a template such as /jobs/{id}
            // never shadows /jobs.
            foreach (var route in _routes)
            {
                if (route.IsPattern || !string.Equals(route.Path, path, StringComparison.Ordinal))
                {
                    continue;
                }

                if (string.Equals(route.Method, normalizedMethod, StringComparison.Ordinal))
                {
                    return RouteMatch.Found(route.Handler);
                }

                if (!allowed.Contains(route.Method))
                {
                    allowed.Add(route.Method);
                }
            }

            foreach (var route in _routes)
            {
                if (!route.IsPattern)
                {
                    continue;
                }

                Dictionary<string, string> parameters;
                if (!TryMatchPattern(route.Path, path, out parameters))
                {
                    continue;
                }

                if (string.Equals(route.Method, normalizedMethod, StringComparison.Ordinal))
                {
                    return RouteMatch.Found(route.Handler, parameters);
                }

                if (!allowed.Contains(route.Method))
                {
                    allowed.Add(route.Method);
                }
            }

            if (allowed.Count > 0)
            {
                return RouteMatch.MethodNotAllowed(allowed);
            }

            return RouteMatch.NotFound();
        }

        private static bool TryMatchPattern(
            string pattern,
            string path,
            out Dictionary<string, string> parameters)
        {
            parameters = new Dictionary<string, string>(StringComparer.Ordinal);
            var patternSegments = SplitSegments(pattern);
            var pathSegments = SplitSegments(path);
            if (patternSegments.Length != pathSegments.Length)
            {
                return false;
            }

            for (var i = 0; i < patternSegments.Length; i++)
            {
                var patternSegment = patternSegments[i];
                var pathSegment = pathSegments[i];
                if (patternSegment.Length > 2 &&
                    patternSegment[0] == '{' &&
                    patternSegment[patternSegment.Length - 1] == '}')
                {
                    var name = patternSegment.Substring(1, patternSegment.Length - 2);
                    if (name.Length == 0 || pathSegment.Length == 0)
                    {
                        return false;
                    }

                    parameters[name] = Uri.UnescapeDataString(pathSegment);
                    continue;
                }

                if (!string.Equals(patternSegment, pathSegment, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static string[] SplitSegments(string path)
        {
            if (string.IsNullOrEmpty(path) || path == "/")
            {
                return new string[0];
            }

            return path.Trim('/').Split('/');
        }

        private static string ExtractPath(string rawUrl)
        {
            if (string.IsNullOrEmpty(rawUrl))
            {
                return "/";
            }

            string path;
            if (rawUrl.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                Uri uri;
                if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out uri))
                {
                    return rawUrl;
                }

                path = uri.AbsolutePath;
            }
            else
            {
                var query = rawUrl.IndexOf('?');
                var fragment = rawUrl.IndexOf('#');
                var end = rawUrl.Length;
                if (query >= 0 && query < end)
                {
                    end = query;
                }

                if (fragment >= 0 && fragment < end)
                {
                    end = fragment;
                }

                path = rawUrl.Substring(0, end);
            }

            return NormalizePath(path);
        }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "/";
            }

            if (path[0] != '/')
            {
                path = "/" + path;
            }

            while (path.Length > 1 && path[path.Length - 1] == '/')
            {
                path = path.Substring(0, path.Length - 1);
            }

            return path;
        }
    }

    internal sealed class Route
    {
        public Route(string method, string path, Func<RouteRequest, ApiResponse> handler, bool isPattern)
        {
            Method = method;
            Path = path;
            Handler = handler;
            IsPattern = isPattern;
        }

        public string Method { get; private set; }

        public string Path { get; private set; }

        public Func<RouteRequest, ApiResponse> Handler { get; private set; }

        public bool IsPattern { get; private set; }
    }

    public static class HttpStatus
    {
        public const int Ok = 200;
        public const int BadRequest = 400;
        public const int NotFound = 404;
        public const int MethodNotAllowed = 405;
        public const int PayloadTooLarge = 413;
        public const int InternalServerError = 500;
        public const int GatewayTimeout = 504;
    }
}
