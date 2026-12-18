// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Fluxzy.Core.ClientHello
{
    /// <summary>
    ///     Builds the JA3 and JA4 strings of a <see cref="TlsClientHelloFingerprint" />.
    /// </summary>
    internal static class ClientHelloFingerprintFormatter
    {
        private const string EmptyJa4Hash = "000000000000";
        private const int Ja4HashLength = 12;

        /// <summary>
        ///     JA3: decimal values, GREASE left out, in the order of the ClientHello.
        /// </summary>
        public static string BuildJa3(TlsClientHelloFingerprint fingerprint)
        {
            var builder = new StringBuilder(256);

            builder.Append(fingerprint.LegacyVersion.ToString(CultureInfo.InvariantCulture));
            builder.Append(',');
            AppendDecimalList(builder, fingerprint.CipherSuites);
            builder.Append(',');
            AppendDecimalList(builder, fingerprint.Extensions);
            builder.Append(',');
            AppendDecimalList(builder, fingerprint.SupportedGroups);
            builder.Append(',');

            var first = true;

            foreach (var format in fingerprint.EcPointFormats) {
                if (!first)
                    builder.Append('-');

                builder.Append(format.ToString(CultureInfo.InvariantCulture));
                first = false;
            }

            return builder.ToString();
        }

        public static string BuildJa3Hash(string ja3)
        {
            return ToLowerHex(MD5.HashData(Encoding.ASCII.GetBytes(ja3)));
        }

        /// <summary>
        ///     JA4 as specified by FoxIO: <c>t13d1516h2_8daaf6152771_02713d6af862</c>.
        /// </summary>
        public static string BuildJa4(TlsClientHelloFingerprint fingerprint)
        {
            var cipherSuites = WithoutGrease(fingerprint.CipherSuites);
            var extensions = WithoutGrease(fingerprint.Extensions);

            var builder = new StringBuilder(36);

            builder.Append('t');
            builder.Append(GetJa4Version(fingerprint));
            builder.Append(fingerprint.HasExtension(TlsExtensionTypes.ServerName) ? 'd' : 'i');
            AppendTwoDigits(builder, cipherSuites.Length);
            AppendTwoDigits(builder, extensions.Length);
            AppendJa4Alpn(builder, fingerprint);
            builder.Append('_');

            Array.Sort(cipherSuites);
            builder.Append(cipherSuites.Length == 0 ? EmptyJa4Hash : TruncatedSha256(BuildHexList(cipherSuites)));
            builder.Append('_');

            // SNI and ALPN are counted above but left out of the hash, as their presence is
            // already carried by the first part.
            var hashedExtensions = Array.FindAll(extensions,
                e => e != TlsExtensionTypes.ServerName
                     && e != TlsExtensionTypes.ApplicationLayerProtocolNegotiation);

            Array.Sort(hashedExtensions);

            if (hashedExtensions.Length == 0) {
                builder.Append(EmptyJa4Hash);

                return builder.ToString();
            }

            var extensionPart = BuildHexList(hashedExtensions);
            var signatureAlgorithms = WithoutGrease(fingerprint.SignatureAlgorithms);

            // Signature algorithms keep the order of the ClientHello.
            if (signatureAlgorithms.Length > 0)
                extensionPart += "_" + BuildHexList(signatureAlgorithms);

            builder.Append(TruncatedSha256(extensionPart));

            return builder.ToString();
        }

        private static string GetJa4Version(TlsClientHelloFingerprint fingerprint)
        {
            var version = fingerprint.LegacyVersion;
            var supportedVersions = WithoutGrease(fingerprint.SupportedVersions);

            if (supportedVersions.Length > 0) {
                version = 0;

                foreach (var supportedVersion in supportedVersions) {
                    if (supportedVersion > version)
                        version = supportedVersion;
                }
            }

            return version switch {
                0x0304 => "13",
                0x0303 => "12",
                0x0302 => "11",
                0x0301 => "10",
                0x0300 => "s3",
                0x0002 => "s2",
                _ => "00"
            };
        }

        private static void AppendJa4Alpn(StringBuilder builder, TlsClientHelloFingerprint fingerprint)
        {
            if (fingerprint.AlpnProtocols.Count == 0 || fingerprint.AlpnProtocols[0].Length == 0) {
                builder.Append("00");

                return;
            }

            var protocol = fingerprint.AlpnProtocols[0];
            var first = protocol[0];
            var last = protocol[protocol.Length - 1];

            if (IsAsciiAlphanumeric(first) && IsAsciiAlphanumeric(last)) {
                builder.Append(first);
                builder.Append(last);

                return;
            }

            // A name that does not start and end with a letter or a digit is shown through the
            // first and last characters of its hexadecimal form.
            builder.Append(ToLowerHexDigit(first >> 4));
            builder.Append(ToLowerHexDigit(last & 0x0F));
        }

        private static bool IsAsciiAlphanumeric(char value)
        {
            return value is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';
        }

        private static ushort[] WithoutGrease(ReadOnlySpan<ushort> values)
        {
            var count = 0;

            foreach (var value in values) {
                if (value != TlsExtensionTypes.NormalizedGrease)
                    count++;
            }

            if (count == 0)
                return Array.Empty<ushort>();

            var result = new ushort[count];
            var index = 0;

            foreach (var value in values) {
                if (value != TlsExtensionTypes.NormalizedGrease)
                    result[index++] = value;
            }

            return result;
        }

        private static void AppendDecimalList(StringBuilder builder, ReadOnlySpan<ushort> values)
        {
            var first = true;

            foreach (var value in values) {
                if (value == TlsExtensionTypes.NormalizedGrease)
                    continue;

                if (!first)
                    builder.Append('-');

                builder.Append(value.ToString(CultureInfo.InvariantCulture));
                first = false;
            }
        }

        private static void AppendTwoDigits(StringBuilder builder, int value)
        {
            if (value > 99)
                value = 99;

            builder.Append((char) ('0' + value / 10));
            builder.Append((char) ('0' + value % 10));
        }

        private static string BuildHexList(ushort[] values)
        {
            var builder = new StringBuilder(values.Length * 5);

            for (var i = 0; i < values.Length; i++) {
                if (i > 0)
                    builder.Append(',');

                builder.Append(values[i].ToString("x4", CultureInfo.InvariantCulture));
            }

            return builder.ToString();
        }

        private static string TruncatedSha256(string value)
        {
            return ToLowerHex(SHA256.HashData(Encoding.ASCII.GetBytes(value))).Substring(0, Ja4HashLength);
        }

        private static string ToLowerHex(byte[] data)
        {
            var builder = new StringBuilder(data.Length * 2);

            foreach (var b in data) {
                builder.Append(ToLowerHexDigit(b >> 4));
                builder.Append(ToLowerHexDigit(b & 0x0F));
            }

            return builder.ToString();
        }

        private static char ToLowerHexDigit(int value)
        {
            return (char) (value < 10 ? '0' + value : 'a' + value - 10);
        }
    }
}
