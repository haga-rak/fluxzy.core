// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Names the clients behind a TLS fingerprint, on a best effort basis: a list of JA4
    ///     fingerprints with the client known to send each of them.
    ///     A database does not change once created. <see cref="BuiltIn" /> is the one shipped with
    ///     fluxzy; <see cref="With" /> completes a database, <see cref="Parse" /> and
    ///     <see cref="Load" /> read one from text.
    /// </summary>
    /// <remarks>
    ///     The text form holds one entry per line, "ja4;name;platform;version", where platform and
    ///     version can be left out. Empty lines and lines that start with "#" are ignored, and so
    ///     are the fields after the fourth one.
    /// </remarks>
    public sealed class TlsClientDatabase
    {
        private const string BuiltInResourceName = "Fluxzy.Resources.TlsClients.txt";

        private static readonly Lazy<TlsClientDatabase> BuiltInDatabase = new(ReadBuiltIn);

        private readonly Dictionary<string, TlsClientLookup> _byJa4;
        private readonly TlsClientLookup _unknown;

        public TlsClientDatabase(IEnumerable<TlsClientEntry> entries)
        {
            if (entries == null)
                throw new ArgumentNullException(nameof(entries));

            Entries = entries.Distinct().ToArray();

            _byJa4 = Entries.GroupBy(e => e.Ja4, StringComparer.Ordinal)
                            .ToDictionary(g => g.Key, g => new TlsClientLookup(this, g.ToArray()),
                                StringComparer.Ordinal);

            _unknown = new TlsClientLookup(this, Array.Empty<TlsClientEntry>());
        }

        /// <summary>
        ///     The database shipped with fluxzy.
        /// </summary>
        public static TlsClientDatabase BuiltIn => BuiltInDatabase.Value;

        /// <summary>
        ///     A database that knows no client.
        /// </summary>
        public static TlsClientDatabase Empty { get; } = new(Array.Empty<TlsClientEntry>());

        /// <summary>
        ///     The entries, without duplicate, in the order they were given.
        /// </summary>
        public IReadOnlyList<TlsClientEntry> Entries { get; }

        /// <summary>
        ///     The clients known to send this JA4 fingerprint, none when it is unknown.
        /// </summary>
        public IReadOnlyList<TlsClientEntry> Find(string ja4)
        {
            if (ja4 == null)
                throw new ArgumentNullException(nameof(ja4));

            return Lookup(ja4).Entries;
        }

        /// <summary>
        ///     What the database knows of a JA4 that does not come with its ClientHello, the
        ///     one of an archived exchange for instance.
        /// </summary>
        internal TlsClientLookup Lookup(string ja4)
        {
            return _byJa4.TryGetValue(ja4.Trim().ToLowerInvariant(), out var lookup) ? lookup : _unknown;
        }

        /// <summary>
        ///     A database with the entries of this one followed by the entries of
        ///     <paramref name="other" />.
        /// </summary>
        public TlsClientDatabase With(TlsClientDatabase other)
        {
            if (other == null)
                throw new ArgumentNullException(nameof(other));

            return new TlsClientDatabase(Entries.Concat(other.Entries));
        }

        /// <summary>
        ///     A database with the entries of this one followed by <paramref name="entries" />.
        /// </summary>
        public TlsClientDatabase With(params TlsClientEntry[] entries)
        {
            if (entries == null)
                throw new ArgumentNullException(nameof(entries));

            return new TlsClientDatabase(Entries.Concat(entries));
        }

        /// <summary>
        ///     Reads a database from its text form.
        /// </summary>
        /// <exception cref="FormatException">A line is not an entry</exception>
        public static TlsClientDatabase Parse(string text)
        {
            if (text == null)
                throw new ArgumentNullException(nameof(text));

            using var reader = new StringReader(text);

            return Read(reader);
        }

        /// <summary>
        ///     Reads a database from a file in its text form.
        /// </summary>
        /// <exception cref="FormatException">A line is not an entry</exception>
        public static TlsClientDatabase Load(string fileName)
        {
            if (fileName == null)
                throw new ArgumentNullException(nameof(fileName));

            using var reader = new StreamReader(fileName);

            return Read(reader);
        }

        /// <summary>
        ///     The answer of this database for a fingerprint. It is kept on the fingerprint, which
        ///     is shared by every connection that sends it: the database is searched once for each
        ///     distinct fingerprint.
        /// </summary>
        internal TlsClientLookup Find(TlsClientHelloFingerprint fingerprint)
        {
            var lookup = fingerprint.ClientLookup;

            if (lookup != null && ReferenceEquals(lookup.Database, this))
                return lookup;

            lookup = _byJa4.TryGetValue(fingerprint.Ja4, out var known) ? known : _unknown;

            // Two connections can get here together, they get the same answer.
            fingerprint.ClientLookup = lookup;

            return lookup;
        }

        private static TlsClientDatabase Read(TextReader reader)
        {
            var entries = new List<TlsClientEntry>();
            var lineNumber = 0;

            while (reader.ReadLine() is { } line) {
                lineNumber++;

                var content = line.Trim();

                if (content.Length == 0 || content[0] == '#')
                    continue;

                var fields = content.Split(';');

                if (fields.Length < 2)
                    throw new FormatException(
                        $"Line {lineNumber}: expected `ja4;name;platform;version`, found `{content}`");

                try {
                    entries.Add(new TlsClientEntry(
                        fields[0], fields[1],
                        fields.Length > 2 ? fields[2] : null,
                        fields.Length > 3 ? fields[3] : null));
                }
                catch (ArgumentException e) {
                    throw new FormatException($"Line {lineNumber}: {e.Message}", e);
                }
            }

            return new TlsClientDatabase(entries);
        }

        private static TlsClientDatabase ReadBuiltIn()
        {
            using var stream = typeof(TlsClientDatabase).Assembly.GetManifestResourceStream(BuiltInResourceName)
                               ?? throw new InvalidOperationException(
                                   $"Embedded resource {BuiltInResourceName} is missing");

            using var reader = new StreamReader(stream);

            return Read(reader);
        }
    }

    /// <summary>
    ///     What a database knows about one fingerprint, in the form the filters read.
    /// </summary>
    internal sealed class TlsClientLookup
    {
        public TlsClientLookup(TlsClientDatabase database, IReadOnlyList<TlsClientEntry> entries)
        {
            Database = database;
            Entries = entries;

            Names = entries.Select(e => e.Name)
                           .Concat(entries.Select(e => e.Label))
                           .Distinct(StringComparer.OrdinalIgnoreCase)
                           .ToArray();
        }

        public TlsClientDatabase Database { get; }

        public IReadOnlyList<TlsClientEntry> Entries { get; }

        /// <summary>
        ///     Every name and every label of the entries, without duplicate.
        /// </summary>
        public string[] Names { get; }
    }
}
