// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Core.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class TlsVectorReaderTests
    {
        [Fact]
        public void Integers_Are_Read_Big_Endian_In_Sequence()
        {
            var reader = new TlsVectorReader(new byte[] { 0x7F, 0x12, 0x34, 0xAB, 0xCD, 0xEF });

            Assert.True(reader.TryReadUInt8(out var u8));
            Assert.True(reader.TryReadUInt16(out var u16));
            Assert.True(reader.TryReadUInt24(out var u24));

            Assert.Equal(0x7F, u8);
            Assert.Equal(0x1234, u16);
            Assert.Equal(0xABCDEF, u24);
            Assert.True(reader.IsEmpty);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Integer_Read_Fails_When_Short_And_Leaves_Cursor(int available)
        {
            var reader = new TlsVectorReader(new byte[available]);

            if (available < 1)
                Assert.False(reader.TryReadUInt8(out _));

            if (available < 2)
                Assert.False(reader.TryReadUInt16(out _));

            Assert.False(reader.TryReadUInt24(out _));
            Assert.Equal(available, reader.Remaining);
        }

        [Fact]
        public void Bytes_Read_Exact_Length()
        {
            var reader = new TlsVectorReader(new byte[] { 1, 2, 3 });

            Assert.True(reader.TryReadBytes(3, out var value));
            Assert.Equal(new byte[] { 1, 2, 3 }, value.ToArray());
            Assert.True(reader.IsEmpty);
        }

        [Fact]
        public void Bytes_Read_Zero_Length_On_Empty_Reader()
        {
            var reader = new TlsVectorReader(ReadOnlySpan<byte>.Empty);

            Assert.True(reader.TryReadBytes(0, out var value));
            Assert.True(value.IsEmpty);
        }

        [Theory]
        [InlineData(4)]
        [InlineData(-1)]
        [InlineData(int.MaxValue)]
        [InlineData(int.MinValue)]
        public void Bytes_Read_Fails_On_Invalid_Length_And_Leaves_Cursor(int length)
        {
            var reader = new TlsVectorReader(new byte[] { 1, 2, 3 });

            Assert.False(reader.TryReadBytes(length, out var value));
            Assert.True(value.IsEmpty);
            Assert.Equal(3, reader.Remaining);
        }

        [Fact]
        public void Vector8_Reads_Payload_And_Advances_Past_It()
        {
            var reader = new TlsVectorReader(new byte[] { 0x02, 0xAA, 0xBB, 0xCC });

            Assert.True(reader.TryReadVector8(out var value));
            Assert.Equal(new byte[] { 0xAA, 0xBB }, value.ToArray());
            Assert.Equal(1, reader.Remaining);
        }

        [Fact]
        public void Vector8_Reads_Empty_Vector()
        {
            var reader = new TlsVectorReader(new byte[] { 0x00 });

            Assert.True(reader.TryReadVector8(out var value));
            Assert.True(value.IsEmpty);
            Assert.True(reader.IsEmpty);
        }

        [Fact]
        public void Vector8_Reads_Largest_Vector()
        {
            var data = new byte[256];
            data[0] = 0xFF;

            var reader = new TlsVectorReader(data);

            Assert.True(reader.TryReadVector8(out var value));
            Assert.Equal(255, value.Length);
            Assert.True(reader.IsEmpty);
        }

        [Theory]
        [InlineData(new byte[] { })]
        [InlineData(new byte[] { 0x01 })]
        [InlineData(new byte[] { 0x03, 0xAA, 0xBB })]
        public void Vector8_Fails_When_Short_And_Leaves_Cursor(byte[] data)
        {
            var reader = new TlsVectorReader(data);

            Assert.False(reader.TryReadVector8(out var value));
            Assert.True(value.IsEmpty);
            Assert.Equal(data.Length, reader.Remaining);
        }

        [Fact]
        public void Vector16_Reads_Payload_And_Advances_Past_It()
        {
            var reader = new TlsVectorReader(new byte[] { 0x00, 0x02, 0xAA, 0xBB, 0xCC });

            Assert.True(reader.TryReadVector16(out var value));
            Assert.Equal(new byte[] { 0xAA, 0xBB }, value.ToArray());
            Assert.Equal(1, reader.Remaining);
        }

        [Fact]
        public void Vector16_Reads_Empty_Vector()
        {
            var reader = new TlsVectorReader(new byte[] { 0x00, 0x00 });

            Assert.True(reader.TryReadVector16(out var value));
            Assert.True(value.IsEmpty);
            Assert.True(reader.IsEmpty);
        }

        [Fact]
        public void Vector16_Reads_Largest_Vector()
        {
            var data = new byte[2 + 65535];
            data[0] = 0xFF;
            data[1] = 0xFF;

            var reader = new TlsVectorReader(data);

            Assert.True(reader.TryReadVector16(out var value));
            Assert.Equal(65535, value.Length);
            Assert.True(reader.IsEmpty);
        }

        [Theory]
        [InlineData(new byte[] { })]
        [InlineData(new byte[] { 0x00 })]
        [InlineData(new byte[] { 0x00, 0x01 })]
        [InlineData(new byte[] { 0x00, 0x03, 0xAA, 0xBB })]
        [InlineData(new byte[] { 0xFF, 0xFF, 0xAA })]
        public void Vector16_Fails_When_Short_And_Leaves_Cursor(byte[] data)
        {
            var reader = new TlsVectorReader(data);

            Assert.False(reader.TryReadVector16(out var value));
            Assert.True(value.IsEmpty);
            Assert.Equal(data.Length, reader.Remaining);
        }

        [Fact]
        public void Failed_Read_Does_Not_Prevent_The_Next_One()
        {
            var reader = new TlsVectorReader(new byte[] { 0x05, 0xAA });

            Assert.False(reader.TryReadVector8(out _));
            Assert.True(reader.TryReadUInt16(out var value));
            Assert.Equal(0x05AA, value);
        }
    }
}
