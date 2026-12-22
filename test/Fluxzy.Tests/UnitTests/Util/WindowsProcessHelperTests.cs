// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Fluxzy.Utils.ProcessTracking;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Util
{
    public class WindowsProcessHelperTests
    {
        private static byte[] BuildTable(params (int LocalPort, int RemotePort, int Pid)[] rows)
        {
            var values = new int[1 + rows.Length * 6];
            values[0] = rows.Length;

            for (var i = 0; i < rows.Length; i++)
            {
                values[1 + i * 6 + 2] = BinaryPrimitives.ReverseEndianness((ushort)rows[i].LocalPort);
                values[1 + i * 6 + 4] = BinaryPrimitives.ReverseEndianness((ushort)rows[i].RemotePort);
                values[1 + i * 6 + 5] = rows[i].Pid;
            }

            return MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
        }

        [Theory]
        [InlineData(10000, 111)]
        [InlineData(8080, 222)]
        [InlineData(9999, null)]
        [InlineData(null, 111)]
        public void FindProcessIdInTable_SharedLocalPort(int? remotePort, int? expected)
        {
            var table = BuildTable((41394, 10000, 111), (41394, 8080, 222));

            Assert.Equal(expected, WindowsProcessHelper.FindProcessIdInTable(table, 41394, remotePort));
        }
    }
}
