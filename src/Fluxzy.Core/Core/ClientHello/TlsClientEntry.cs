// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     One line of a <see cref="TlsClientDatabase" />: a JA4 fingerprint and the client known to
    ///     send it. A TLS fingerprint identifies a TLS stack and its configuration: clients built
    ///     on the same stack share it, so several entries can hold the same fingerprint.
    ///     An entry can also hold the HTTP/2 fingerprint the client was seen with, which tells
    ///     it from a client that only shares its TLS stack.
    /// </summary>
    public sealed class TlsClientEntry : IEquatable<TlsClientEntry>
    {
        /// <param name="ja4"></param>
        /// <param name="name"></param>
        /// <param name="platform"></param>
        /// <param name="version"></param>
        /// <param name="h2Fingerprint">
        ///     The HTTP/2 fingerprint of the client in the form introduced by Akamai, as
        ///     <c>1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p</c>. Its settings can be
        ///     separated by <c>,</c> as well, which is how a line of a database holds them.
        /// </param>
        public TlsClientEntry(
            string ja4, string name, string? platform = null, string? version = null,
            string? h2Fingerprint = null)
        {
            if (ja4 == null)
                throw new ArgumentNullException(nameof(ja4));

            if (name == null)
                throw new ArgumentNullException(nameof(name));

            ja4 = ja4.Trim().ToLowerInvariant();
            name = name.Trim();

            if (!Ja4Syntax.IsValid(ja4))
                throw new ArgumentException($"`{ja4}` is not a JA4 fingerprint", nameof(ja4));

            if (name.Length == 0)
                throw new ArgumentException("The name of a TLS client cannot be empty", nameof(name));

            Ja4 = ja4;
            Name = CheckField(name, nameof(name))!;
            Platform = CheckField(NullIfBlank(platform), nameof(platform));
            Version = CheckField(NullIfBlank(version), nameof(version));
            H2Fingerprint = ReadH2Fingerprint(NullIfBlank(h2Fingerprint), nameof(h2Fingerprint));

            Label = Name;

            if (Platform != null)
                Label += " " + Platform;

            if (Version != null)
                Label += " " + Version;
        }

        /// <summary>
        ///     The JA4 fingerprint, in lower case.
        /// </summary>
        public string Ja4 { get; }

        /// <summary>
        ///     The name of the client, "Chrome" or "curl".
        /// </summary>
        public string Name { get; }

        /// <summary>
        ///     Where the fingerprint was seen, when it is known.
        /// </summary>
        public string? Platform { get; }

        /// <summary>
        ///     The version, or the range of versions, known to send the fingerprint.
        /// </summary>
        public string? Version { get; }

        /// <summary>
        ///     The HTTP/2 fingerprint the client was seen with, when it is known, in the form
        ///     introduced by Akamai: <c>1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p</c>.
        ///     A setting that a client draws at random for each connection (GREASE) is not part
        ///     of it.
        /// </summary>
        public string? H2Fingerprint { get; }

        /// <summary>
        ///     The name followed by the platform and the version when they are known.
        /// </summary>
        public string Label { get; }

        public bool Equals(TlsClientEntry? other)
        {
            if (other is null)
                return false;

            return NamesTheClientOf(other) && H2Fingerprint == other.H2Fingerprint;
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as TlsClientEntry);
        }

        /// <summary>
        ///     True when <paramref name="other" /> gives the same client to the same JA4, whether
        ///     or not the two entries hold the same HTTP/2 fingerprint.
        /// </summary>
        internal bool NamesTheClientOf(TlsClientEntry other)
        {
            return Ja4 == other.Ja4
                   && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(Platform, other.Platform, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(Version, other.Version, StringComparison.OrdinalIgnoreCase);
        }

        public override int GetHashCode()
        {
            var hashCode = new HashCode();

            hashCode.Add(Ja4);
            hashCode.Add(Name, StringComparer.OrdinalIgnoreCase);
            hashCode.Add(Platform, StringComparer.OrdinalIgnoreCase);
            hashCode.Add(Version, StringComparer.OrdinalIgnoreCase);
            hashCode.Add(H2Fingerprint);

            return hashCode.ToHashCode();
        }

        public override string ToString()
        {
            return $"{Ja4} {Label}";
        }

        /// <summary>
        ///     The entry as a line of the text form of a database, that
        ///     <see cref="TlsClientDatabase.Parse" /> reads back: <c>ja4;name;platform;version;h2</c>,
        ///     without the fields left at the end that the entry does not have. The settings of
        ///     the HTTP/2 fingerprint are separated by <c>,</c> there, <c>;</c> being what
        ///     separates the fields.
        /// </summary>
        public string ToLine()
        {
            if (H2Fingerprint != null)
                return $"{Ja4};{Name};{Platform};{Version};{H2Fingerprint.Replace(';', ',')}";

            if (Version != null)
                return $"{Ja4};{Name};{Platform};{Version}";

            return Platform != null ? $"{Ja4};{Name};{Platform}" : $"{Ja4};{Name}";
        }

        // A field that holds the separator or a line break would not be read back.
        private static string? CheckField(string? value, string parameterName)
        {
            if (value != null && value.AsSpan().IndexOfAny(';', '\r', '\n') >= 0)
                throw new ArgumentException(
                    $"`{value}` cannot be in a TLS client entry: no `;` and no line break", parameterName);

            return value;
        }

        /// <summary>
        ///     The text every reading of the same fingerprint gives, whatever the separator of
        ///     its settings and whatever GREASE setting came with it.
        /// </summary>
        private static string? ReadH2Fingerprint(string? value, string parameterName)
        {
            if (value == null)
                return null;

            if (!Clients.H2.H2Fingerprint.TryParse(value, out var fingerprint))
                throw new ArgumentException($"`{value}` is not an HTTP/2 fingerprint", parameterName);

            return fingerprint.AkamaiTextWithoutGrease;
        }

        private static string? NullIfBlank(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
