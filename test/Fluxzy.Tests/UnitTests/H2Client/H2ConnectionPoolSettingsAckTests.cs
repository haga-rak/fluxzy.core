// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Fluxzy.Clients;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Core;
using Fluxzy.Misc.Streams;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.UnitTests.H2Client
{
    public class H2ConnectionPoolSettingsAckTests
    {
        [Fact]
        public async Task EmptySettings_IsAcknowledged()
        {
            Assert.Equal(1, await CountAcknowledgements(BuildFrame(H2FrameType.Settings, HeaderFlags.None)));
        }

        [Theory]
        [InlineData(0x0a0a, 1234)]
        [InlineData(0x8, 1)]
        [InlineData((int) SettingIdentifier.SettingsEnablePush, 1)]
        [InlineData((int) SettingIdentifier.SettingsEnablePush, 0)]
        [InlineData((int) SettingIdentifier.SettingsMaxConcurrentStreams, 50)]
        public async Task Settings_IsAcknowledged_WhateverItHolds(int identifier, int value)
        {
            var payload = new byte[6];

            BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort) identifier);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(2), (uint) value);

            Assert.Equal(1, await CountAcknowledgements(BuildFrame(H2FrameType.Settings, HeaderFlags.None, payload)));
        }

        [Fact]
        public async Task EachSettings_IsAcknowledgedOnce()
        {
            var frames = new MemoryStream();

            frames.Write(BuildFrame(H2FrameType.Settings, HeaderFlags.None));
            frames.Write(H2FrameHelper.BuildSettingsFrame(
                (SettingIdentifier.SettingsMaxConcurrentStreams, 50),
                (SettingIdentifier.SettingsInitialWindowSize, 65536)));

            Assert.Equal(2, await CountAcknowledgements(frames.ToArray()));
        }

        [Fact]
        public async Task Acknowledgement_IsNotAcknowledged()
        {
            Assert.Equal(0, await CountAcknowledgements(H2FrameHelper.BuildSettingsAck()));
        }

        /// <summary>
        ///     A connection that follows the fingerprint of a client holds the acknowledgement
        ///     for its first request. When none comes, the acknowledgement is sent all the same.
        /// </summary>
        [Fact]
        public async Task WithAFingerprint_AndNoRequest_SettingsIsAcknowledgedLater()
        {
            using var pipe = new DuplexPipe();

            var baseStream = new RecomposedStream(pipe.ClientReadStream, pipe.ClientWriteStream);
            var authority = new Authority("test.local", 443, true);
            var setting = new H2StreamSetting { Fingerprint = H2Fingerprint.Default };

            var pool = new H2ConnectionPool(
                baseStream, setting, authority,
                new Connection(authority, new TestIdProvider()), onConnectionFaulted: _ => { });

            pool.Init();

            await ReadExactlyAsync(pipe.ServerReadStream, new byte[H2Constants.Preface.Length]);

            await pipe.ServerWriteStream.WriteAsync(BuildFrame(H2FrameType.Settings, HeaderFlags.None));
            await pipe.ServerWriteStream.WriteAsync(BuildFrame(H2FrameType.Ping, HeaderFlags.None, new byte[8]));
            await pipe.ServerWriteStream.FlushAsync();

            var order = new List<H2FrameType>();

            while (order.Count < 2) {
                var header = await ReadFrameAsync(pipe.ServerReadStream).WaitAsync(TimeSpan.FromSeconds(10));

                if (header.Flags.HasFlag(HeaderFlags.Ack))
                    order.Add(header.BodyType);
            }

            Assert.Equal(new[] { H2FrameType.Ping, H2FrameType.Settings }, order);

            await pool.DisposeAsync();
        }

        private static async Task<int> CountAcknowledgements(byte[] frames)
        {
            using var pipe = new DuplexPipe();

            var baseStream = new RecomposedStream(pipe.ClientReadStream, pipe.ClientWriteStream);
            var authority = new Authority("test.local", 443, true);

            var pool = new H2ConnectionPool(
                baseStream, new H2StreamSetting(), authority,
                new Connection(authority, new TestIdProvider()), onConnectionFaulted: _ => { });

            pool.Init();

            await ReadExactlyAsync(pipe.ServerReadStream, new byte[H2Constants.Preface.Length]);

            await pipe.ServerWriteStream.WriteAsync(frames);
            await pipe.ServerWriteStream.WriteAsync(BuildFrame(H2FrameType.Ping, HeaderFlags.None, new byte[8]));
            await pipe.ServerWriteStream.FlushAsync();

            var count = 0;

            for (;;) {
                var header = await ReadFrameAsync(pipe.ServerReadStream).WaitAsync(TimeSpan.FromSeconds(5));

                if (header.BodyType == H2FrameType.Ping)
                    break;

                if (header.BodyType == H2FrameType.Settings && header.Flags.HasFlag(HeaderFlags.Ack))
                    count++;
            }

            await pool.DisposeAsync();

            return count;
        }

        private static byte[] BuildFrame(H2FrameType type, HeaderFlags flags, byte[]? payload = null)
        {
            payload ??= Array.Empty<byte>();

            var frame = new byte[9 + payload.Length];

            H2Frame.Write(frame, payload.Length, type, flags, 0);
            payload.CopyTo(frame.AsSpan(9));

            return frame;
        }

        private static async Task<H2Frame> ReadFrameAsync(Stream stream)
        {
            var headerBytes = new byte[9];

            await ReadExactlyAsync(stream, headerBytes);

            var header = new H2Frame(headerBytes);

            await ReadExactlyAsync(stream, new byte[header.BodyLength]);

            return header;
        }

        private static async Task ReadExactlyAsync(Stream stream, byte[] destination)
        {
            var offset = 0;

            while (offset < destination.Length) {
                var read = await stream.ReadAsync(destination.AsMemory(offset));

                if (read == 0)
                    throw new EndOfStreamException();

                offset += read;
            }
        }
    }
}
