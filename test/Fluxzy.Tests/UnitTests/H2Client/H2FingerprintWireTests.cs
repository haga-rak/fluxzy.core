// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Clients.H2.Encoder.Utils;
using Fluxzy.Core;
using Fluxzy.Misc.ResizableBuffers;
using Xunit;

namespace Fluxzy.Tests.UnitTests.H2Client
{
    /// <summary>
    ///     What a fingerprint becomes on the wire: the frames that open a connection, and the
    ///     HEADERS frame of a request.
    /// </summary>
    public class H2FingerprintWireTests
    {
        private const string Request =
            "GET /path?a=1 HTTP/1.1\r\nHost: example.com\r\nUser-Agent: test\r\nAccept: */*\r\n\r\n";

        private static readonly Authority Authority = new("example.com", 443, true);

        [Fact]
        public void The_Connection_Opens_With_What_The_Fingerprint_Says_In_Order()
        {
            var fingerprint = H2Fingerprint.Parse(
                "3:100;4:65536;2:0;43690:4294967295|1048510465|3:0:0:201,9:1:7:256|m,s,a,p");

            var frames = ReadFrames(WriteWelcome(fingerprint), out var preface);

            Assert.Equal(H2Constants.Preface, preface);
            Assert.Equal(4, frames.Count);

            var settings = frames[0];

            Assert.Equal(H2FrameType.Settings, settings.Type);
            Assert.Equal(HeaderFlags.None, settings.Flags);
            Assert.Equal(0, settings.StreamIdentifier);

            Assert.Equal(
                new (ushort, uint)[] { (3, 100), (4, 65536), (2, 0), (43690, 4294967295) },
                ReadSettings(settings.Body));

            Assert.Equal(H2FrameType.WindowUpdate, frames[1].Type);
            Assert.Equal(0, frames[1].StreamIdentifier);
            Assert.Equal(1048510465u, BinaryPrimitives.ReadUInt32BigEndian(frames[1].Body));

            Assert.Equal(H2FrameType.Priority, frames[2].Type);
            Assert.Equal(3, frames[2].StreamIdentifier);
            Assert.Equal(new byte[] { 0, 0, 0, 0, 200 }, frames[2].Body);

            // Exclusive, depends on stream 7, weight 256.
            Assert.Equal(H2FrameType.Priority, frames[3].Type);
            Assert.Equal(9, frames[3].StreamIdentifier);
            Assert.Equal(new byte[] { 0x80, 0, 0, 7, 255 }, frames[3].Body);
        }

        [Fact]
        public void No_Window_Update_Is_Sent_When_The_Fingerprint_Has_None()
        {
            var frames = ReadFrames(WriteWelcome(H2Fingerprint.Parse("1:65536|0|0|m,a,s,p")), out _);

            Assert.Equal(H2FrameType.Settings, Assert.Single(frames).Type);
        }

        [Fact]
        public void A_Fingerprint_Without_Settings_Sends_An_Empty_Settings_Frame()
        {
            var frames = ReadFrames(WriteWelcome(H2Fingerprint.Parse("|0|0|m,a,s,p")), out _);

            Assert.Equal(H2FrameType.Settings, Assert.Single(frames).Type);
            Assert.Empty(frames[0].Body);
        }

        [Fact]
        public void The_Default_Fingerprint_Sends_What_Fluxzy_Has_Always_Sent()
        {
            var frames = ReadFrames(WriteWelcome(H2Fingerprint.Default), out _);

            Assert.Equal(2, frames.Count);

            Assert.Equal(
                new (ushort, uint)[] { (1, 65536), (2, 0), (4, 6291456), (6, 262144) },
                ReadSettings(frames[0].Body));

            Assert.Equal(6225921u, BinaryPrimitives.ReadUInt32BigEndian(frames[1].Body));
        }

        [Fact]
        public void The_Largest_Fingerprint_Fits()
        {
            var fingerprint = new H2Fingerprint(
                Enumerable.Range(1, H2Fingerprint.MaxEntryCount).Select(i => new H2SettingValue((ushort) i, (uint) i)),
                1,
                priorities: Enumerable.Range(1, H2Fingerprint.MaxEntryCount)
                                      .Select(i => new H2PriorityValue(i * 2 + 1, new H2StreamPriority(i))));

            var frames = ReadFrames(WriteWelcome(fingerprint), out _);

            Assert.Equal(2 + H2Fingerprint.MaxEntryCount, frames.Count);
            Assert.Equal(H2Fingerprint.MaxEntryCount, ReadSettings(frames[0].Body).Length);
        }

        public static TheoryData<string, string[]> Orders => new() {
            { "m,s,p,a", new[] { ":method", ":scheme", ":path", ":authority" } },
            { "m,a,s,p", new[] { ":method", ":authority", ":scheme", ":path" } },
            { "m,p,a,s", new[] { ":method", ":path", ":authority", ":scheme" } },
            { "m,s,a,p", new[] { ":method", ":scheme", ":authority", ":path" } },
            { "a,p,s,m", new[] { ":authority", ":path", ":scheme", ":method" } }
        };

        [Theory]
        [MemberData(nameof(Orders))]
        public void The_Pseudo_Headers_Of_A_Request_Follow_The_Fingerprint(string order, string[] expected)
        {
            var fingerprint = H2Fingerprint.Parse($"1:65536|0|0|{order}");
            var fields = DecodeHeaders(EncodeRequest(fingerprint, Request), out _);

            Assert.Equal(
                expected.Concat(new[] { "user-agent", "accept" }),
                fields.Select(f => f.Name));

            Assert.Equal("GET", fields.Single(f => f.Name == ":method").Value);
            Assert.Equal("https", fields.Single(f => f.Name == ":scheme").Value);
            Assert.Equal("/path?a=1", fields.Single(f => f.Name == ":path").Value);
            Assert.Equal("example.com", fields.Single(f => f.Name == ":authority").Value);
        }

        [Fact]
        public void Without_A_Fingerprint_The_Request_Is_Encoded_As_Before()
        {
            var setting = new H2StreamSetting();

            var legacy = Encode(new HeaderEncoder(NewEncoder(), NewDecoder(), setting), Request);
            var withDefault = Encode(
                new HeaderEncoder(NewEncoder(), NewDecoder(), setting, H2Fingerprint.Default), Request);

            Assert.Equal(legacy, withDefault);

            var fields = DecodeHeaders(legacy, out var frame);

            Assert.False(frame.Flags.HasFlag(HeaderFlags.Priority));

            Assert.Equal(
                new[] { ":method", ":scheme", ":path", ":authority", "user-agent", "accept" },
                fields.Select(f => f.Name));
        }

        [Fact]
        public void A_Host_Header_That_Does_Not_Follow_The_Request_Line_Stays_Where_It_Is()
        {
            // Not a request fluxzy writes, but one the reader accepts.
            var request = "GET / HTTP/1.1\r\nUser-Agent: test\r\nHost: example.com\r\n\r\n";
            var names = new List<string>();

            var reader = new Http11HeaderReader(
                request.AsMemory(), pseudoHeaderOrder: H2PseudoHeaderOrder.Parse("m,a,p,s"));

            while (reader.MoveNext()) {
                names.Add(reader.Current.Name.ToString());
            }

            Assert.Equal(new[] { ":method", ":path", ":scheme", "User-Agent", ":authority" }, names);
        }

        [Fact]
        public void The_Order_Does_Not_Apply_To_A_Response()
        {
            var response = "HTTP/1.1 200 OK\r\nHost: example.com\r\nServer: test\r\n\r\n";
            var names = new List<string>();

            var reader = new Http11HeaderReader(
                response.AsMemory(), pseudoHeaderOrder: H2PseudoHeaderOrder.Parse("a,p,s,m"));

            while (reader.MoveNext()) {
                names.Add(reader.Current.Name.ToString());
            }

            Assert.Equal(new[] { ":status", ":authority", "Server" }, names);
        }

        [Theory]
        [InlineData(256, 0, true, new byte[] { 0x80, 0, 0, 0, 255 })]
        [InlineData(42, 0, false, new byte[] { 0, 0, 0, 0, 41 })]
        [InlineData(1, 13, false, new byte[] { 0, 0, 0, 13, 0 })]
        [InlineData(220, 0x7FFFFFFF, true, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 219 })]
        public void The_Headers_Frame_Carries_The_Priority_Of_The_Fingerprint(
            int weight, int dependency, bool exclusive, byte[] expected)
        {
            var fingerprint = H2Fingerprint.Parse(
                "1:65536|0|0|m,a,s,p", new H2StreamPriority(weight, dependency, exclusive));

            var encoded = EncodeRequest(fingerprint, Request);
            var frame = Assert.Single(ReadFrames(encoded));

            Assert.Equal(H2FrameType.Headers, frame.Type);
            Assert.Equal(HeaderFlags.EndHeaders | HeaderFlags.EndStream | HeaderFlags.Priority, frame.Flags);
            Assert.Equal(expected, frame.Body.Take(5));

            // What follows the priority is the same header block as without it.
            var plain = Assert.Single(ReadFrames(EncodeRequest(H2Fingerprint.Parse("1:65536|0|0|m,a,s,p"), Request)));

            Assert.Equal(HeaderFlags.EndHeaders | HeaderFlags.EndStream, plain.Flags);
            Assert.Equal(plain.Body, frame.Body.Skip(5));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Only_The_First_Frame_Of_A_Split_Header_Block_Carries_The_Priority(bool withPriority)
        {
            const int maxFrameSize = 109;
            const int maxPayload = maxFrameSize - 9;

            var block = Enumerable.Range(0, 450).Select(i => (byte) i).ToArray();
            var buffer = new byte[2048];

            H2StreamPriority? priority = withPriority ? new H2StreamPriority(256, 0, true) : null;

            var written = Packetizer.PacketizeHeader(block, buffer, false, 5, maxFrameSize, 0, priority).ToArray();
            var frames = ReadFrames(written);
            var priorityLength = withPriority ? 5 : 0;

            Assert.Equal(H2FrameType.Headers, frames[0].Type);
            Assert.Equal(withPriority, frames[0].Flags.HasFlag(HeaderFlags.Priority));
            Assert.Equal(maxPayload, frames[0].Body.Length);

            Assert.All(frames.Skip(1), frame => {
                Assert.Equal(H2FrameType.Continuation, frame.Type);
                Assert.False(frame.Flags.HasFlag(HeaderFlags.Priority));
                Assert.True(frame.Body.Length <= maxPayload);
            });

            Assert.All(frames, frame => Assert.Equal(5, frame.StreamIdentifier));
            Assert.True(frames[^1].Flags.HasFlag(HeaderFlags.EndHeaders));
            Assert.All(frames.Take(frames.Count - 1), frame => Assert.False(frame.Flags.HasFlag(HeaderFlags.EndHeaders)));

            Assert.Equal(
                block,
                frames[0].Body.Skip(priorityLength).Concat(frames.Skip(1).SelectMany(f => f.Body)));

            // The former signature gives the same bytes as no priority.
            if (!withPriority) {
                Assert.Equal(
                    written,
                    Packetizer.PacketizeHeader(block, new byte[2048], false, 5, maxFrameSize).ToArray());
            }
        }

        [Fact]
        public void A_Split_Header_Block_With_A_Priority_Ends_The_Stream_On_The_Headers_Frame()
        {
            var block = Enumerable.Range(0, 450).Select(i => (byte) i).ToArray();

            var written = Packetizer.PacketizeHeader(
                block, new byte[2048], true, 5, 109, 0, new H2StreamPriority(256, 0, true)).ToArray();

            var frames = ReadFrames(written);

            Assert.True(frames.Count > 1);
            Assert.Equal(HeaderFlags.EndStream | HeaderFlags.Priority, frames[0].Flags);
            Assert.Equal(HeaderFlags.EndHeaders, frames[^1].Flags);
            Assert.All(frames.Skip(1).Take(frames.Count - 2), frame => Assert.Equal(HeaderFlags.None, frame.Flags));
        }

        [Fact]
        public void The_Connection_Window_Is_Refilled_From_The_Window_Of_The_Fingerprint()
        {
            // The default: the first DATA frame is answered with almost a full window.
            var setting = new H2StreamSetting();

            Assert.Equal(setting.Local.WindowSize, NewStreamPool(setting).ShouldWindowUpdate(16384));

            // With the fingerprint of a client, only what was received is given back, once it
            // is more than half the window of the connection, not the one of a stream.
            var chrome = NewStreamPool(H2Fingerprint.Parse("1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p"));

            Assert.Equal(0, chrome.ShouldWindowUpdate(16384));
            Assert.Equal(0, chrome.ShouldWindowUpdate(7864320 - 16384));
            Assert.Equal(7864321, chrome.ShouldWindowUpdate(1));
            Assert.Equal(0, chrome.ShouldWindowUpdate(7864320));
        }

        [Theory]
        [InlineData(1073741824u)]
        [InlineData(2147418112u)]
        public void A_Large_Connection_Window_Is_Never_Taken_Above_What_The_Protocol_Allows(uint increment)
        {
            var fingerprint = H2Fingerprint.Parse($"4:6291456|{increment}|0|m,a,s,p");
            var pool = NewStreamPool(fingerprint);

            // What the remote may send before an update is the window; what comes back is
            // what was received, so the window never grows.
            Assert.Equal(0, pool.ShouldWindowUpdate(16384));

            var half = fingerprint.ConnectionWindowSize / 2;

            Assert.Equal(0, pool.ShouldWindowUpdate(half - 16384));
            Assert.Equal(half + 1, pool.ShouldWindowUpdate(1));
        }

        /// <summary>
        ///     What is announced is advisory for the remote. A fingerprint that announces less
        ///     than fluxzy accepts does not make fluxzy refuse a response it would take.
        /// </summary>
        [Theory]
        [InlineData("1:65536|0|0|m,a,s,p", 262144)]
        [InlineData("6:100|0|0|m,a,s,p", 262144)]
        [InlineData("6:262144|0|0|m,a,s,p", 262144)]
        [InlineData("6:10485760|0|0|m,a,s,p", 10485760)]
        public void The_Size_Of_Response_Headers_Fluxzy_Accepts_Is_Never_Lowered_By_A_Fingerprint(
            string fingerprint, int expected)
        {
            var setting = new H2StreamSetting {
                Fingerprint = H2Fingerprint.Parse(fingerprint)
            };

            var context = new StreamContext(
                1, Authority, setting,
                new HeaderEncoder(NewEncoder(), NewDecoder(), setting, setting.Fingerprint),
                (ref WriteTask _) => { },
                new WindowSizeHolder(setting.OverallWindowSize, 0));

            Assert.Equal(expected, context.MaxHeaderListSize);
        }

        private static StreamPool NewStreamPool(H2Fingerprint fingerprint)
        {
            return NewStreamPool(new H2StreamSetting {
                Fingerprint = fingerprint
            });
        }

        private static StreamPool NewStreamPool(H2StreamSetting setting)
        {
            return new StreamPool(new StreamContext(
                1, Authority, setting,
                new HeaderEncoder(NewEncoder(), NewDecoder(), setting, setting.ResolveFingerprint()),
                (ref WriteTask _) => { },
                new WindowSizeHolder(setting.OverallWindowSize, 0)));
        }

        private static byte[] WriteWelcome(H2Fingerprint fingerprint)
        {
            using var stream = new MemoryStream();

            SettingHelper.WriteWelcomeSettings(H2Constants.Preface, stream, fingerprint);

            var written = stream.ToArray();

            Assert.True(written.Length <= SettingHelper.GetWelcomeLength(H2Constants.Preface.Length, fingerprint));

            return written;
        }

        private static HPackEncoder NewEncoder()
        {
            return new HPackEncoder(new EncodingContext(ArrayPoolMemoryProvider<char>.Default));
        }

        private static HPackDecoder NewDecoder()
        {
            return new HPackDecoder(new DecodingContext(Authority, ArrayPoolMemoryProvider<char>.Default));
        }

        private static byte[] EncodeRequest(H2Fingerprint fingerprint, string request)
        {
            return Encode(new HeaderEncoder(NewEncoder(), NewDecoder(), new H2StreamSetting(), fingerprint), request);
        }

        private static byte[] Encode(HeaderEncoder encoder, string request)
        {
            using var buffer = Fluxzy.Misc.ResizableBuffers.RsBuffer.Allocate(1024);

            return encoder.Encode(new HeaderEncodingJob(request.AsMemory(), 1, 0), buffer, true).ToArray();
        }

        private static List<(string Name, string Value)> DecodeHeaders(byte[] encoded, out Frame frame)
        {
            frame = Assert.Single(ReadFrames(encoded));

            var block = frame.Flags.HasFlag(HeaderFlags.Priority) ? frame.Body.AsSpan(5) : frame.Body;

            return NewDecoder().DecodeTrailerFields(block)
                               .Select(f => (f.Name.ToString(), f.Value.ToString()))
                               .ToList();
        }

        private static (ushort, uint)[] ReadSettings(byte[] body)
        {
            Assert.Equal(0, body.Length % 6);

            var result = new (ushort, uint)[body.Length / 6];

            for (var i = 0; i < result.Length; i++) {
                result[i] = (
                    BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(i * 6)),
                    BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(i * 6 + 2)));
            }

            return result;
        }

        private static List<Frame> ReadFrames(byte[] data, out byte[] preface)
        {
            preface = data.AsSpan(0, H2Constants.Preface.Length).ToArray();

            return ReadFrames(data.AsSpan(H2Constants.Preface.Length).ToArray());
        }

        private static List<Frame> ReadFrames(byte[] data)
        {
            var result = new List<Frame>();
            var offset = 0;

            while (offset < data.Length) {
                var header = new H2Frame(data.AsSpan(offset, 9));

                result.Add(new Frame(
                    header.BodyType, header.Flags, header.StreamIdentifier,
                    data.AsSpan(offset + 9, header.BodyLength).ToArray()));

                offset += 9 + header.BodyLength;
            }

            Assert.Equal(data.Length, offset);

            return result;
        }

        private sealed record Frame(H2FrameType Type, HeaderFlags Flags, int StreamIdentifier, byte[] Body);
    }
}
