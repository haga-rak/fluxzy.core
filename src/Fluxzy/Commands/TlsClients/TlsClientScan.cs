// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// One fingerprint of a capture: how many exchanges came with it, who the database says
    /// it is and what its clients say they are.
    /// </summary>
    internal sealed class ScannedFingerprint
    {
        public ScannedFingerprint(
            string ja4, int exchanges, IReadOnlyList<TlsClientEntry> clients,
            IReadOnlyList<ScannedUserAgent> userAgents)
        {
            Ja4 = ja4;
            Exchanges = exchanges;
            Clients = clients;
            UserAgents = userAgents;
        }

        public string Ja4 { get; }

        public int Exchanges { get; }

        /// <summary>
        /// The entries of the database for the fingerprint, none when it is not known
        /// </summary>
        public IReadOnlyList<TlsClientEntry> Clients { get; }

        /// <summary>
        /// The User-Agent headers sent with the fingerprint, the most frequent first
        /// </summary>
        public IReadOnlyList<ScannedUserAgent> UserAgents { get; }
    }

    internal sealed class ScannedUserAgent
    {
        public ScannedUserAgent(string value, int exchanges)
        {
            Value = value;
            Exchanges = exchanges;
        }

        public string Value { get; }

        public int Exchanges { get; }
    }

    /// <summary>
    /// An entry that a capture would add to the database, named after a User-Agent header
    /// </summary>
    internal sealed class SuggestedEntry
    {
        public SuggestedEntry(TlsClientEntry entry, int exchanges, string userAgent)
        {
            Entry = entry;
            Exchanges = exchanges;
            UserAgent = userAgent;
        }

        public TlsClientEntry Entry { get; }

        /// <summary>
        /// The exchanges whose User-Agent header gives this entry
        /// </summary>
        public int Exchanges { get; }

        /// <summary>
        /// The most frequent of the headers that give this entry
        /// </summary>
        public string UserAgent { get; }
    }

    internal static class TlsClientScan
    {
        /// <summary>
        /// The fingerprints of the exchanges that hold one, the most frequent first
        /// </summary>
        public static List<ScannedFingerprint> Read(IEnumerable<ExchangeInfo> exchanges, TlsClientDatabase database)
        {
            var counts = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            var totals = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var exchange in exchanges) {
                var ja4 = exchange.ClientJa4;

                if (ja4 == null) {
                    continue;
                }

                totals[ja4] = totals.GetValueOrDefault(ja4) + 1;

                if (!counts.TryGetValue(ja4, out var userAgents)) {
                    counts[ja4] = userAgents = new Dictionary<string, int>(StringComparer.Ordinal);
                }

                foreach (var header in exchange.GetRequestHeaders()) {
                    if (!header.Name.Span.Equals("user-agent", StringComparison.OrdinalIgnoreCase)) {
                        continue;
                    }

                    var value = header.Value.ToString().Trim();

                    if (value.Length != 0) {
                        userAgents[value] = userAgents.GetValueOrDefault(value) + 1;
                    }

                    break;
                }
            }

            return totals
                   .Select(total => new ScannedFingerprint(
                       total.Key, total.Value, database.Find(total.Key),
                       counts[total.Key]
                           .OrderByDescending(u => u.Value)
                           .ThenBy(u => u.Key, StringComparer.Ordinal)
                           .Select(u => new ScannedUserAgent(u.Key, u.Value))
                           .ToList()))
                   .OrderByDescending(f => f.Exchanges)
                   .ThenBy(f => f.Ja4, StringComparer.Ordinal)
                   .ToList();
        }

        /// <summary>
        /// The entries the fingerprints would add to the database, when their clients are named
        /// after their User-Agent header. An entry the database already has is not suggested.
        /// </summary>
        public static List<SuggestedEntry> Suggest(IEnumerable<ScannedFingerprint> fingerprints)
        {
            var result = new List<SuggestedEntry>();

            foreach (var fingerprint in fingerprints) {
                var suggestions = new Dictionary<TlsClientEntry, (int Exchanges, string UserAgent)>();

                // The most frequent header first: it is the one kept to show where an entry comes from
                foreach (var userAgent in fingerprint.UserAgents) {
                    var client = UserAgentClient.TryRead(userAgent.Value);

                    if (client == null) {
                        continue;
                    }

                    var entry = new TlsClientEntry(fingerprint.Ja4, client.Name, client.Platform, client.Version);

                    // The capture is read for its JA4 alone: an entry that says more is the same client
                    if (fingerprint.Clients.Any(c => c.NamesTheClientOf(entry))) {
                        continue;
                    }

                    suggestions[entry] = suggestions.TryGetValue(entry, out var known)
                        ? (known.Exchanges + userAgent.Exchanges, known.UserAgent)
                        : (userAgent.Exchanges, userAgent.Value);
                }

                result.AddRange(suggestions
                                .OrderByDescending(s => s.Value.Exchanges)
                                .ThenBy(s => s.Key.Label, StringComparer.Ordinal)
                                .Select(s => new SuggestedEntry(s.Key, s.Value.Exchanges, s.Value.UserAgent)));
            }

            return result;
        }
    }
}
