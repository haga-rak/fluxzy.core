// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Clients.H2
{
    /// <summary>
    ///     The WINDOW_UPDATE frames an HTTP/2 client sends on a stream it has just opened, to
    ///     receive more than the window it announced in SETTINGS: curl and Firefox announce a
    ///     small window and do so on every request. Learned from the first stream of a
    ///     connection that carries such frames, until the client is sent the body of a response.
    /// </summary>
    internal sealed class H2ClientStreamWindow
    {
        internal const int MaxIncrementCount = 4;

        private readonly object _gate = new();

        private volatile int[] _increments = Array.Empty<int>();
        private volatile bool _settled;
        private int _streamIdentifier;

        /// <summary>
        ///     The increments, in the order the client sent them. Empty when it sent none, or
        ///     none yet.
        /// </summary>
        public ReadOnlySpan<int> Increments => _increments;

        /// <summary>
        ///     False as long as the client may still send the frames that enlarge its window.
        /// </summary>
        public bool Settled => _settled;

        public void Observe(int streamIdentifier, int increment)
        {
            if (_settled || streamIdentifier < 1 || increment < 1)
                return;

            lock (_gate) {
                if (_settled)
                    return;

                if (_streamIdentifier == 0)
                    _streamIdentifier = streamIdentifier;

                if (_streamIdentifier != streamIdentifier || _increments.Length == MaxIncrementCount)
                    return;

                var increments = new int[_increments.Length + 1];

                _increments.CopyTo(increments, 0);
                increments[^1] = increment;

                _increments = increments;
            }
        }

        /// <summary>
        ///     From the body of a response on, a WINDOW_UPDATE gives back what was received.
        /// </summary>
        public void Settle()
        {
            if (_settled)
                return;

            lock (_gate) {
                _settled = true;
            }
        }
    }
}
