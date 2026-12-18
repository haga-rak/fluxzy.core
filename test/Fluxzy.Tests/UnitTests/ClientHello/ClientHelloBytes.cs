// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    /// <summary>
    ///     Builds ClientHello bytes for tests, valid or deliberately broken.
    /// </summary>
    internal static class ClientHelloBytes
    {
        public static readonly ushort[] DefaultCipherSuites = { 0x1301, 0x1302, 0xC02F };

        public static byte[] Concat(params byte[][] parts)
        {
            return parts.SelectMany(p => p).ToArray();
        }

        public static byte[] UInt16(int value)
        {
            return new[] { (byte) (value >> 8), (byte) value };
        }

        public static byte[] UInt24(int value)
        {
            return new[] { (byte) (value >> 16), (byte) (value >> 8), (byte) value };
        }

        public static byte[] UInt16List(params ushort[] values)
        {
            return values.SelectMany(v => UInt16(v)).ToArray();
        }

        public static byte[] Vector8(byte[] data)
        {
            return Concat(new[] { (byte) data.Length }, data);
        }

        public static byte[] Vector16(byte[] data)
        {
            return Concat(UInt16(data.Length), data);
        }

        public static byte[] Extension(ushort type, params byte[] data)
        {
            return Concat(UInt16(type), Vector16(data));
        }

        public static byte[] ServerName(string host)
        {
            return Extension(TlsExtensionTypes.ServerName, Vector16(HostNameEntry(host)));
        }

        public static byte[] HostNameEntry(string host)
        {
            return NameEntry(0x00, host);
        }

        public static byte[] NameEntry(byte nameType, string name)
        {
            return Concat(new[] { nameType }, Vector16(Encoding.ASCII.GetBytes(name)));
        }

        public static byte[] SupportedGroups(params ushort[] groups)
        {
            return Extension(TlsExtensionTypes.SupportedGroups, Vector16(UInt16List(groups)));
        }

        public static byte[] EcPointFormats(params byte[] formats)
        {
            return Extension(TlsExtensionTypes.EcPointFormats, Vector8(formats));
        }

        public static byte[] SignatureAlgorithms(params ushort[] algorithms)
        {
            return Extension(TlsExtensionTypes.SignatureAlgorithms, Vector16(UInt16List(algorithms)));
        }

        public static byte[] SupportedVersions(params ushort[] versions)
        {
            return Extension(TlsExtensionTypes.SupportedVersions, Vector8(UInt16List(versions)));
        }

        public static byte[] Alpn(params string[] protocols)
        {
            return Alpn(protocols.Select(p => Encoding.Latin1.GetBytes(p)).ToArray());
        }

        public static byte[] Alpn(params byte[][] protocols)
        {
            return Extension(TlsExtensionTypes.ApplicationLayerProtocolNegotiation,
                Vector16(Concat(protocols.Select(Vector8).ToArray())));
        }

        /// <summary>
        ///     A key_share extension. Each key is filled with <paramref name="keyFill" />, so that
        ///     two calls can produce different key material for the same groups.
        /// </summary>
        public static byte[] KeyShare(byte keyFill, params (ushort Group, int KeyLength)[] shares)
        {
            var entries = shares.Select(s =>
                Concat(UInt16(s.Group), Vector16(Enumerable.Repeat(keyFill, s.KeyLength).ToArray()))).ToArray();

            return Extension(TlsExtensionTypes.KeyShare, Vector16(Concat(entries)));
        }

        /// <summary>
        ///     The body of a ClientHello. A null <paramref name="extensions" /> leaves the extension
        ///     block out altogether, as a client older than TLS 1.2 may do.
        /// </summary>
        public static byte[] Body(
            byte[]? extensions, ushort[]? cipherSuites = null, ushort legacyVersion = 0x0303,
            byte[]? random = null, byte[]? sessionId = null, byte[]? compressionMethods = null)
        {
            var body = new List<byte>();

            body.AddRange(UInt16(legacyVersion));
            body.AddRange(random ?? new byte[32]);
            body.AddRange(Vector8(sessionId ?? Array.Empty<byte>()));
            body.AddRange(Vector16(UInt16List(cipherSuites ?? DefaultCipherSuites)));
            body.AddRange(Vector8(compressionMethods ?? new byte[] { 0x00 }));

            if (extensions != null)
                body.AddRange(Vector16(extensions));

            return body.ToArray();
        }

        public static byte[] Handshake(byte[] body, byte handshakeType = 0x01)
        {
            return Concat(new[] { handshakeType }, UInt24(body.Length), body);
        }

        /// <summary>
        ///     A ClientHello handshake message holding the given extensions.
        /// </summary>
        public static byte[] Hello(params byte[][] extensions)
        {
            return Handshake(Body(Concat(extensions)));
        }

        /// <summary>
        ///     A ClientHello in a single record, holding a server_name extension when at least one
        ///     name is given and the first one is not null.
        /// </summary>
        public static byte[] HelloRecord(params string?[] serverNames)
        {
            if (serverNames.Length == 0 || serverNames[0] == null)
                return Record(Hello());

            var list = Concat(serverNames.Select(n => HostNameEntry(n!)).ToArray());

            return Record(Hello(Extension(TlsExtensionTypes.ServerName, Vector16(list))));
        }

        public static byte[] Record(byte[] payload, byte contentType = 0x16, byte major = 0x03, byte minor = 0x01)
        {
            return Concat(new[] { contentType, major, minor }, UInt16(payload.Length), payload);
        }

        /// <summary>
        ///     Spreads a handshake message over several records. Each size is the payload length
        ///     of one record, the last record takes what remains.
        /// </summary>
        public static byte[] Records(byte[] handshake, params int[] payloadSizes)
        {
            var result = new List<byte>();
            var offset = 0;

            foreach (var size in payloadSizes) {
                result.AddRange(Record(handshake.AsSpan(offset, size).ToArray()));
                offset += size;
            }

            if (offset < handshake.Length)
                result.AddRange(Record(handshake.AsSpan(offset).ToArray()));

            return result.ToArray();
        }
    }

    /// <summary>
    ///     A copy of a <see cref="ClientHelloView" /> that can leave the method that parsed it.
    /// </summary>
    internal sealed class ParsedClientHello
    {
        public ParsedClientHello(ClientHelloParseStatus status, in ClientHelloView view)
        {
            Status = status;
            MessageLength = view.MessageLength;
            LegacyVersion = view.LegacyVersion;
            CipherSuites = view.CipherSuites.ToArray();
            CompressionMethods = view.CompressionMethods.ToArray();
            ExtensionCount = view.ExtensionCount;
            HasServerNameExtension = view.HasServerNameExtension;
            ServerName = Encoding.ASCII.GetString(view.ServerName);
            SupportedGroups = view.SupportedGroups.ToArray();
            EcPointFormats = view.EcPointFormats.ToArray();
            SignatureAlgorithms = view.SignatureAlgorithms.ToArray();
            AlpnProtocols = view.AlpnProtocols.ToArray();
            SupportedVersions = view.SupportedVersions.ToArray();
            KeyShares = view.KeyShares.ToArray();

            var enumerator = view.EnumerateExtensions();

            while (enumerator.MoveNext()) {
                ExtensionTypes.Add(enumerator.Type);
            }
        }

        public ClientHelloParseStatus Status { get; }

        public int MessageLength { get; }

        public ushort LegacyVersion { get; }

        public byte[] CipherSuites { get; }

        public byte[] CompressionMethods { get; }

        public int ExtensionCount { get; }

        public List<ushort> ExtensionTypes { get; } = new();

        public bool HasServerNameExtension { get; }

        public string ServerName { get; }

        public byte[] SupportedGroups { get; }

        public byte[] EcPointFormats { get; }

        public byte[] SignatureAlgorithms { get; }

        public byte[] AlpnProtocols { get; }

        public byte[] SupportedVersions { get; }

        public byte[] KeyShares { get; }

        public static ParsedClientHello Parse(byte[] handshake)
        {
            var status = ClientHelloParser.TryParse(handshake, out var view);

            return new ParsedClientHello(status, view);
        }
    }
}
