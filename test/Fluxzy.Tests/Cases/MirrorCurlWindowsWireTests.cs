// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The frames curl 8.19 (Windows, nghttp2 1.68) sent.
    /// </summary>
    public class MirrorCurlWindowsWireTests : MirrorCurlWireTestsBase
    {
        protected override string Request =>
            "0000240105000000018287418aa0e41d139d09b8fb4d33048562535884ff7a8825b650c3cb85f5c153032a2f2a";
    }
}
