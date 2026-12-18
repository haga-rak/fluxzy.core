// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class PrefixedStreamTests
    {
        private static PrefixedStream Create(byte[] prefix, Stream inner, int extraCapacity = 16)
        {
            var rented = ArrayPool<byte>.Shared.Rent(prefix.Length + extraCapacity);
            prefix.CopyTo(rented, 0);

            return new PrefixedStream(inner, rented, prefix.Length);
        }

        private static async Task<byte[]> DrainAsync(Stream stream, int bufferLength)
        {
            using var output = new MemoryStream();
            var buffer = new byte[bufferLength];
            int read;

            while ((read = await stream.ReadAsync(buffer.AsMemory())) > 0) {
                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(64)]
        public async Task Prefix_Then_Inner_Are_Read_In_Order(int bufferLength)
        {
            await using var stream = Create(new byte[] { 1, 2, 3 }, new MemoryStream(new byte[] { 4, 5, 6, 7 }));

            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7 }, await DrainAsync(stream, bufferLength));
        }

        [Fact]
        public async Task A_Read_Never_Mixes_Prefix_And_Inner()
        {
            await using var stream = Create(new byte[] { 1, 2, 3 }, new MemoryStream(new byte[] { 4, 5 }));
            var buffer = new byte[64];

            Assert.Equal(3, await stream.ReadAsync(buffer.AsMemory()));
            Assert.Equal(2, await stream.ReadAsync(buffer.AsMemory()));
            Assert.Equal(0, await stream.ReadAsync(buffer.AsMemory()));
        }

        [Fact]
        public void Every_Read_Overload_Serves_The_Prefix()
        {
            using var stream = Create(new byte[] { 1, 2, 3, 4 }, new MemoryStream(new byte[] { 5, 6, 7, 8 }));
            var buffer = new byte[8];

            Assert.Equal(1, stream.Read(buffer, 0, 1));
            Assert.Equal(1, stream.Read(buffer.AsSpan(1, 1)));
            Assert.Equal(1, stream.ReadAsync(buffer, 2, 1, CancellationToken.None).Result);
            Assert.Equal(1, stream.ReadAsync(buffer.AsMemory(3, 1)).AsTask().Result);
            Assert.Equal(1, stream.Read(buffer, 4, 1));
            Assert.Equal(1, stream.Read(buffer.AsSpan(5, 1)));
            Assert.Equal(1, stream.ReadAsync(buffer, 6, 1, CancellationToken.None).Result);
            Assert.Equal(1, stream.ReadAsync(buffer.AsMemory(7, 1)).AsTask().Result);

            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }, buffer);
        }

        [Fact]
        public async Task Empty_Read_Does_Not_Consume_The_Prefix()
        {
            await using var stream = Create(new byte[] { 1, 2 }, new MemoryStream());

            Assert.Equal(0, await stream.ReadAsync(Memory<byte>.Empty));
            Assert.Equal(new byte[] { 1, 2 }, await DrainAsync(stream, 8));
        }

        [Fact]
        public async Task Empty_Prefix_Reads_From_Inner_Directly()
        {
            await using var stream = Create(Array.Empty<byte>(), new MemoryStream(new byte[] { 9 }));

            Assert.Equal(new byte[] { 9 }, await DrainAsync(stream, 8));
        }

        [Fact]
        public async Task Writes_Go_To_Inner_Whatever_Is_Left_Of_The_Prefix()
        {
            var inner = new MemoryStream();
            await using var stream = Create(new byte[] { 1, 2, 3 }, inner);

            stream.Write(new byte[] { 0xA0 }, 0, 1);
            stream.Write(new byte[] { 0xA1 }.AsSpan());
            await stream.WriteAsync(new byte[] { 0xA2 }, 0, 1, CancellationToken.None);
            await stream.WriteAsync(new byte[] { 0xA3 }.AsMemory());
            await stream.FlushAsync();
            stream.Flush();

            Assert.Equal(new byte[] { 0xA0, 0xA1, 0xA2, 0xA3 }, inner.ToArray());
            Assert.True(stream.CanRead);
            Assert.True(stream.CanWrite);
            Assert.False(stream.CanSeek);
        }

        [Fact]
        public void Dispose_Disposes_Inner()
        {
            var inner = new MemoryStream();
            var stream = Create(new byte[] { 1 }, inner);

            stream.Dispose();
            stream.Dispose();

            Assert.Throws<ObjectDisposedException>(() => inner.ReadByte());
        }

        [Fact]
        public async Task DisposeAsync_Disposes_Inner()
        {
            var inner = new MemoryStream();
            var stream = Create(new byte[] { 1 }, inner);

            await stream.DisposeAsync();

            Assert.Throws<ObjectDisposedException>(() => inner.ReadByte());
        }

        [Fact]
        public void Seeking_Is_Not_Supported()
        {
            using var stream = Create(new byte[] { 1 }, new MemoryStream());

            Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
            Assert.Throws<NotSupportedException>(() => stream.Length);
            Assert.Throws<NotSupportedException>(() => stream.Position);
            Assert.Throws<NotSupportedException>(() => stream.Position = 0);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(17)]
        public void Length_Outside_The_Buffer_Is_Refused(int length)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PrefixedStream(new MemoryStream(), new byte[16], length));
        }
    }
}
