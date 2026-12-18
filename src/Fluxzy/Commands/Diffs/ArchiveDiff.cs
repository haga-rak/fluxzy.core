// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Fluxzy.Cli.Commands.Dissects;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands.Diffs
{
    internal class ArchiveDiffOptions
    {
        /// <summary>
        /// Headers that differ from one run to the next without telling anything
        /// </summary>
        public static readonly IReadOnlyCollection<string> DefaultIgnoredHeaders = new[] {
            "date", "age", "expires", "set-cookie", "cookie", "x-request-id", "x-correlation-id",
            "x-amzn-requestid", "x-amzn-trace-id", "traceparent", "tracestate", "cf-ray", "report-to",
            "nel", "server-timing", "proxy-connection"
        };

        public HashSet<string> IgnoredHeaders { get; init; } =
            new(DefaultIgnoredHeaders, StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Match the exchanges on the url without its query
        /// </summary>
        public bool IgnoreQuery { get; init; }

        public bool IgnoreBody { get; init; }
    }

    internal class ArchiveDiffResult
    {
        public DiffSummary Summary { get; init; } = new();

        public List<DiffExchange> Added { get; init; } = new();

        public List<DiffExchange> Removed { get; init; } = new();

        public List<DiffChange> Changed { get; init; } = new();
    }

    internal class DiffSummary
    {
        public int Same { get; set; }

        public int Changed { get; set; }

        public int Added { get; set; }

        public int Removed { get; set; }

        public bool Identical => Changed == 0 && Added == 0 && Removed == 0;
    }

    internal class DiffExchange
    {
        public int Id { get; init; }

        public string Method { get; init; } = string.Empty;

        public string Url { get; init; } = string.Empty;

        public int Status { get; init; }

        public static DiffExchange Create(ExchangeInfo exchange)
        {
            return new DiffExchange {
                Id = exchange.Id,
                Method = exchange.Method,
                Url = exchange.FullUrl,
                Status = exchange.StatusCode
            };
        }
    }

    internal class DiffChange
    {
        public DiffExchange A { get; init; } = new();

        public DiffExchange B { get; init; } = new();

        /// <summary>
        /// Duration of b minus duration of a. Informative: it never makes a change by itself.
        /// </summary>
        public double? DurationDeltaMs { get; init; }

        public List<DiffDifference> Differences { get; init; } = new();
    }

    internal class DiffDifference
    {
        public DiffDifference(string field, string? a, string? b)
        {
            Field = field;
            A = a;
            B = b;
        }

        /// <summary>status, request-header:name, response-header:name, request-body or response-body</summary>
        public string Field { get; }

        public string? A { get; }

        public string? B { get; }
    }

    internal static class ArchiveDiff
    {
        /// <summary>
        /// Compares two captures. Exchanges are paired on method and url, and when a pair
        /// of method and url occurs several times, in the order they were captured.
        /// </summary>
        public static ArchiveDiffResult Compare(IArchiveReader a, IArchiveReader b, ArchiveDiffOptions options)
        {
            var result = new ArchiveDiffResult();
            var remaining = new Dictionary<string, Queue<ExchangeInfo>>();

            foreach (var exchange in b.ReadAllExchanges().OrderBy(e => e.Id)) {
                var key = Key(exchange, options);

                if (!remaining.TryGetValue(key, out var queue)) {
                    queue = remaining[key] = new Queue<ExchangeInfo>();
                }

                queue.Enqueue(exchange);
            }

            foreach (var exchange in a.ReadAllExchanges().OrderBy(e => e.Id)) {
                if (!remaining.TryGetValue(Key(exchange, options), out var queue) || queue.Count == 0) {
                    result.Removed.Add(DiffExchange.Create(exchange));

                    continue;
                }

                var change = CompareExchanges(a, exchange, b, queue.Dequeue(), options);

                if (change.Differences.Count == 0) {
                    result.Summary.Same++;
                }
                else {
                    result.Changed.Add(change);
                }
            }

            result.Added.AddRange(remaining.Values.SelectMany(q => q).OrderBy(e => e.Id).Select(DiffExchange.Create));

            result.Summary.Changed = result.Changed.Count;
            result.Summary.Added = result.Added.Count;
            result.Summary.Removed = result.Removed.Count;

            return result;
        }

        private static string Key(ExchangeInfo exchange, ArchiveDiffOptions options)
        {
            var url = exchange.FullUrl;

            if (options.IgnoreQuery) {
                var query = url.IndexOf('?');

                if (query >= 0) {
                    url = url[..query];
                }
            }

            return $"{exchange.Method.ToUpperInvariant()} {url}";
        }

        public static DiffChange CompareExchanges(
            IArchiveReader readerA, ExchangeInfo a, IArchiveReader readerB, ExchangeInfo b,
            ArchiveDiffOptions options)
        {
            var differences = new List<DiffDifference>();

            if (a.StatusCode != b.StatusCode) {
                differences.Add(new DiffDifference("status", a.StatusCode.ToString(), b.StatusCode.ToString()));
            }

            CompareHeaders("request-header", a.GetRequestHeaders(), b.GetRequestHeaders(), options, differences);
            CompareHeaders("response-header", a.GetResponseHeaders(), b.GetResponseHeaders(), options, differences);

            if (!options.IgnoreBody) {
                CompareBodies("request-body",
                    () => readerA.GetDecodedRequestBody(a.Id), () => readerB.GetDecodedRequestBody(b.Id),
                    differences);

                CompareBodies("response-body",
                    () => readerA.GetDecodedResponseBody(a.Id), () => readerB.GetDecodedResponseBody(b.Id),
                    differences);
            }

            var durationA = ExchangeTimings.DurationMs(a);
            var durationB = ExchangeTimings.DurationMs(b);

            return new DiffChange {
                A = DiffExchange.Create(a),
                B = DiffExchange.Create(b),
                DurationDeltaMs = durationA == null || durationB == null
                    ? null
                    : Math.Round(durationB.Value - durationA.Value, 2),
                Differences = differences
            };
        }

        private static void CompareHeaders(
            string field, IEnumerable<HeaderFieldInfo>? a, IEnumerable<HeaderFieldInfo>? b,
            ArchiveDiffOptions options, List<DiffDifference> differences)
        {
            var valuesA = Flatten(a, options);
            var valuesB = Flatten(b, options);

            foreach (var name in valuesA.Keys.Union(valuesB.Keys).OrderBy(n => n, StringComparer.Ordinal)) {
                valuesA.TryGetValue(name, out var valueA);
                valuesB.TryGetValue(name, out var valueB);

                if (!string.Equals(valueA, valueB, StringComparison.Ordinal)) {
                    differences.Add(new DiffDifference($"{field}:{name}", valueA, valueB));
                }
            }
        }

        /// <summary>
        /// Header values by lower case name. The values of a repeated header are joined in order.
        /// </summary>
        private static Dictionary<string, string> Flatten(
            IEnumerable<HeaderFieldInfo>? headers, ArchiveDiffOptions options)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            if (headers == null) {
                return result;
            }

            foreach (var header in headers) {
                var name = header.Name.ToString().ToLowerInvariant();

                // Pseudo headers repeat the method and the url, which pair the exchanges
                if (name.StartsWith(':') || options.IgnoredHeaders.Contains(name)) {
                    continue;
                }

                var value = header.Value.ToString();

                result[name] = result.TryGetValue(name, out var existing) ? $"{existing}, {value}" : value;
            }

            return result;
        }

        private static void CompareBodies(
            string field, Func<Stream?> openA, Func<Stream?> openB, List<DiffDifference> differences)
        {
            var (lengthA, hashA) = Hash(openA);
            var (lengthB, hashB) = Hash(openB);

            if (hashA != hashB) {
                differences.Add(new DiffDifference(field, Describe(lengthA, hashA), Describe(lengthB, hashB)));
            }
        }

        private static string Describe(long length, string hash)
        {
            if (length < 0) {
                return hash;
            }

            return length == 0 ? "empty" : $"{length} bytes, sha256 {hash[..12]}";
        }

        private static (long Length, string Hash) Hash(Func<Stream?> open)
        {
            try {
                using var stream = open();

                if (stream == null) {
                    return (0, string.Empty);
                }

                using var sha256 = SHA256.Create();

                var buffer = new byte[64 * 1024];
                long length = 0;
                int read;

                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
                    sha256.TransformBlock(buffer, 0, read, null, 0);
                    length += read;
                }

                sha256.TransformFinalBlock(Array.Empty<byte>(), 0, 0);

                return (length, length == 0 ? string.Empty : Convert.ToHexString(sha256.Hash!).ToLowerInvariant());
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException) {
                // A body that cannot be decoded is compared as such
                return (-1, "unreadable");
            }
        }
    }
}
