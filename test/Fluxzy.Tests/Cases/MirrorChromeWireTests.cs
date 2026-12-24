// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Tests._Fixtures;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The frames Chrome 159 (Linux) sent to https://localhost:9443 on one connection: a
    ///     navigation, then a fetch GET and a fetch POST with a body of one byte.
    /// </summary>
    public class MirrorChromeWireTests : MirrorChromeWireTestsBase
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

        private static readonly H2WireFrame[] Frames =
            new[] { Settings, WindowUpdate, Navigation, SettingsAck, FetchGet, FetchPost, FetchPostBody }
                .Select(H2WireFrame.Parse).ToArray();

        internal override H2WireFrame[] Chrome => Frames;

        internal override Task<IReadOnlyList<H2WireFrame>> SendAsChrome()
        {
            return H2WireReplay.Send(
                Frames[3],
                (Frames.Take(3).ToArray(), 1),
                (new[] { Frames[4] }, 3),
                (new[] { Frames[5], Frames[6] }, 5));
        }
    }
}
