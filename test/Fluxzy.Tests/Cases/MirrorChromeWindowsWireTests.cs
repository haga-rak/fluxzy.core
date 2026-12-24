// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Tests._Fixtures;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The frames Chrome 158 (Windows) sent to https://localhost:9443 on one connection: a
    ///     navigation, the request for the icon of the page that Chrome made by itself, then
    ///     a fetch GET and a fetch POST with a body of one byte.
    /// </summary>
    public class MirrorChromeWindowsWireTests : MirrorChromeWireTestsBase
    {
        private const string Settings =
            "000018040000000000000100010000000200000000000400600000000600040000";

        private const string WindowUpdate =
            "00000408000000000000ef0001";

        private const string Navigation =
            "0001d901250000000180000000ff82418aa0e41d139d09b8fb4d3387048562535884ff40874148b1275ad1ffb8fe6f4f" +
            "61e935b4ff3f7de0fe42dbdfcfd29fce93a57858bb60ea93f9fbef07f226bf9fa53f9c473cd4154bd3d87a4bfcfdf783" +
            "f90b6f7f3f408b4148b1275ad1ad49e33505023f30408d4148b1275ad1ad5d034ca7b29f88fe791aa90fe11fcf4092b6" +
            "b9ac1c8558d520a4b6c2ad617b5a54251f01317adbd07f66a281b0dae053fae46aa43f8429a77a8102e0fb5391aa71af" +
            "b53cb8d7f6a435d74179163cc64b0db2eaecb8a7f59b1efd19fe94a0dd4aa62293a9ffb5319472505422f4f61e92b016" +
            "de5c0b817029b8728ec330db2eaecb9f53ec497ca589d34d1f43aeba0c41a4c7a98f33a69a3fdf9a68fa1d75d0620d26" +
            "3d4c79a68fbed00177fe8d48e62b1d3cd1f46a4731581f734bf46a473158f058ebfa352398ac0ebaa6faf963e7efb400" +
            "5defa1d75d0620d263d4c20d35459162f924e3aa62fdf782367efb4005dd408a4148b4a549275906497f83a8f517408a" +
            "4148b4a549275a93c85f86a87dcd30d25f408a4148b4a549275ad416cf023f31408a4148b4a549275a42a13f8690e4b6" +
            "92d49f50929bd9abfa5242cb40d25fa523b3e94f684c9f518b2d4b70ddf45abefb4005df4086aec31ec327d785b6007d" +
            "286f";

        private const string SettingsAck =
            "000000040100000000";

        private const string Favicon =
            "00008c01250000000380000000db82cb8704896251f7310f52e621ffc8c6cac953b9352398ac74f347d1a91cc5607dcd" +
            "2fd1a91cc563c163afe8d48e62b03aea9be8d48e62b08ef37fbf34d1f46a473158f9faf963e7efb4005def7f068840e9" +
            "2ac7b0d31aaf7f0685a8eb10f6237f0584352398bf73949d29ad1718628390744e7426e3ed34cb129ac427c5c47f0485" +
            "b600fd286f";

        private const string FetchGet =
            "00002e01250000000580000000db82d1870489610521ea93fcf3007fceccd0cf53032a2f2ac37f038321ec477f03842d" +
            "35a7d7c2c9c8c1";

        private const string FetchPost =
            "00004a01240000000780000000db83d487048561339ac93f5c0131d2d0d45f92497ca58ae819aafb24e3b1054c1c37e1" +
            "59efd4c240853d8698d57f909d29ad1718628390744e7426e3ed34cfc8c2c1c5cccbc4";

        private const string FetchPostBody =
            "00000100010000000761";

        private static readonly H2WireFrame[] Frames =
            new[] {
                    Settings, WindowUpdate, Navigation, SettingsAck, Favicon, FetchGet, FetchPost, FetchPostBody
                }
                .Select(H2WireFrame.Parse).ToArray();

        internal override H2WireFrame[] Chrome => Frames;

        internal override Task<IReadOnlyList<H2WireFrame>> SendAsChrome()
        {
            return H2WireReplay.Send(
                Frames[3],
                (Frames.Take(3).ToArray(), 1),
                (new[] { Frames[4] }, 3),
                (new[] { Frames[5] }, 5),
                (new[] { Frames[6], Frames[7] }, 7));
        }
    }
}
