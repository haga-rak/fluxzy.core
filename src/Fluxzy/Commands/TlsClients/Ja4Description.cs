// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Globalization;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// What the first section of a JA4 says about the ClientHello it was made from
    /// </summary>
    internal sealed class Ja4Description
    {
        private Ja4Description(
            string transport, string tlsVersion, bool serverName, int cipherSuites, int extensions, string? alpn)
        {
            Transport = transport;
            TlsVersion = tlsVersion;
            ServerName = serverName;
            CipherSuites = cipherSuites;
            Extensions = extensions;
            Alpn = alpn;
        }

        public string Transport { get; }

        public string TlsVersion { get; }

        /// <summary>
        /// True when the client named the server it wants
        /// </summary>
        public bool ServerName { get; }

        /// <summary>
        /// Without the GREASE values
        /// </summary>
        public int CipherSuites { get; }

        /// <summary>
        /// Without the GREASE values
        /// </summary>
        public int Extensions { get; }

        /// <summary>
        /// The first protocol the client offers, null when it offers none. JA4 keeps its first
        /// and last characters only: they are given as they are when they name no usual protocol.
        /// </summary>
        public string? Alpn { get; }

        /// <param name="ja4">A fingerprint of valid syntax</param>
        public static Ja4Description Read(string ja4)
        {
            var transport = ja4[0] switch {
                'q' => "QUIC",
                'd' => "DTLS",
                _ => "TCP"
            };

            var tlsVersion = ja4.Substring(1, 2) switch {
                "13" => "TLS 1.3",
                "12" => "TLS 1.2",
                "11" => "TLS 1.1",
                "10" => "TLS 1.0",
                "s3" => "SSL 3.0",
                "s2" => "SSL 2.0",
                "d3" => "DTLS 1.3",
                "d2" => "DTLS 1.2",
                "d1" => "DTLS 1.0",
                var other => $"TLS version {other}"
            };

            var alpn = ja4.Substring(8, 2) switch {
                "00" => null,
                "h1" => "http/1.1",
                var other => other
            };

            return new Ja4Description(
                transport, tlsVersion, ja4[3] == 'd',
                int.Parse(ja4.AsSpan(4, 2), NumberStyles.None, CultureInfo.InvariantCulture),
                int.Parse(ja4.AsSpan(6, 2), NumberStyles.None, CultureInfo.InvariantCulture),
                alpn);
        }

        public override string ToString()
        {
            return $"{TlsVersion} over {Transport}, " +
                   (ServerName ? "server name sent, " : "no server name, ") +
                   $"{CipherSuites} cipher suite(s), {Extensions} extension(s), " +
                   (Alpn == null ? "no ALPN" : $"ALPN {Alpn}");
        }
    }
}
