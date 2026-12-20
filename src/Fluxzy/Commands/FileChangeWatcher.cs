// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// Calls back each time a file has changed and its content is settled. A file that is
    /// gone is not a change.
    /// </summary>
    internal sealed class FileChangeWatcher : IAsyncDisposable
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

        private readonly FileInfo _file;
        private readonly Action _onChange;
        private readonly CancellationTokenSource _loopSource = new();
        private readonly Task _loop;

        public FileChangeWatcher(FileInfo file, Action onChange)
        {
            _file = new FileInfo(file.FullName);
            _onChange = onChange;
            _loop = Task.Run(Loop);
        }

        private (DateTime LastWrite, long Length)? ReadStamp()
        {
            _file.Refresh();

            return _file.Exists ? (_file.LastWriteTimeUtc, _file.Length) : null;
        }

        private async Task Loop()
        {
            var token = _loopSource.Token;
            var handledStamp = ReadStamp();
            var previousStamp = handledStamp;

            try {
                while (true) {
                    await Task.Delay(PollInterval, token);

                    var stamp = ReadStamp();

                    // An editor may truncate then write: wait until two readings agree before
                    // taking the file.
                    var settled = stamp != null && stamp == previousStamp;

                    previousStamp = stamp;

                    if (!settled || stamp == handledStamp) {
                        continue;
                    }

                    handledStamp = stamp;
                    _onChange();
                }
            }
            catch (OperationCanceledException) {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _loopSource.Cancel();

            await _loop;

            _loopSource.Dispose();
        }
    }
}
