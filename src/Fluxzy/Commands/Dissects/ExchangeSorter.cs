// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands.Dissects
{
    /// <summary>
    /// Orders exchanges from a "field" or "field:desc" expression. An exchange without value for
    /// the field (no response, no timing) comes last in both directions.
    /// </summary>
    internal static class ExchangeSorter
    {
        public static readonly IReadOnlyCollection<string> Fields = new[] {
            "id", "duration", "ttfb", "size", "start-time", "status"
        };

        public static List<ExchangeInfo> Sort(
            IEnumerable<ExchangeInfo> exchanges, string expression, IArchiveReader reader)
        {
            var separator = expression.IndexOf(':');
            var field = (separator < 0 ? expression : expression[..separator]).Trim().ToLowerInvariant();
            var direction = separator < 0 ? "asc" : expression[(separator + 1)..].Trim().ToLowerInvariant();

            if (direction != "asc" && direction != "desc") {
                throw new ArgumentException(
                    $"Invalid sort direction \"{direction}\". Use asc or desc, as in duration:desc");
            }

            Func<ExchangeInfo, double?> key = field switch {
                "id" => e => e.Id,
                "duration" => e => ExchangeTimings.DurationMs(e),
                "ttfb" => e => ExchangeTimings.TtfbMs(e),
                "size" => e => Math.Max(0, reader.GetResponseBodyLength(e.Id)),
                "start-time" => e => e.Metrics.ReceivedFromProxy == default
                    ? null
                    : e.Metrics.ReceivedFromProxy.Ticks,
                "status" => e => e.StatusCode == 0 ? null : e.StatusCode,
                _ => throw new ArgumentException(
                    $"Invalid sort field \"{field}\". Use one of: {string.Join(", ", Fields)}")
            };

            var keyed = exchanges.Select(e => (Exchange: e, Key: key(e))).ToList();
            var withValue = keyed.Where(k => k.Key != null);

            var ordered = direction == "desc"
                ? withValue.OrderByDescending(k => k.Key).ThenBy(k => k.Exchange.Id)
                : withValue.OrderBy(k => k.Key).ThenBy(k => k.Exchange.Id);

            return ordered.Concat(keyed.Where(k => k.Key == null))
                          .Select(k => k.Exchange)
                          .ToList();
        }
    }
}
