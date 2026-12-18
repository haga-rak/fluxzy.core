// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands.Dissects
{
    /// <summary>
    /// Exchange selection for dissect. Every set criterion must match (AND).
    /// </summary>
    internal class ExchangeFilterOptions
    {
        public HashSet<int>? ExchangeIds { get; init; }

        /// <summary>Glob on the authority host name, case insensitive.</summary>
        public string? Host { get; init; }

        /// <summary>Glob on the path (with query). Wrap in slashes for a regex: /^\/api\/.*$/</summary>
        public string? Path { get; init; }

        /// <summary>Comma separated methods, case insensitive.</summary>
        public string? Method { get; init; }

        /// <summary>Comma separated codes, ranges (400-499) or classes (5xx).</summary>
        public string? Status { get; init; }

        /// <summary>Substring on the simplified content type, case insensitive.</summary>
        public string? ContentType { get; init; }

        /// <summary>Glob on the full url. Wrap in slashes for a regex.</summary>
        public string? Url { get; init; }

        /// <summary>
        /// Request headers that must be present, as "name" or "name=glob". The value part accepts
        /// a regex wrapped in slashes.
        /// </summary>
        public IReadOnlyCollection<string>? RequestHeaders { get; init; }

        /// <summary>Same as <see cref="RequestHeaders" /> on the response</summary>
        public IReadOnlyCollection<string>? ResponseHeaders { get; init; }

        /// <summary>Text to find, case insensitive. Wrap in slashes for a regex.</summary>
        public string? Grep { get; init; }

        /// <summary>
        /// Where <see cref="Grep" /> looks, among <see cref="GrepTarget" /> names. Everywhere when null.
        /// </summary>
        public string? GrepIn { get; init; }

        /// <summary>Keep exchanges that lasted at least this long, in milliseconds</summary>
        public double? MinDurationMs { get; init; }

        /// <summary>Keep exchanges whose stored response body has at least this many bytes</summary>
        public long? MinSize { get; init; }

        /// <summary>Keep exchanges that failed: transport error, 528 or no response at all</summary>
        public bool ErrorsOnly { get; init; }

        /// <summary>Keep exchanges whose id is greater than this one</summary>
        public int? SinceId { get; init; }

        /// <summary>Keep exchanges started at this instant or later</summary>
        public DateTime? From { get; init; }

        /// <summary>Keep exchanges started at this instant or earlier</summary>
        public DateTime? To { get; init; }

        public int Offset { get; init; }

        public int? Limit { get; init; }

        public bool HasCriteria =>
            ExchangeIds is { Count: > 0 } || Host != null || Path != null || Method != null
            || Status != null || ContentType != null || Url != null
            || RequestHeaders is { Count: > 0 } || ResponseHeaders is { Count: > 0 }
            || Grep != null || MinDurationMs != null || MinSize != null || ErrorsOnly
            || SinceId != null || From != null || To != null;

        /// <param name="reader">Needed by the criteria that look at the bodies (grep, min size)</param>
        public ExchangeMatcher Compile(IArchiveReader? reader = null)
        {
            return new ExchangeMatcher(this, reader);
        }
    }

    [Flags]
    internal enum GrepTarget
    {
        None = 0,
        Url = 1,
        RequestHeaders = 2,
        ResponseHeaders = 4,
        RequestBody = 8,
        ResponseBody = 16,
        All = Url | RequestHeaders | ResponseHeaders | RequestBody | ResponseBody
    }

    internal class ExchangeMatcher
    {
        private readonly HashSet<int>? _ids;
        private readonly Regex? _host;
        private readonly Regex? _path;
        private readonly HashSet<string>? _methods;
        private readonly List<(int From, int To)>? _statusRanges;
        private readonly string? _contentType;
        private readonly Regex? _url;
        private readonly List<(string Name, Regex? Value)>? _requestHeaders;
        private readonly List<(string Name, Regex? Value)>? _responseHeaders;
        private readonly Regex? _grep;
        private readonly GrepTarget _grepTargets;
        private readonly ExchangeFilterOptions _options;
        private readonly IArchiveReader? _reader;

        /// <summary>
        /// A body larger than this is not searched
        /// </summary>
        public const int MaxSearchedBodyBytes = 16 * 1024 * 1024;

        public ExchangeMatcher(ExchangeFilterOptions options, IArchiveReader? reader = null)
        {
            _options = options;
            _reader = reader;
            _url = options.Url == null ? null : GlobOrRegex(options.Url);
            _requestHeaders = ParseHeaders(options.RequestHeaders);
            _responseHeaders = ParseHeaders(options.ResponseHeaders);
            _grep = options.Grep == null ? null : TextOrRegex(options.Grep);
            _grepTargets = ParseGrepTargets(options.GrepIn);

            _ids = options.ExchangeIds is { Count: > 0 } ? options.ExchangeIds : null;
            _host = options.Host == null ? null : GlobOrRegex(options.Host);
            _path = options.Path == null ? null : GlobOrRegex(options.Path);

            _methods = options.Method == null
                ? null
                : options.Method.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .ToHashSet(StringComparer.OrdinalIgnoreCase);

            _statusRanges = options.Status == null ? null : ParseStatus(options.Status);
            _contentType = options.ContentType;
        }

        public bool Match(ExchangeInfo e)
        {
            if (_ids != null && !_ids.Contains(e.Id)) {
                return false;
            }

            if (_host != null && !_host.IsMatch(e.KnownAuthority)) {
                return false;
            }

            if (_path != null && !_path.IsMatch(e.Path)) {
                return false;
            }

            if (_methods != null && !_methods.Contains(e.Method)) {
                return false;
            }

            if (_statusRanges != null && !_statusRanges.Any(r => e.StatusCode >= r.From && e.StatusCode <= r.To)) {
                return false;
            }

            if (_contentType != null
                && (e.ContentType == null
                    || !e.ContentType.Contains(_contentType, StringComparison.OrdinalIgnoreCase))) {
                return false;
            }

            if (_url != null && !_url.IsMatch(e.FullUrl)) {
                return false;
            }

            if (_options.SinceId != null && e.Id <= _options.SinceId) {
                return false;
            }

            if (_options.From != null || _options.To != null) {
                var start = e.Metrics.ReceivedFromProxy;

                if (start == default) {
                    return false;
                }

                start = start.ToUniversalTime();

                if (start < _options.From || start > _options.To) {
                    return false;
                }
            }

            if (_options.MinDurationMs != null
                && !(ExchangeTimings.DurationMs(e) >= _options.MinDurationMs)) {
                return false;
            }

            if (_options.ErrorsOnly && !IsError(e)) {
                return false;
            }

            if (_requestHeaders != null && !HasHeaders(e.GetRequestHeaders(), _requestHeaders)) {
                return false;
            }

            if (_responseHeaders != null && !HasHeaders(e.GetResponseHeaders(), _responseHeaders)) {
                return false;
            }

            // The criteria that open the bodies come last
            if (_options.MinSize != null
                && (_reader == null || _reader.GetResponseBodyLength(e.Id) < _options.MinSize)) {
                return false;
            }

            if (_grep != null && !Grep(e)) {
                return false;
            }

            return true;
        }

        public static bool IsError(ExchangeInfo e)
        {
            return e.ClientErrors.Any() || e.StatusCode == 528 || e.StatusCode == 0;
        }

        private static bool HasHeaders(
            IEnumerable<HeaderFieldInfo>? headers, List<(string Name, Regex? Value)> expected)
        {
            if (headers == null) {
                return false;
            }

            var list = headers as ICollection<HeaderFieldInfo> ?? headers.ToList();

            return expected.All(x => list.Any(h =>
                h.Name.Span.Equals(x.Name, StringComparison.OrdinalIgnoreCase)
                && (x.Value == null || x.Value.IsMatch(h.Value.ToString()))));
        }

        private bool Grep(ExchangeInfo e)
        {
            if (_grepTargets.HasFlag(GrepTarget.Url) && _grep!.IsMatch(e.FullUrl)) {
                return true;
            }

            if (_grepTargets.HasFlag(GrepTarget.RequestHeaders) && GrepHeaders(e.GetRequestHeaders())) {
                return true;
            }

            if (_grepTargets.HasFlag(GrepTarget.ResponseHeaders) && GrepHeaders(e.GetResponseHeaders())) {
                return true;
            }

            if (_reader == null) {
                return false;
            }

            if (_grepTargets.HasFlag(GrepTarget.RequestBody)
                && GrepBody(_reader.GetRequestBodyLength(e.Id), () => _reader.GetDecodedRequestBody(e.Id))) {
                return true;
            }

            return _grepTargets.HasFlag(GrepTarget.ResponseBody)
                   && GrepBody(_reader.GetResponseBodyLength(e.Id), () => _reader.GetDecodedResponseBody(e.Id));
        }

        private bool GrepHeaders(IEnumerable<HeaderFieldInfo>? headers)
        {
            return headers != null && headers.Any(h => _grep!.IsMatch($"{h.Name}: {h.Value}"));
        }

        private bool GrepBody(long storedLength, Func<Stream?> open)
        {
            if (storedLength <= 0 || storedLength > MaxSearchedBodyBytes) {
                return false;
            }

            try {
                using var stream = open();

                if (stream == null) {
                    return false;
                }

                // The decoded form may be much larger than what is stored
                var buffer = new byte[64 * 1024];
                using var content = new MemoryStream();
                int read;

                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
                    content.Write(buffer, 0, read);

                    if (content.Length > MaxSearchedBodyBytes) {
                        break;
                    }
                }

                return _grep!.IsMatch(Encoding.UTF8.GetString(content.GetBuffer(), 0, (int) content.Length));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) {
                // A body that cannot be decoded has nothing to match
                return false;
            }
        }

        private static List<(string Name, Regex? Value)>? ParseHeaders(IReadOnlyCollection<string>? values)
        {
            if (values == null || values.Count == 0) {
                return null;
            }

            var result = new List<(string, Regex?)>();

            foreach (var value in values) {
                var separator = value.IndexOf('=');
                var name = (separator < 0 ? value : value[..separator]).Trim();

                if (name.Length == 0) {
                    throw new ArgumentException(
                        $"Invalid header filter \"{value}\". Use a name (content-type) or name=value (accept=*json*)");
                }

                result.Add((name, separator < 0 ? null : GlobOrRegex(value[(separator + 1)..])));
            }

            return result;
        }

        private static GrepTarget ParseGrepTargets(string? value)
        {
            if (value == null) {
                return GrepTarget.All;
            }

            var result = GrepTarget.None;

            foreach (var raw in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                result |= raw.ToLowerInvariant() switch {
                    "url" => GrepTarget.Url,
                    "request-headers" => GrepTarget.RequestHeaders,
                    "response-headers" => GrepTarget.ResponseHeaders,
                    "headers" => GrepTarget.RequestHeaders | GrepTarget.ResponseHeaders,
                    "request-body" => GrepTarget.RequestBody,
                    "response-body" => GrepTarget.ResponseBody,
                    "body" => GrepTarget.RequestBody | GrepTarget.ResponseBody,
                    _ => throw new ArgumentException(
                        $"Invalid --grep-in value \"{raw}\". Use url, headers, request-headers, " +
                        "response-headers, body, request-body or response-body")
                };
            }

            return result;
        }

        /// <summary>
        /// Plain text is searched as is, text wrapped in slashes is a regex. Case insensitive.
        /// </summary>
        public static Regex TextOrRegex(string value)
        {
            var pattern = value.Length >= 2 && value[0] == '/' && value[^1] == '/'
                ? value[1..^1]
                : Regex.Escape(value);

            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static Regex GlobOrRegex(string value)
        {
            if (value.Length >= 2 && value[0] == '/' && value[^1] == '/') {
                return new Regex(value[1..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }

            var pattern = "^" + Regex.Escape(value).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";

            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        public static List<(int From, int To)> ParseStatus(string value)
        {
            var result = new List<(int, int)>();

            foreach (var raw in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) {
                if (raw.Length == 3 && raw.EndsWith("xx", StringComparison.OrdinalIgnoreCase)
                    && char.IsDigit(raw[0])) {
                    var c = raw[0] - '0';
                    result.Add((c * 100, c * 100 + 99));

                    continue;
                }

                var dash = raw.IndexOf('-');

                if (dash > 0) {
                    if (int.TryParse(raw[..dash], out var from) && int.TryParse(raw[(dash + 1)..], out var to)) {
                        result.Add((from, to));

                        continue;
                    }
                }
                else if (int.TryParse(raw, out var code)) {
                    result.Add((code, code));

                    continue;
                }

                throw new ArgumentException(
                    $"Invalid status filter \"{raw}\". Use a code (404), a range (400-499) or a class (5xx)");
            }

            return result;
        }
    }
}
