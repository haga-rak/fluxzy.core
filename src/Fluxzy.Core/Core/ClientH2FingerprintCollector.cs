// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Encoder;

namespace Fluxzy.Core
{
    /// <summary>
    ///     Implemented by a filter or an action that reads
    ///     <see cref="ExchangeContext.ClientH2Fingerprint" />. While at least one active rule
    ///     holds such a filter or action, HTTP/2 is offered to clients and their fingerprint is
    ///     collected.
    /// </summary>
    internal interface IClientH2FingerprintConsumer
    {
    }

    /// <summary>
    ///     Decides, for each client connection that speaks HTTP/2, whether its fingerprint is
    ///     collected.
    /// </summary>
    internal sealed class ClientH2FingerprintCollector
    {
        private readonly Func<bool> _enabled;
        private readonly Func<bool> _offersH2;

        /// <param name="enabled">
        ///     Whether the fingerprint of a client that speaks HTTP/2 is collected. Asked when a
        ///     connection starts, so that rules updated at runtime are followed.
        /// </param>
        /// <param name="offersH2">
        ///     Whether HTTP/2 is to be offered to clients so that there is a fingerprint to
        ///     collect: when a rule reads it. When omitted, the same as <paramref name="enabled" />.
        /// </param>
        public ClientH2FingerprintCollector(Func<bool> enabled, Func<bool>? offersH2 = null)
        {
            _enabled = enabled;
            _offersH2 = offersH2 ?? enabled;
        }

        public static ClientH2FingerprintCollector Disabled { get; } = new(() => false);

        public bool Enabled => _enabled();

        /// <summary>
        ///     True while HTTP/2 has to be offered to clients, even without the ServeH2 option.
        /// </summary>
        public bool OffersH2 => _offersH2();

        /// <summary>
        ///     To call when a client connection turns out to speak HTTP/2, before its pipe is
        ///     created. Returns null when the fingerprint is not to be collected. Otherwise
        ///     <paramref name="contextBuilder" /> is bound to the state of the connection, where
        ///     the recorder puts the fingerprint, so that the exchanges of the connection get it.
        /// </summary>
        public ClientH2FingerprintRecorder? Begin(ref IExchangeContextBuilder contextBuilder)
        {
            if (!_enabled())
                return null;

            var state = (contextBuilder as ConnectionBoundExchangeContextBuilder)?.State;

            if (state == null) {
                state = new DownstreamConnectionState();
                contextBuilder = new ConnectionBoundExchangeContextBuilder(contextBuilder, state);
            }

            state.ClientHPackProfile ??= new HPackEncodingProfile();
            state.ClientStreamWindow ??= new H2ClientStreamWindow();

            return new ClientH2FingerprintRecorder(state);
        }
    }

    /// <summary>
    ///     Reads the fingerprint of one HTTP/2 client connection from what it sends up to its
    ///     first request: the first SETTINGS frame, the first WINDOW_UPDATE of the connection,
    ///     the PRIORITY frames, then the stream, the priority and the pseudo-header order of the
    ///     first request.
    ///     It is called from the loop that reads the frames of the connection, and only until
    ///     <see cref="Complete" />.
    /// </summary>
    internal sealed class ClientH2FingerprintRecorder
    {
        private readonly DownstreamConnectionState _state;
        private readonly List<H2SettingValue> _settings = new();

        private List<H2PriorityValue>? _priorities;
        private bool _settingsRead;
        private uint? _connectionWindowIncrement;
        private int _requestStream;
        private H2StreamPriority? _requestPriority;
        private bool _unreadable;

        public ClientH2FingerprintRecorder(DownstreamConnectionState state)
        {
            _state = state;
        }

        public HPackEncodingProfile? EncodingProfile => _state.ClientHPackProfile;

        public H2ClientStreamWindow? StreamWindow => _state.ClientStreamWindow;

        /// <summary>
        ///     Only the first SETTINGS frame counts: a later one is an update, not what the
        ///     client opens with.
        /// </summary>
        public void OnSettings(in H2FrameReadResult frame)
        {
            if (_settingsRead || (frame.Flags & HeaderFlags.Ack) != 0)
                return;

            _settingsRead = true;

            var index = 0;

            while (frame.TryReadNextSetting(out var setting, ref index)) {
                if (_settings.Count == H2Fingerprint.MaxEntryCount) {
                    _unreadable = true;

                    return;
                }

                _settings.Add(new H2SettingValue((ushort) setting.SettingIdentifier, unchecked((uint) setting.Value)));
            }
        }

        public void OnConnectionWindowUpdate(int increment)
        {
            _connectionWindowIncrement ??= (uint) Math.Max(0, increment);
        }

        /// <param name="rawWeight">The value the frame holds: the weight minus one</param>
        public void OnPriority(int streamIdentifier, bool exclusive, int streamDependency, byte rawWeight)
        {
            _priorities ??= new List<H2PriorityValue>();

            if (_priorities.Count == H2Fingerprint.MaxEntryCount || streamIdentifier < 1) {
                _unreadable = true;

                return;
            }

            _priorities.Add(new H2PriorityValue(
                streamIdentifier, new H2StreamPriority(rawWeight + 1, streamDependency, exclusive)));
        }

        /// <summary>
        ///     Called for each HEADERS frame that opens a stream. The last one before
        ///     <see cref="Complete" /> is the request that completes the fingerprint: the frames
        ///     of a header block follow each other.
        /// </summary>
        /// <param name="streamIdentifier"></param>
        /// <param name="priority">The priority the frame carries, if any</param>
        public void OnRequestHeaders(int streamIdentifier, H2StreamPriority? priority)
        {
            _requestStream = streamIdentifier;
            _requestPriority = priority;
        }

        /// <summary>
        ///     Called once the header block of the first request is decoded. The fingerprint is
        ///     left unset when the client sent more than a fingerprint holds.
        /// </summary>
        public void Complete(H2PseudoHeaderOrder pseudoHeaderOrder)
        {
            if (_unreadable || _requestStream < 1 || _requestStream % 2 == 0)
                return;

            _state.ClientH2Fingerprint = new H2Fingerprint(
                _settings, _connectionWindowIncrement ?? 0, pseudoHeaderOrder, _priorities, _requestPriority,
                _requestStream);
        }
    }
}
