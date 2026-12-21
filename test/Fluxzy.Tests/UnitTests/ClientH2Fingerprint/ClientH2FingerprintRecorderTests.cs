// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;
using Fluxzy.Core;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientH2Fingerprint
{
    public class ClientH2FingerprintRecorderTests
    {
        private static readonly H2PseudoHeaderOrder Masp = H2PseudoHeaderOrder.Parse("m,a,s,p");

        private static H2FrameReadResult Settings(HeaderFlags flags, params (ushort Identifier, uint Value)[] settings)
        {
            var body = new byte[settings.Length * 6];

            for (var i = 0; i < settings.Length; i++) {
                BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(i * 6), settings[i].Identifier);
                BinaryPrimitives.WriteUInt32BigEndian(body.AsSpan(i * 6 + 2), settings[i].Value);
            }

            return new H2FrameReadResult(new H2Frame(body.Length, H2FrameType.Settings, flags, 0), body);
        }

        private static (ClientH2FingerprintRecorder Recorder, DownstreamConnectionState State) Create()
        {
            var state = new DownstreamConnectionState();

            return (new ClientH2FingerprintRecorder(state), state);
        }

        [Fact]
        public void Everything_Sent_Up_To_The_First_Request_Is_In_The_Fingerprint()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.None, (1, 65536), (4, 131072), (5, 16384)));
            recorder.OnConnectionWindowUpdate(12517377);
            recorder.OnPriority(3, false, 0, 200);
            recorder.OnPriority(9, false, 7, 0);
            recorder.OnPriority(5, true, 3, 255);
            recorder.OnRequestHeaders(15, new H2StreamPriority(42));

            Assert.Null(state.ClientH2Fingerprint);

            recorder.Complete(H2PseudoHeaderOrder.Parse("m,p,a,s"));

            var expected = H2Fingerprint.Parse(
                "1:65536;4:131072;5:16384|12517377|3:0:0:201,9:0:7:1,5:1:3:256|m,p,a,s", new H2StreamPriority(42), 15);

            Assert.Equal(expected, state.ClientH2Fingerprint);
            Assert.Equal(expected.AkamaiText, state.ClientH2Fingerprint!.AkamaiText);
        }

        [Fact]
        public void Settings_Keep_Their_Order_Unknown_Identifiers_And_Large_Values()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.None, (4, 4294967295), (60042, 678860191), (2, 0), (4, 7)));
            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Equal("4:4294967295;60042:678860191;2:0;4:7|0|0|m,a,s,p", state.ClientH2Fingerprint!.AkamaiText);
            Assert.Null(state.ClientH2Fingerprint.HeadersPriority);
        }

        [Fact]
        public void Only_The_First_Settings_Frame_And_The_First_Window_Update_Count()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.Ack));
            recorder.OnSettings(Settings(HeaderFlags.None, (3, 100)));
            recorder.OnSettings(Settings(HeaderFlags.None, (4, 1)));
            recorder.OnConnectionWindowUpdate(1000);
            recorder.OnConnectionWindowUpdate(2000);
            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Equal("3:100|1000|0|m,a,s,p", state.ClientH2Fingerprint!.AkamaiText);
        }

        [Fact]
        public void An_Empty_Settings_Frame_Is_A_Fingerprint_Without_Settings()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.None));
            recorder.OnSettings(Settings(HeaderFlags.None, (4, 1)));
            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Equal("|0|0|m,a,s,p", state.ClientH2Fingerprint!.AkamaiText);
        }

        [Fact]
        public void The_Request_That_Completes_Is_The_Last_One_Announced()
        {
            var (recorder, state) = Create();

            // A first stream that was refused before its request was read.
            recorder.OnRequestHeaders(1, new H2StreamPriority(256, 0, true));
            recorder.OnRequestHeaders(3, null);
            recorder.Complete(Masp);

            Assert.Equal(3, state.ClientH2Fingerprint!.FirstStreamIdentifier);
            Assert.Null(state.ClientH2Fingerprint.HeadersPriority);
        }

        [Fact]
        public void More_Settings_Than_A_Fingerprint_Holds_Leave_It_Unset()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.None,
                Enumerable.Range(0, H2Fingerprint.MaxEntryCount + 1).Select(i => ((ushort) (100 + i), 1u)).ToArray()));

            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Null(state.ClientH2Fingerprint);
        }

        [Fact]
        public void More_Priority_Frames_Than_A_Fingerprint_Holds_Leave_It_Unset()
        {
            var (recorder, state) = Create();

            for (var i = 0; i <= H2Fingerprint.MaxEntryCount; i++) {
                recorder.OnPriority(3 + 2 * i, false, 0, 1);
            }

            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Null(state.ClientH2Fingerprint);
        }

        [Fact]
        public void As_Many_Settings_As_A_Fingerprint_Holds_Are_Read()
        {
            var (recorder, state) = Create();

            recorder.OnSettings(Settings(HeaderFlags.None,
                Enumerable.Range(0, H2Fingerprint.MaxEntryCount).Select(i => ((ushort) (100 + i), 1u)).ToArray()));

            recorder.OnRequestHeaders(1, null);
            recorder.Complete(Masp);

            Assert.Equal(H2Fingerprint.MaxEntryCount, state.ClientH2Fingerprint!.Settings.Count);
        }

        [Theory]
        [InlineData("m,a,s,p", ":method", ":authority", ":scheme", ":path")]
        [InlineData("m,p,a,s", ":method", ":path", ":authority", ":scheme")]
        [InlineData("m,s,a,p", ":method", ":scheme", ":authority", ":path")]
        [InlineData("a,m,p,s", ":authority", ":method", ":path", ":scheme")]
        [InlineData("p,s,a,m", ":path", ":scheme", ":authority", ":method")]
        // CONNECT has no scheme and no path: they come last.
        [InlineData("m,a,s,p", ":method", ":authority")]
        [InlineData("a,m,s,p", ":authority", ":method")]
        // A pseudo-header that is not one of the four, and one sent twice.
        [InlineData("m,s,a,p", ":method", ":scheme", ":authority", ":path", ":protocol")]
        [InlineData("m,s,p,a", ":method", ":protocol", ":scheme", ":method", ":path", ":authority")]
        [InlineData("m,s,p,a")]
        public void The_Order_Of_The_Pseudo_Headers_Is_Read_From_The_Fields(string expected, params string[] names)
        {
            var fields = names.Select(n => new HeaderField(n, "v"))
                              .Append(new HeaderField("user-agent", "test"))
                              .ToList();

            Assert.Equal(expected, HPackDecoder.ReadPseudoHeaderOrder(fields).ToString());
        }

        [Fact]
        public void A_Pseudo_Header_After_A_Regular_Header_Is_Not_Read()
        {
            var fields = new List<HeaderField> {
                new(":path", "/"), new("user-agent", "test"), new(":authority", "a"), new(":method", "GET")
            };

            Assert.Equal("p,m,s,a", HPackDecoder.ReadPseudoHeaderOrder(fields).ToString());
        }

        [Fact]
        public void A_Rule_Set_Collects_Only_When_A_Rule_Reads_The_Fingerprint()
        {
            static bool Reads(params Rule[] rules)
            {
                return new PartitionedRules(rules).ReadsClientH2Fingerprint;
            }

            var plain = new Rule(new AddRequestHeaderAction("a", "b"), AnyFilter.Default);

            Assert.False(Reads());
            Assert.False(Reads(plain));
            Assert.False(Reads(new Rule(new ClientH2FingerprintUndeclaredReaderAction(), AnyFilter.Default)));

            Assert.True(Reads(plain, new Rule(new ClientH2FingerprintProbeAction(), AnyFilter.Default)));

            Assert.True(Reads(new Rule(new AddRequestHeaderAction("a", "b"), new ClientH2FingerprintProbeFilter())));

            Assert.True(Reads(new Rule(
                new AddRequestHeaderAction("a", "b"),
                new FilterCollection(AnyFilter.Default,
                    new FilterCollection(new ClientH2FingerprintProbeFilter())))));
        }

        [Fact]
        public void The_Collector_Binds_The_Builder_Only_When_It_Is_Enabled()
        {
            var enabled = false;
            var collector = new ClientH2FingerprintCollector(() => enabled);

            IExchangeContextBuilder inner = new ExchangeContextBuilder(
                ProxyRuntimeSetting.CreateDefault);

            var builder = inner;

            Assert.Null(collector.Begin(ref builder));
            Assert.Same(inner, builder);

            enabled = true;

            Assert.NotNull(collector.Begin(ref builder));

            var bound = Assert.IsType<ConnectionBoundExchangeContextBuilder>(builder);

            // A builder that is already bound keeps its state: the one of the TLS fingerprint.
            var again = builder;

            Assert.NotNull(collector.Begin(ref again));
            Assert.Same(bound, again);
        }
    }
}
