// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using Fluxzy.Core.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    /// <summary>
    ///     Runs the parser over ClientHello captured from real clients. The expected JA3 and JA4
    ///     were given by a third-party service (tls.peet.ws) for the same client, same options,
    ///     at the time of the capture: they do not come from this code.
    ///     That service prints the first section of JA4 without zero padding and without the
    ///     "00" of a missing ALPN ("t12d318h1", "t13d3512"). The form written here is the one of
    ///     the specification ("t12d3108h1", "t13d351200"), which tls.browserleaks.com confirms
    ///     for the same clients.
    /// </summary>
    public class ClientHelloCapturesTests
    {
        private const string Directory = "_Files/ClientHello";

        /// <summary>
        ///     Name, JA3, JA3 hash, JA4, and whether the client shuffles its extensions at each
        ///     connection. For such a client the order of the extensions in JA3, and so the hash,
        ///     cannot be compared with those of another connection.
        /// </summary>
        public static TheoryData<string, string, string, string, bool> Captures => new() {
            {
                "curl-openssl",
                "771,4866-4867-4865-4868-49196-49200-52393-52392-49325-49195-49199-49324-49187-49191-49162-49172-49161-49171-157-49309-156-49308-61-60-53-47-159-52394-49311-158-49310-107-103-57-51,65281-11-10-22-23-49-13-43-45-51-27-0-16,4588-4587-4589-29-23-30-25-24-256-257-258-259-260,0",
                "8944762a59231c1283eb83955660552e",
                "t13d3513h2_bfa337485184_8d7351bd871b",
                false
            },
            {
                "curl-tls12-http11",
                "771,49196-49200-52393-52392-49325-49195-49199-49324-49187-49191-49162-49172-49161-49171-157-49309-156-49308-61-60-53-47-159-52394-49311-158-49310-107-103-57-51,65281-11-10-22-23-13-0-16,29-23-30-25-24-256-257-258-259-260,0",
                "eefdd75eb485766c42ae4b6608058ba2",
                "t12d3108h1_4b2b6b592ffe_4cab50e7e0e3",
                false
            },
            {
                "openssl-s-client",
                "771,4866-4867-4865-4868-49196-49200-52393-52392-49325-49195-49199-49324-49187-49191-49162-49172-49161-49171-157-49309-156-49308-61-60-53-47-159-52394-49311-158-49310-107-103-57-51,65281-11-10-35-22-23-13-43-45-51-27-0,4588-4587-4589-29-23-30-25-24-256-257-258-259-260,0",
                "f2400e44ba051ade42e4162408e23d3a",
                "t13d351200_bfa337485184_a141b6f9fa1c",
                false
            },
            {
                "python-ssl",
                "771,4866-4867-4865-4868-49196-49200-52393-52392-49325-49195-49199-49324-49187-49191-49162-49172-49161-49171-157-49309-156-49308-61-60-53-47-159-52394-49311-158-49310-107-103-57-51,65281-11-10-35-22-23-13-43-45-51-27-0,4588-4587-4589-29-23-30-25-24-256-257-258-259-260,0",
                "f2400e44ba051ade42e4162408e23d3a",
                "t13d351200_bfa337485184_a141b6f9fa1c",
                false
            },
            {
                "node-tls",
                "771,4866-4867-4865-49199-49195-49200-49196-158-49191-103-49192-107-163-159-52393-52392-52394-49325-49311-49245-49249-49239-49235-162-49324-49310-49244-49248-49238-49234-49188-106-49187-64-49162-49172-57-56-49161-49171-51-50-157-49309-49233-156-49308-49232-61-60-53-47,65281-0-11-10-35-22-23-13-43-45-51,4588-29-23-30-24-25-256-257,0-1-2",
                "944d1e1858cd278718f8a46b65d3212f",
                "t13d521100_b262b3658495_8e6e362c5eac",
                false
            },
            {
                "java-jsse",
                "771,4866-4865-4867-49196-49195-52393-49200-52392-49199-159-52394-158-49188-49192-49187-49191-107-103-49162-49172-49161-49171-57-51-157-156-61-60-53-47-255,0-5-10-11-17-23-35-13-43-45-50-51,29-23-24-25-30-256-257-258-259-260,0",
                "60f3e2285bc991c380f822c6ac51f947",
                "t13d311200_e8f1e7e78f70_6077d120928a",
                false
            },
            {
                "gnutls-cli",
                "771,4866-4867-4865-4868-49200-52392-49172-49199-49171-49196-49325-52393-49162-49195-49324-49161-157-49309-53-156-49308-47-159-49311-52394-57-158-49310-51,13-0-45-23-28-22-35-5-51-10-11-43-65281,4588-4587-4589-29-23-30-25-24-256-257-258-259-260,0",
                "2f51bc511ff984f1efb4976edf51bd9f",
                "t13d291300_723694b0fccc_cc157116b20e",
                true
            },
            {
                "firefox",
                "771,4865-4867-4866-49195-49199-52393-52392-49196-49200-49171-49172-156-157-47-53,0-23-65281-10-11-35-16-5-34-18-51-43-13-45-28-27-65037,4588-29-23-24-25,0",
                "9d42e90b0225e779f03141ddcd699df2",
                "t13d1517h2_8daaf6152771_3e9721a6796e",
                false
            },
            {
                "chrome",
                "771,4865-4866-4867-49195-49199-49196-49200-52393-52392-49171-49172-156-157-47-53,0-10-5-17613-11-51-16-43-65281-27-45-35-13-51764-18-23-65037,4588-29-23-24,0",
                "e40955eb32c0344c7766ae86a59fa078",
                "t13d1517h2_8daaf6152771_cb7bf5808d99",
                true
            }
        };

        public static TheoryData<string> AllCaptures
        {
            get
            {
                var data = new TheoryData<string>();

                foreach (var file in System.IO.Directory.GetFiles(Directory, "*.bin").OrderBy(f => f)) {
                    data.Add(Path.GetFileNameWithoutExtension(file));
                }

                return data;
            }
        }

        internal static byte[] ReadCapture(string name)
        {
            return File.ReadAllBytes(Path.Combine(Directory, name + ".bin"));
        }

        /// <summary>
        ///     Runs every stage on <paramref name="records" /> and returns the fingerprint, or null
        ///     when a stage refuses the input. Must never throw, whatever the input.
        /// </summary>
        internal static TlsClientHelloFingerprint? Fingerprint(ReadOnlySpan<byte> records)
        {
            if (ClientHelloFraming.Inspect(records, out var frame) != ClientHelloParseStatus.Success)
                return null;

            Span<byte> scratch = new byte[frame.HandshakeLength];

            if (!ClientHelloFraming.TryGetHandshake(records, frame, scratch, out var handshake))
                return null;

            if (ClientHelloParser.TryParse(handshake, out var view) != ClientHelloParseStatus.Success)
                return null;

            Span<byte> canonical = new byte[ClientHelloCanonicalForm.GetMaxLength(view)];

            Assert.True(ClientHelloCanonicalForm.TryWrite(view, canonical, out var written));
            Assert.InRange(written, 1, canonical.Length);

            return TlsClientHelloFingerprint.Create(view);
        }

        [Theory]
        [MemberData(nameof(Captures))]
        public void Capture_Yields_The_Fingerprints_Given_By_A_Third_Party(
            string name, string ja3, string ja3Hash, string ja4, bool shufflesExtensions)
        {
            var fingerprint = Fingerprint(ReadCapture(name));

            Assert.NotNull(fingerprint);
            Assert.Equal(ja4, fingerprint.Ja4);

            if (!shufflesExtensions) {
                Assert.Equal(ja3, fingerprint.Ja3);
                Assert.Equal(ja3Hash, fingerprint.Ja3Hash);

                return;
            }

            var expected = ja3.Split(',');
            var actual = fingerprint.Ja3.Split(',');

            Assert.Equal(5, actual.Length);
            Assert.Equal(expected[0], actual[0]);
            Assert.Equal(expected[1], actual[1]);
            Assert.Equal(expected[2].Split('-').OrderBy(e => e), actual[2].Split('-').OrderBy(e => e));
            Assert.Equal(expected[3], actual[3]);
            Assert.Equal(expected[4], actual[4]);
        }

        [Fact]
        public void Every_Capture_Has_Reference_Fingerprints()
        {
            static string[] Names(System.Collections.Generic.IEnumerable<object[]> rows) =>
                rows.Select(r => (string) r[0]).OrderBy(n => n).ToArray();

            Assert.Equal(Names(AllCaptures), Names(Captures));
        }

        [Fact]
        public void Chrome_Capture_Keeps_Grease_In_Place_Under_A_Single_Value()
        {
            var fingerprint = Fingerprint(ReadCapture("chrome"));

            Assert.NotNull(fingerprint);
            Assert.Equal(TlsExtensionTypes.NormalizedGrease, fingerprint.CipherSuites[0]);
            Assert.Equal(TlsExtensionTypes.NormalizedGrease, fingerprint.Extensions[0]);
            Assert.Equal(TlsExtensionTypes.NormalizedGrease, fingerprint.Extensions[^1]);
            Assert.Equal(TlsExtensionTypes.NormalizedGrease, fingerprint.SupportedGroups[0]);
            Assert.Equal(TlsExtensionTypes.NormalizedGrease, fingerprint.SupportedVersions[0]);
            Assert.Equal(new ushort[] { TlsExtensionTypes.NormalizedGrease, 0x11EC, 0x001D }, fingerprint.KeyShareGroups.ToArray());
            Assert.Equal(new[] { "h2", "http/1.1" }, fingerprint.AlpnProtocols);
        }

        [Theory]
        [MemberData(nameof(AllCaptures))]
        public void Capture_Is_A_Single_Complete_Record(string name)
        {
            var records = ReadCapture(name);

            Assert.Equal(ClientHelloParseStatus.Success, ClientHelloFraming.Inspect(records, out var frame));
            Assert.Equal(records.Length, frame.RawLength);
            Assert.Equal(1, frame.RecordCount);
        }

        [Theory]
        [MemberData(nameof(AllCaptures))]
        public void Every_Prefix_Of_A_Capture_Is_Incomplete(string name)
        {
            var records = ReadCapture(name);
            var handshake = records.AsSpan(ClientHelloFraming.RecordHeaderLength).ToArray();

            for (var length = 0; length < records.Length; length++) {
                Assert.Equal(ClientHelloParseStatus.Incomplete,
                    ClientHelloFraming.Inspect(records.AsSpan(0, length), out var frame));

                Assert.InRange(frame.RequiredLength, length + 1, records.Length);
            }

            for (var length = 0; length < handshake.Length; length++) {
                Assert.Equal(ClientHelloParseStatus.Incomplete,
                    ClientHelloParser.TryParse(handshake.AsSpan(0, length), out _));
            }
        }

        [Theory]
        [MemberData(nameof(AllCaptures))]
        public void Capture_Cut_Anywhere_With_A_Matching_Length_Is_Malformed(string name)
        {
            // The message is cut and its header rewritten to announce the cut length: the framing
            // is then consistent at the top and broken somewhere inside.
            var handshake = ReadCapture(name).AsSpan(ClientHelloFraming.RecordHeaderLength).ToArray();
            var successes = 0;

            for (var length = 4; length < handshake.Length; length++) {
                var cut = handshake.AsSpan(0, length).ToArray();
                var bodyLength = length - 4;

                cut[1] = (byte) (bodyLength >> 16);
                cut[2] = (byte) (bodyLength >> 8);
                cut[3] = (byte) bodyLength;

                var status = ClientHelloParser.TryParse(cut, out var view);

                if (status == ClientHelloParseStatus.Success) {
                    // The only cut that leaves a valid message is the one right before the
                    // extension block.
                    Assert.Equal(0, view.ExtensionCount);
                    successes++;

                    continue;
                }

                Assert.Equal(ClientHelloParseStatus.Malformed, status);
            }

            Assert.Equal(1, successes);
        }

        [Theory]
        [MemberData(nameof(AllCaptures))]
        public void Capture_Split_Over_Records_At_Any_Offset_Yields_The_Same_Fingerprint(string name)
        {
            var records = ReadCapture(name);
            var handshake = records.AsSpan(ClientHelloFraming.RecordHeaderLength).ToArray();
            var expected = Fingerprint(records)!.Ja3;

            for (var split = 1; split < handshake.Length; split++) {
                var fingerprint = Fingerprint(ClientHelloBytes.Records(handshake, split));

                Assert.NotNull(fingerprint);
                Assert.Equal(expected, fingerprint.Ja3);
            }
        }

        [Theory]
        [MemberData(nameof(AllCaptures))]
        public void Corrupted_Capture_Never_Throws(string name)
        {
            var original = ReadCapture(name);
            var random = new Random(20261218);
            var accepted = 0;

            for (var iteration = 0; iteration < 20000; iteration++) {
                var mutated = (byte[]) original.Clone();
                var mutations = 1 + random.Next(4);

                for (var i = 0; i < mutations; i++) {
                    var offset = random.Next(mutated.Length);

                    mutated[offset] = random.Next(3) switch {
                        0 => (byte) random.Next(256),
                        1 => (byte) (mutated[offset] + 1),
                        _ => (byte) (mutated[offset] ^ (1 << random.Next(8)))
                    };
                }

                var length = random.Next(8) == 0 ? random.Next(mutated.Length + 1) : mutated.Length;
                var fingerprint = Fingerprint(mutated.AsSpan(0, length));

                if (fingerprint == null)
                    continue;

                accepted++;

                // Whatever was accepted must be usable.
                Assert.NotNull(fingerprint.Ja3);
                Assert.NotNull(fingerprint.Ja4);
            }

            // Most single-byte changes touch a value, not a length: the parser must not turn
            // into something that refuses everything.
            Assert.InRange(accepted, 1000, 20000);
        }

        [Fact]
        public void Random_Bytes_Behind_A_Valid_Record_Header_Never_Throw()
        {
            var random = new Random(4242);

            for (var iteration = 0; iteration < 20000; iteration++) {
                var payload = new byte[random.Next(1, 600)];
                random.NextBytes(payload);

                // Half of the time, make it look like a ClientHello of the right length.
                if (iteration % 2 == 0 && payload.Length >= 4) {
                    var bodyLength = payload.Length - 4;

                    payload[0] = 0x01;
                    payload[1] = 0;
                    payload[2] = (byte) (bodyLength >> 8);
                    payload[3] = (byte) bodyLength;
                }

                Fingerprint(ClientHelloBytes.Record(payload));
            }
        }

        [Fact]
        public void Random_Bytes_Never_Throw()
        {
            var random = new Random(77);

            for (var iteration = 0; iteration < 20000; iteration++) {
                var data = new byte[random.Next(0, 64)];
                random.NextBytes(data);

                Fingerprint(data);
                ClientHelloParser.TryParse(data, out _);
            }
        }
    }
}
