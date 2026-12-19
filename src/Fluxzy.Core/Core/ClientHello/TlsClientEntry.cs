// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     One line of a <see cref="TlsClientDatabase" />: a JA4 fingerprint and the client known to
    ///     send it. A TLS fingerprint identifies a TLS stack and its configuration: clients built
    ///     on the same stack share it, so several entries can hold the same fingerprint.
    /// </summary>
    public sealed class TlsClientEntry : IEquatable<TlsClientEntry>
    {
        public TlsClientEntry(string ja4, string name, string? platform = null, string? version = null)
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
            Name = name;
            Platform = NullIfBlank(platform);
            Version = NullIfBlank(version);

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
        ///     The name followed by the platform and the version when they are known.
        /// </summary>
        public string Label { get; }

        public bool Equals(TlsClientEntry? other)
        {
            if (other is null)
                return false;

            return Ja4 == other.Ja4
                   && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(Platform, other.Platform, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(Version, other.Version, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as TlsClientEntry);
        }

        public override int GetHashCode()
        {
            var hashCode = new HashCode();

            hashCode.Add(Ja4);
            hashCode.Add(Name, StringComparer.OrdinalIgnoreCase);
            hashCode.Add(Platform, StringComparer.OrdinalIgnoreCase);
            hashCode.Add(Version, StringComparer.OrdinalIgnoreCase);

            return hashCode.ToHashCode();
        }

        public override string ToString()
        {
            return $"{Ja4} {Label}";
        }

        private static string? NullIfBlank(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
