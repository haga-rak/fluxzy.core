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
    ///     mirrored.
    ///     The frames below are the ones Chrome 159 (Linux) sent to https://localhost:9443 on
    ///     one connection: a navigation, then a fetch GET and a fetch POST with a body of one
    ///     byte. The server sent an empty SETTINGS frame as soon as the TLS handshake was over
    ///     and answered each request with 90 bytes, as <see cref="H2TranscriptRecorder" /> does.
    ///     Here a client sends these same bytes to fluxzy, in the same order, and the test
    ///     compares what fluxzy sends to the recorder with what Chrome sent to that server.
    ///     Nothing of the HTTP/2 writer of fluxzy is used on the client side, and the TLS
    ///     handshake is not part of the comparison.
    /// </summary>
    public class MirrorChromeWireTests
    {
        private const string Settings =
            "000018040000000000000100010000000200000000000400600000000600040000";

        private const string WindowUpdate =
            "00000408000000000000ef0001";

        private const string Navigation =
            "0001d001250000000180000000ff82418aa0e41d139d09b8fb4d3387048562535884ff40874148b1275ad1ffb8fe711c" +
            "f350552f4f61e92ff3f7de0fe42dbffcfd29fce93a5887fbbb60ea93f9fbef07f2f7f3f4a7f37a7b0f49ada7f9fbef07" +
            "f216dffe7f408b4148b1275ad1ad49e33505023f30408d4148b1275ad1ad5d034ca7b29f07224c696e7578224092b6b9" +
            "ac1c8558d520a4b6c2ad617b5a54251f01317ad3d07f66a281b0dae053fafc087ed4ce6aadf2a7979c89c6bfb521aeba" +
            "0bc8b1e632586d975765c53facd8f7e8cff4a506ea5531149d4ffda98ca39282a117a7b0f49580b6fae05c0b814dc394" +
            "761986d975765c53ec497ca589d34d1f43aeba0c41a4c7a98f33a69a3fdf9a68fa1d75d0620d263d4c79a68fbed00177" +
            "fe8d48e62b1d3cd1f46a4731581f734bf46a473158f058ebfa352398ac0ebaa6faf963e7efb4005defa1d75d0620d263" +
            "d4c20d35459162f924e3aa62fdf782367efb4005dd408a4148b4a549275906497f83a8f517408a4148b4a549275a93c8" +
            "5f86a87dcd30d25f408a4148b4a549275ad416cf023f31408a4148b4a549275a42a13f8690e4b692d49f50929bd9abfa" +
            "5242cb40d25fa523b3e94f684c9f518b2d4b70ddf45abefb4005df4086aec31ec327d785b6007d286f";

        private const string SettingsAck =
            "000000040100000000";

        private const string FetchGet =
            "00005401250000000380000000db82cb870489610521ea93fcf3007fc8c6cac953032a2f2a7f068840e92ac7b0d31aaf" +
            "7f068321ec477f05842d35a7d773949d29ad1718628390744e7426e3ed34cb129ac427c5c47f0485b600fd286f";

        private const string FetchPost =
            "00004a01240000000580000000db83d187048561339ac93f5c0131cfcdd15f92497ca58ae819aafb24e3b1054c1c37e1" +
            "59efd1c540853d8698d57f909d29ad1718628390744e7426e3ed34cfc5c4c3c2c9c8c1";

        private const string FetchPostBody =
            "00000100010000000561";

        private static readonly H2WireFrame[] Chrome =
            new[] { Settings, WindowUpdate, Navigation, SettingsAck, FetchGet, FetchPost, FetchPostBody }
                .Select(H2WireFrame.Parse).ToArray();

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
        ///     Three responses of 90 bytes are far from half the window Chrome opens: it sends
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

        /// <summary>
        ///     Sends to fluxzy what Chrome sent, in the order Chrome sent it, and returns the
        ///     frames the remote received.
        /// </summary>
        private static Task<IReadOnlyList<H2WireFrame>> SendAsChrome()
        {
            return H2WireReplay.Send(
                Chrome[3],
                (Chrome.Take(3).ToArray(), 1),
                (new[] { Chrome[4] }, 3),
                (new[] { Chrome[5], Chrome[6] }, 5));
        }
    }
}
