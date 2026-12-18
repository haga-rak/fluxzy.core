// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.CommandLine;
using System.IO;
using System.Text;
using System.Text.Json;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Readers;
using Fluxzy.Writers;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Prints each exchange of a running proxy as one JSON line once it is complete,
    /// with the schema of dissect --ndjson.
    /// </summary>
    internal sealed class LiveExchangeWriter : IDisposable
    {
        private readonly RealtimeArchiveWriter _writer;
        private readonly IConsole _console;
        private readonly Stream? _standardOutput;
        private readonly IArchiveReader? _archiveReader;
        private readonly ConcurrentDictionary<int, ConnectionInfo> _connections = new();
        private readonly object _outputLock = new();

        /// <param name="proxy"></param>
        /// <param name="console"></param>
        /// <param name="dumpDirectory">
        /// Where the session is archived, null when it is not. Body lengths are read from there.
        /// </param>
        public LiveExchangeWriter(Proxy proxy, IConsole console, string? dumpDirectory)
        {
            _writer = proxy.Writer;
            _console = console;

            // Bytes are written as they are, whatever the encoding of the console
            _standardOutput = console is OutputConsole ? null : Console.OpenStandardOutput();

            // Sizes are read once per exchange, when it is complete: nothing to cache
            _archiveReader = dumpDirectory == null ? null : new DirectoryArchiveReader(dumpDirectory, false);

            _writer.ConnectionUpdated += OnConnectionUpdated;
            _writer.ExchangeUpdated += OnExchangeUpdated;
        }

        private void OnConnectionUpdated(object? sender, ConnectionUpdateEventArgs e)
        {
            _connections[e.Connection.Id] = e.Connection;
        }

        private void OnExchangeUpdated(object? sender, ExchangeUpdateEventArgs e)
        {
            if (e.UpdateType != ArchiveUpdateType.AfterResponse) {
                return;
            }

            try {
                _connections.TryGetValue(e.ExchangeInfo.ConnectionId, out var connection);

                var model = ExchangeJsonModel.Create(e.ExchangeInfo, connection, _archiveReader);
                var line = JsonSerializer.Serialize(model, DissectJsonOptions.Compact) + "\n";

                lock (_outputLock) {
                    if (_standardOutput == null) {
                        _console.Out.Write(line);
                    }
                    else {
                        _standardOutput.Write(Encoding.UTF8.GetBytes(line));
                        _standardOutput.Flush();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException) {
                // The reader of stdout is gone, the capture goes on
            }
        }

        public void Dispose()
        {
            _writer.ConnectionUpdated -= OnConnectionUpdated;
            _writer.ExchangeUpdated -= OnExchangeUpdated;

            _standardOutput?.Dispose();
            (_archiveReader as IDisposable)?.Dispose();
        }
    }
}
