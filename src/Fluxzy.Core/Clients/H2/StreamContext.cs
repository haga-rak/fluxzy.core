// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fluxzy.Clients.H2
{
    internal class StreamContext
    {
        public StreamContext(
            int connectionId,
            Authority authority,
            H2StreamSetting setting,
            IHeaderEncoder headerEncoder,
            UpStreamChannel upStreamChannel,
            WindowSizeHolder overallWindowSizeHolder,
            ILogger? logger = null)
        {
            ConnectionId = connectionId;
            Authority = authority;
            Setting = setting;
            Fingerprint = setting.ResolveFingerprint();

            // What is announced is advisory for the remote. A fingerprint that announces less
            // than what fluxzy accepts does not make fluxzy refuse a response it would take.
            MaxHeaderListSize = Math.Max(Fingerprint.MaxHeaderListSize ?? 0, setting.Local.MaxHeaderListSize);
            HeaderEncoder = headerEncoder;
            UpStreamChannel = upStreamChannel;
            OverallWindowSizeHolder = overallWindowSizeHolder;
            Logger = logger ?? NullLogger.Instance;
        }

        public int ConnectionId { get; }

        public Authority Authority { get; }

        public H2StreamSetting Setting { get; }

        /// <summary>
        ///     What the connection announced when it opened. Taken once: later changes of
        ///     <see cref="Setting" /> do not reach the remote.
        /// </summary>
        public H2Fingerprint Fingerprint { get; }

        /// <summary>
        ///     The largest header list accepted from the remote: the announced value, or the
        ///     local limit when none is announced.
        /// </summary>
        public int MaxHeaderListSize { get; }

        public IHeaderEncoder HeaderEncoder { get; }

        public UpStreamChannel UpStreamChannel { get; }

        public WindowSizeHolder OverallWindowSizeHolder { get; }

        public ILogger Logger { get; }
    }
}
