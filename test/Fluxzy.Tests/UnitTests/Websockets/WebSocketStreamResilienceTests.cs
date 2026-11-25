// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients;
using Fluxzy.Clients.H11;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Websockets
{
    /// <summary>
    ///     A <see cref="WebSocketStream" /> forwards what it reads and captures a copy of it.
    ///     These tests check that a failing capture never holds what is forwarded.
    ///     The amount of data is always above what the internal pipe keeps before it makes
    ///     the reading wait (64 KB).
    /// </summary>
    public class WebSocketStreamResilienceTests
    {
        [Fact]
        public async Task Capture_Goes_On_When_A_Message_Cannot_Be_Reported()
        {
            const int messageCount = 400;

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutConstants.Short));
            var input = new MemoryStream(BuildFrames(messageCount, 500));
            var reported = 0;

            await using (var stream = new WebSocketStream(input, ITimingProvider.Default, CancellationToken.None,
                             _ => {
                                 if (Interlocked.Increment(ref reported) == 1)
                                     throw new IOException("The exchange file is used by another process");
                             },
                             _ => throw new InvalidOperationException("Small messages are kept in memory"))) {
                await stream.CopyToAsync(Stream.Null, cts.Token);
            }

            Assert.Equal(messageCount, reported);
        }

        [Fact]
        public async Task Reading_Goes_On_When_The_Capture_Fails()
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutConstants.Short));
            using var gate = new ManualResetEventSlim();
            var input = new MemoryStream(BuildFrames(100, 4096));

            await using var stream = new WebSocketStream(input, ITimingProvider.Default, CancellationToken.None,
                _ => { },
                _ => {
                    gate.Wait(TimeSpan.FromSeconds(TimeoutConstants.Short));

                    throw new IOException("The content file cannot be created");
                });

            var copy = stream.CopyToAsync(Stream.Null, cts.Token);

            // The capture is held on the first message: the pipe fills up and the reading waits.
            Assert.NotSame(copy, await Task.WhenAny(copy, Task.Delay(250)));

            gate.Set();

            await copy;
        }

        /// <summary>
        ///     Unmasked binary frames, one per message
        /// </summary>
        private static byte[] BuildFrames(int count, int payloadLength)
        {
            const int headerLength = 4;

            var frames = new byte[count * (headerLength + payloadLength)];

            for (var i = 0; i < count; i++) {
                var frame = frames.AsSpan(i * (headerLength + payloadLength), headerLength + payloadLength);

                frame[0] = 0x82;
                frame[1] = 126;
                BinaryPrimitives.WriteUInt16BigEndian(frame.Slice(2), (ushort) payloadLength);
                frame.Slice(headerLength).Fill((byte) i);
            }

            return frames;
        }
    }
}
