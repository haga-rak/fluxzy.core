// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Writers;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Ends a capture session on its own: after a fixed duration, after a period without any
    /// exchange, or when the stop file shows up (see the stop command).
    /// </summary>
    internal sealed class SessionStopConditions : IAsyncDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

        private readonly TimeSpan? _timeout;
        private readonly TimeSpan? _idleTimeout;
        private readonly string? _stopFilePath;
        private readonly CancellationTokenSource _sessionSource;
        private readonly RealtimeArchiveWriter _writer;
        private readonly CancellationTokenSource _loopSource = new();
        private readonly ConcurrentDictionary<int, bool> _runningExchanges = new();
        private readonly Task _loop;

        private long _lastActivity = Stopwatch.GetTimestamp();

        public SessionStopConditions(
            Proxy proxy, CancellationTokenSource sessionSource,
            TimeSpan? timeout, TimeSpan? idleTimeout, string? stopFilePath)
        {
            _timeout = timeout;
            _idleTimeout = idleTimeout;
            _stopFilePath = stopFilePath;
            _sessionSource = sessionSource;
            _writer = proxy.Writer;

            if (_idleTimeout != null) {
                _writer.ExchangeUpdated += OnExchangeUpdated;
            }

            _loop = _timeout == null && _idleTimeout == null && _stopFilePath == null
                ? Task.CompletedTask
                : Task.Run(Loop);
        }

        /// <summary>
        /// What ended the session, null as long as none of the conditions is met
        /// </summary>
        public string? StopReason { get; private set; }

        public static string GetStopFilePath(string readyFilePath)
        {
            return readyFilePath + ".stop";
        }

        private void OnExchangeUpdated(object? sender, ExchangeUpdateEventArgs e)
        {
            if (e.UpdateType == ArchiveUpdateType.AfterResponse) {
                _runningExchanges.TryRemove(e.ExchangeInfo.Id, out _);
            }
            else {
                _runningExchanges[e.ExchangeInfo.Id] = true;
            }

            Interlocked.Exchange(ref _lastActivity, Stopwatch.GetTimestamp());
        }

        private async Task Loop()
        {
            var start = Stopwatch.GetTimestamp();
            var token = _loopSource.Token;

            try {
                while (!token.IsCancellationRequested && !_sessionSource.IsCancellationRequested) {
                    var reason = Evaluate(start);

                    if (reason != null) {
                        StopReason = reason;
                        _sessionSource.Cancel();

                        return;
                    }

                    await Task.Delay(PollInterval, token);
                }
            }
            catch (OperationCanceledException) {
            }
            catch (ObjectDisposedException) {
                // The session ended while this loop was about to cancel it
            }
        }

        private string? Evaluate(long start)
        {
            if (_timeout != null && Stopwatch.GetElapsedTime(start) >= _timeout) {
                return $"timeout of {_timeout.Value.TotalSeconds:0.###} s reached";
            }

            // An exchange in progress is not idleness, whatever the time its transfer takes
            if (_idleTimeout != null && _runningExchanges.IsEmpty
                                     && Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastActivity)) >= _idleTimeout) {
                return $"no exchange for {_idleTimeout.Value.TotalSeconds:0.###} s";
            }

            if (_stopFilePath != null && File.Exists(_stopFilePath)) {
                ExportedCertificateAuthority.TryDelete(_stopFilePath);

                return "stop requested";
            }

            return null;
        }

        public async ValueTask DisposeAsync()
        {
            _writer.ExchangeUpdated -= OnExchangeUpdated;
            _loopSource.Cancel();

            await _loop;

            _loopSource.Dispose();
        }
    }
}
