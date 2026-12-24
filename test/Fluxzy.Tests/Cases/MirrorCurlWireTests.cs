// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     What a remote receives, frame for frame, when the HTTP/2 fingerprint of curl is
    ///     mirrored.
    ///     The frames below are the ones curl 8.18 (nghttp2 1.68) sent to https://localhost:9443
    ///     for one GET, to a server that behaves as <see cref="H2TranscriptRecorder" /> does.
    ///     curl announces a stream window of 65536 bytes in SETTINGS, then enlarges the stream
    ///     of its request with two WINDOW_UPDATE frames, sent with HEADERS: a remote that does
    ///     not get them can only send 65536 bytes at a time.
    ///     Here a client sends these same bytes to fluxzy and the test compares what fluxzy
    ///     sends to the recorder with what curl sent to that server. The GOAWAY curl ends with
    ///     is left out.
    /// </summary>
    public class MirrorCurlWireTests
    {
        private const string Settings =
            "000012040000000000000300000064000400010000000200000000";

        private const string WindowUpdate =
            "0000040800000000003e7f0001";

        private const string Request =
            "0000240105000000018287418aa0e41d139d09b8fb4d33048562535884ff7a8825b650c3cb85e5c153032a2f2a";

        private const string FirstStreamWindowUpdate =
            "000004080000000001009f0001";

        private const string SecondStreamWindowUpdate =
            "000004080000000001009f0001";

        private const string SettingsAck =
            "000000040100000000";

        private static readonly H2WireFrame[] Curl =
            new[] {
                Settings, WindowUpdate, Request, FirstStreamWindowUpdate, SecondStreamWindowUpdate, SettingsAck
            }.Select(H2WireFrame.Parse).ToArray();

        [Fact]
        public async Task The_Remote_Receives_Frame_For_Frame_What_Curl_Sends()
        {
            var received = await SendAsCurl();

            Assert.Equal(Describe(Curl), Describe(received));
        }

        [Fact]
        public async Task The_Stream_Of_A_Request_Is_Enlarged_As_Curl_Enlarges_It()
        {
            var received = await SendAsCurl();

            Assert.Equal(
                Describe(Curl.Where(f => f.Type == H2FrameType.WindowUpdate && f.Stream != 0)),
                Describe(received.Where(f => f.Type == H2FrameType.WindowUpdate && f.Stream != 0)));
        }

        /// <summary>
        ///     A WINDOW_UPDATE on a stream that HEADERS has not opened yet is a connection error.
        /// </summary>
        [Fact]
        public async Task The_Stream_Is_Enlarged_After_It_Is_Opened()
        {
            var received = (await SendAsCurl()).ToList();

            var request = received.FindIndex(f => f.Type == H2FrameType.Headers);
            var enlargement = received.FindIndex(f => f.Type == H2FrameType.WindowUpdate && f.Stream != 0);

            Assert.True(request >= 0 && request < enlargement, Describe(received));
        }

        private static string Describe(IEnumerable<H2WireFrame> frames)
        {
            return string.Join("\n", frames);
        }

        private static Task<IReadOnlyList<H2WireFrame>> SendAsCurl()
        {
            return H2WireReplay.Send(Curl[5], (Curl.Take(5).ToArray(), 1));
        }
    }
}
