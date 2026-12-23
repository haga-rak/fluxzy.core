// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// A line that a merge put in a file of TLS clients
    /// </summary>
    internal sealed class MergedLine
    {
        public MergedLine(TlsClientEntry entry, TlsClientEntry? completed)
        {
            Entry = entry;
            Completed = completed;
        }

        public TlsClientEntry Entry { get; }

        /// <summary>
        /// The entry of the file that this line took the place of: the same client without its
        /// HTTP/2 fingerprint. Null for a line that was added
        /// </summary>
        public TlsClientEntry? Completed { get; }
    }

    /// <summary>
    /// Adds to the text of a file of TLS clients the entries that tell something it does not.
    /// The version of an entry says where a fingerprint was first seen: an entry is left out
    /// when the file already gives its JA4 and its HTTP/2 fingerprint to a client of the same
    /// name and platform, whatever its version. This is what keeps a file from growing by a
    /// line each time a client is released with the fingerprints of its previous version.
    /// </summary>
    internal static class TlsClientFileMerge
    {
        /// <summary>
        /// Returns the text with the entries that are new to it. An entry takes the place of
        /// the line of the same client and version that has no HTTP/2 fingerprint; otherwise
        /// it comes after the last line of the same name and platform, of the same name when
        /// there is none, and at the end for a name the text does not have. The other lines,
        /// comments and line endings included, are left as they are.
        /// </summary>
        /// <exception cref="FormatException">A line of the text is not an entry</exception>
        public static string Merge(string content, IEnumerable<TlsClientEntry> entries, out List<MergedLine> merged)
        {
            var lineBreak = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            var lines = Read(content, lineBreak);

            merged = new List<MergedLine>();

            foreach (var entry in entries) {
                if (lines.Any(l => l.Entry != null && TellsAsMuch(l.Entry, entry))) {
                    continue;
                }

                var incomplete = lines.FindIndex(
                    l => l.Entry is { H2Fingerprint: null } && l.Entry.NamesTheClientOf(entry));

                if (incomplete >= 0) {
                    merged.Add(new MergedLine(entry, lines[incomplete].Entry));
                    lines[incomplete] = new Line(entry.ToLine(), entry);

                    continue;
                }

                var after = lines.FindLastIndex(l => l.Entry != null && IsSameProduct(l.Entry, entry, true));

                if (after < 0) {
                    after = lines.FindLastIndex(l => l.Entry != null && IsSameProduct(l.Entry, entry, false));
                }

                if (after < 0) {
                    // After what the text ends with, which is not an empty line of its own
                    after = lines.FindLastIndex(l => l.Text.Length != 0);
                }

                lines.Insert(after + 1, new Line(entry.ToLine(), entry));
                merged.Add(new MergedLine(entry, null));
            }

            if (merged.Count == 0) {
                return content;
            }

            var result = string.Join(lineBreak, lines.Select(l => l.Text));

            // A line added at the end ends as the others do
            return lines[^1].Text.Length == 0 ? result : result + lineBreak;
        }

        /// <summary>
        /// True when an entry of the file leaves nothing for <paramref name="entry" /> to tell:
        /// the same fingerprints for a client of the same name and platform, or the same JA4
        /// when <paramref name="entry" /> comes without HTTP/2 fingerprint
        /// </summary>
        private static bool TellsAsMuch(TlsClientEntry known, TlsClientEntry entry)
        {
            return known.Ja4 == entry.Ja4
                   && IsSameProduct(known, entry, true)
                   && (entry.H2Fingerprint == null || known.H2Fingerprint == entry.H2Fingerprint);
        }

        private static bool IsSameProduct(TlsClientEntry left, TlsClientEntry right, bool onPlatform)
        {
            return string.Equals(left.Name, right.Name, StringComparison.OrdinalIgnoreCase)
                   && (!onPlatform
                       || string.Equals(left.Platform, right.Platform, StringComparison.OrdinalIgnoreCase));
        }

        private static List<Line> Read(string content, string lineBreak)
        {
            var result = new List<Line>();
            var number = 0;

            foreach (var text in content.Split(lineBreak)) {
                number++;

                try {
                    result.Add(new Line(text, TlsClientDatabase.Parse(text).Entries.FirstOrDefault()));
                }
                catch (FormatException e) {
                    // The message names the first line of what was parsed, this line alone
                    throw new FormatException(
                        $"Line {number}:{e.Message.Substring(e.Message.IndexOf(':') + 1)}", e);
                }
            }

            return result;
        }

        private readonly struct Line
        {
            public Line(string text, TlsClientEntry? entry)
            {
                Text = text;
                Entry = entry;
            }

            public string Text { get; }

            /// <summary>
            /// Null for a comment and for an empty line
            /// </summary>
            public TlsClientEntry? Entry { get; }
        }
    }
}
