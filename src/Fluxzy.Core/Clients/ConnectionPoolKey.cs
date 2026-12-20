// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Org.BouncyCastle.Tls;

namespace Fluxzy.Clients
{
    /// <summary>
    ///     Identifies the upstream connections that can serve an exchange: the authority, and how
    ///     fluxzy presents itself to that authority (TLS ClientHello, HTTP/2 connection preface).
    ///     Two exchanges with the same key are indistinguishable for the remote at connection
    ///     level, so they can share a connection. Two exchanges with different keys cannot.
    /// </summary>
    /// <remarks>
    ///     The key is a snapshot: it does not change when the settings it was built from are
    ///     modified afterwards, which an HTTP/2 pool does to its own settings.
    /// </remarks>
    internal readonly struct ConnectionPoolKey : IEquatable<ConnectionPoolKey>
    {
        private readonly TlsFingerPrint? _tlsFingerPrint;
        private readonly ClientHelloMirror? _clientHelloMirror;
        private readonly H2Announcement _h2Announcement;

        public ConnectionPoolKey(Authority authority, AdvancedTlsSettings? tlsSettings)
        {
            Authority = authority;

            if (!authority.Secure) {
                // Neither a ClientHello nor HTTP/2 on a plain connection.
                _tlsFingerPrint = null;
                _clientHelloMirror = null;
                _h2Announcement = H2Announcement.Default;

                return;
            }

            // A mirror that has nothing to send changes nothing to the connection. One that
            // does replaces the fingerprint, which then plays no part.
            _clientHelloMirror = tlsSettings?.ClientHelloMirror is { IsAvailable: true } mirror ? mirror : null;
            _tlsFingerPrint = _clientHelloMirror == null ? tlsSettings?.TlsFingerPrint : null;
            _h2Announcement = H2Announcement.From(tlsSettings?.H2StreamSetting);
        }

        public Authority Authority { get; }

        public static ConnectionPoolKey From(Exchange exchange)
        {
            return new ConnectionPoolKey(exchange.Authority, exchange.Context.AdvancedTlsSettings);
        }

        public bool Equals(ConnectionPoolKey other)
        {
            return Authority.Equals(other.Authority)
                   && _h2Announcement.Equals(other._h2Announcement)
                   // One mirror per client fingerprint: the same instance means the same client.
                   && ReferenceEquals(_clientHelloMirror, other._clientHelloMirror)
                   && SendsSameClientHello(_tlsFingerPrint, other._tlsFingerPrint);
        }

        public override bool Equals(object? obj)
        {
            return obj is ConnectionPoolKey other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(
                Authority,
                _tlsFingerPrint == null ? 0 : StringComparer.Ordinal.GetHashCode(_tlsFingerPrint.Ja3Flat),
                _clientHelloMirror == null ? 0 : RuntimeHelpers.GetHashCode(_clientHelloMirror),
                _h2Announcement.GetHashCode());
        }

        /// <summary>
        ///     Compares everything of a fingerprint that reaches the ClientHello.
        ///     <see cref="TlsFingerPrint.Equals(object)" /> only compares the JA3 text, which leaves
        ///     out GREASE, the signature algorithms and the key shares.
        /// </summary>
        private static bool SendsSameClientHello(TlsFingerPrint? left, TlsFingerPrint? right)
        {
            if (ReferenceEquals(left, right))
                return true;

            if (left is null || right is null)
                return false;

            return string.Equals(left.Ja3Flat, right.Ja3Flat, StringComparison.Ordinal)
                   && left.GreaseMode == right.GreaseMode
                   && SameGroups(left.EarlySharedGroups, right.EarlySharedGroups)
                   && SameSignatureAlgorithms(left.SignatureAndHashAlgorithms, right.SignatureAndHashAlgorithms);
        }

        private static bool SameGroups(int[]? left, int[]? right)
        {
            // Null means "derived from the supported groups", which an empty list does not.
            if (left is null || right is null)
                return left is null && right is null;

            return left.AsSpan().SequenceEqual(right);
        }

        private static bool SameSignatureAlgorithms(
            List<SignatureAndHashAlgorithm>? left, List<SignatureAndHashAlgorithm>? right)
        {
            if (left is null || right is null)
                return left is null && right is null;

            if (left.Count != right.Count)
                return false;

            for (var i = 0; i < left.Count; i++) {
                if (left[i].Hash != right[i].Hash
                    || left[i].Signature != right[i].Signature)
                    return false;
            }

            return true;
        }

        /// <summary>
        ///     What an upstream HTTP/2 connection announces when it opens: the SETTINGS frame and
        ///     the connection WINDOW_UPDATE that follows it.
        /// </summary>
        private readonly struct H2Announcement : IEquatable<H2Announcement>
        {
            private const int NotAnnounced = -1;

            public static readonly H2Announcement Default = Read(new H2StreamSetting());

            private readonly int _headerTableSize;
            private readonly int _enablePush;
            private readonly int _maxConcurrentStreams;
            private readonly int _initialWindowSize;
            private readonly int _maxFrameSize;
            private readonly int _maxHeaderListSize;
            private readonly int _connectionWindowSize;

            private H2Announcement(
                int headerTableSize, int enablePush, int maxConcurrentStreams, int initialWindowSize,
                int maxFrameSize, int maxHeaderListSize, int connectionWindowSize)
            {
                _headerTableSize = headerTableSize;
                _enablePush = enablePush;
                _maxConcurrentStreams = maxConcurrentStreams;
                _initialWindowSize = initialWindowSize;
                _maxFrameSize = maxFrameSize;
                _maxHeaderListSize = maxHeaderListSize;
                _connectionWindowSize = connectionWindowSize;
            }

            /// <summary>
            ///     No setting means the default one, as the pool builder creates it in that case.
            /// </summary>
            public static H2Announcement From(H2StreamSetting? setting)
            {
                return setting == null ? Default : Read(setting);
            }

            private static H2Announcement Read(H2StreamSetting setting)
            {
                // Same values as H2StreamSetting.GetAnnouncementSettings, without enumerating.
                var announced = setting.AdvertiseSettings;
                var local = setting.Local;

                return new H2Announcement(
                    announced.Contains(SettingIdentifier.SettingsHeaderTableSize)
                        ? setting.SettingsHeaderTableSize
                        : NotAnnounced,
                    announced.Contains(SettingIdentifier.SettingsEnablePush)
                        ? local.EnablePush ? 1 : 0
                        : NotAnnounced,
                    announced.Contains(SettingIdentifier.SettingsMaxConcurrentStreams)
                        ? local.SettingsMaxConcurrentStreams
                        : NotAnnounced,
                    announced.Contains(SettingIdentifier.SettingsInitialWindowSize)
                        ? local.WindowSize
                        : NotAnnounced,
                    announced.Contains(SettingIdentifier.SettingsMaxFrameSize)
                        ? local.MaxFrameSize
                        : NotAnnounced,
                    announced.Contains(SettingIdentifier.SettingsMaxHeaderListSize)
                        ? local.MaxHeaderListSize
                        : NotAnnounced,
                    // The connection WINDOW_UPDATE is computed from this value whether the
                    // initial window size is announced or not.
                    local.WindowSize);
            }

            public bool Equals(H2Announcement other)
            {
                return _headerTableSize == other._headerTableSize
                       && _enablePush == other._enablePush
                       && _maxConcurrentStreams == other._maxConcurrentStreams
                       && _initialWindowSize == other._initialWindowSize
                       && _maxFrameSize == other._maxFrameSize
                       && _maxHeaderListSize == other._maxHeaderListSize
                       && _connectionWindowSize == other._connectionWindowSize;
            }

            public override bool Equals(object? obj)
            {
                return obj is H2Announcement other && Equals(other);
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(
                    _headerTableSize, _enablePush, _maxConcurrentStreams, _initialWindowSize,
                    _maxFrameSize, _maxHeaderListSize, _connectionWindowSize);
            }
        }
    }
}
