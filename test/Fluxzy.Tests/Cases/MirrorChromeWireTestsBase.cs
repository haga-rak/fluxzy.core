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
    ///     What a remote receives, frame for frame, when the HTTP/2 fingerprint of Chrome is
    ///     mirrored. A class that inherits gives the frames one Chrome sent on one connection
    ///     to https://localhost:9443, to a server that behaves as
    ///     <see cref="H2TranscriptRecorder" /> does: it sends an empty SETTINGS frame as soon
    ///     as the TLS handshake is over and answers each request with 90 bytes.
    ///     A client sends these same bytes to fluxzy, in the same order, and each test compares
    ///     what fluxzy sends to the recorder with what Chrome sent to that server.
    ///     Nothing of the HTTP/2 writer of fluxzy is used on the client side, and the TLS
    ///     handshake is not part of the comparison.
    /// </summary>
    public abstract class MirrorChromeWireTestsBase
    {
        /// <summary>
        ///     The frames Chrome sent, in the order the server received them.
        /// </summary>
        internal abstract H2WireFrame[] Chrome { get; }

        /// <summary>
        ///     Sends to fluxzy what Chrome sent, in the order Chrome sent it, and returns the
        ///     frames the remote received.
        /// </summary>
        internal abstract Task<IReadOnlyList<H2WireFrame>> SendAsChrome();

        /// <summary>
        ///     Everything at once: the frames, their order and their bytes. The priority of a
        ///     request is compared for the first one only: fluxzy gives it to the requests that
        ///     follow, while Chrome gives a fetch another weight than a navigation.
        /// </summary>
        [Fact]
        public async Task The_Remote_Receives_Frame_For_Frame_What_Chrome_Sends()
        {
            var received = await SendAsChrome();

            Assert.Equal(Describe(WithoutLaterPriorities(Chrome)), Describe(WithoutLaterPriorities(received)));
        }

        [Fact]
        public async Task The_Connection_Opens_As_The_One_Of_Chrome()
        {
            var received = await SendAsChrome();

            Assert.Equal(Describe(Chrome.Take(3)), Describe(received.Take(3)));
        }

        /// <summary>
        ///     The header blocks, without the priority that precedes them in HEADERS.
        /// </summary>
        [Fact]
        public async Task Each_Request_Is_Compressed_As_Chrome_Compressed_It()
        {
            var received = await SendAsChrome();

            Assert.Equal(
                Requests(Chrome).Select(f => f.Payload.Substring(10)),
                Requests(received).Select(f => f.Payload.Substring(10)));
        }

        [Fact]
        public async Task Each_Request_Has_The_Flags_And_The_Stream_Chrome_Gave_It()
        {
            var received = await SendAsChrome();

            Assert.Equal(
                Requests(Chrome).Select(f => (f.Flags, f.Stream)),
                Requests(received).Select(f => (f.Flags, f.Stream)));
        }

        /// <summary>
        ///     Chrome sends its first request with the frames that open the connection, and
        ///     acknowledges the SETTINGS of the server afterwards, when a request waits for the
        ///     connection. That is the case here: fluxzy connects to the remote for a request.
        /// </summary>
        [Fact]
        public async Task The_Settings_Of_The_Remote_Are_Acknowledged_After_The_First_Request()
        {
            var received = await SendAsChrome();

            var acknowledgement = received.ToList().FindIndex(
                f => f.Type == H2FrameType.Settings && (f.Flags & (int) HeaderFlags.Ack) != 0);

            var firstRequest = received.ToList().FindIndex(f => f.Type == H2FrameType.Headers);

            Assert.True(acknowledgement >= 0, "No acknowledgement of the SETTINGS of the remote");
            Assert.True(firstRequest >= 0 && firstRequest < acknowledgement,
                $"Acknowledgement at {acknowledgement}, first request at {firstRequest}:\n{Describe(received)}");
        }

        [Fact]
        public async Task The_Settings_Of_The_Remote_Are_Acknowledged_Once()
        {
            var received = await SendAsChrome();

            Assert.Single(received,
                f => f.Type == H2FrameType.Settings && (f.Flags & (int) HeaderFlags.Ack) != 0);
        }

        /// <summary>
        ///     A few responses of 90 bytes are far from half the window Chrome opens: it sends
        ///     no WINDOW_UPDATE but the one that opens the connection.
        /// </summary>
        [Fact]
        public async Task No_Window_Update_Follows_A_Small_Response()
        {
            var received = await SendAsChrome();

            Assert.Equal(
                Describe(Chrome.Where(f => f.Type == H2FrameType.WindowUpdate)),
                Describe(received.Where(f => f.Type == H2FrameType.WindowUpdate)));
        }

        [Fact]
        public async Task The_Body_Of_A_Request_Is_Framed_As_Chrome_Framed_It()
        {
            var received = await SendAsChrome();

            Assert.Equal(
                Describe(Chrome.Where(f => f.Type == H2FrameType.Data)),
                Describe(received.Where(f => f.Type == H2FrameType.Data)));
        }

        private static IEnumerable<H2WireFrame> Requests(IEnumerable<H2WireFrame> frames)
        {
            return frames.Where(f => f.Type == H2FrameType.Headers);
        }

        private static IEnumerable<H2WireFrame> WithoutLaterPriorities(IEnumerable<H2WireFrame> frames)
        {
            var first = true;

            foreach (var frame in frames) {
                if (frame.Type != H2FrameType.Headers || (frame.Flags & (int) HeaderFlags.Priority) == 0) {
                    yield return frame;

                    continue;
                }

                yield return first ? frame : frame with { Payload = "__________" + frame.Payload.Substring(10) };

                first = false;
            }
        }

        private static string Describe(IEnumerable<H2WireFrame> frames)
        {
            return string.Join("\n", frames);
        }
    }
}
