// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.Threading.Tasks;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// The file of --tls-client-db: the TLS clients it adds to the ones shipped with fluxzy,
    /// or that it puts in their place.
    /// </summary>
    internal sealed class TlsClientDatabaseFile
    {
        private readonly FileInfo _file;
        private readonly bool _withBuiltIn;

        public TlsClientDatabaseFile(FileInfo file, bool withBuiltIn)
        {
            _file = file;
            _withBuiltIn = withBuiltIn;
        }

        public string Name => _file.Name;

        /// <summary>
        /// The database that --tls-client-db and --no-builtin-tls-clients ask for, on a
        /// command that declares both. Null when they cannot be honoured: the reason is on
        /// stderr and the exit code is set.
        /// </summary>
        public static TlsClientDatabase? FromOptions(InvocationContext context)
        {
            var file = context.Value<FileInfo?>("tls-client-db");
            var noBuiltIn = context.Value<bool>("no-builtin-tls-clients");

            string message;

            if (file == null) {
                if (!noBuiltIn) {
                    return TlsClientDatabase.BuiltIn;
                }

                message = "--no-builtin-tls-clients needs --tls-client-db";
            }
            else {
                try {
                    return new TlsClientDatabaseFile(file, !noBuiltIn).Load();
                }
                catch (Exception ex) when (IsLoadError(ex)) {
                    message = $"Error while reading tls-client-db : {ex.Message}";
                }
            }

            context.Console.Error.Write(message + "\n");
            context.ExitCode = 1;

            return null;
        }

        /// <summary>
        /// Declares --tls-client-db and --no-builtin-tls-clients on a command
        /// </summary>
        public static void AddOptions(Command command)
        {
            command.AddOption(StartCommandOptions.CreateTlsClientDatabaseOption());
            command.AddOption(StartCommandOptions.CreateNoBuiltInTlsClientsOption());
        }

        /// <summary>
        /// True for what <see cref="Load" /> throws when the file cannot be used
        /// </summary>
        public static bool IsLoadError(Exception exception)
        {
            return exception is FormatException or IOException or UnauthorizedAccessException;
        }

        /// <exception cref="FormatException">A line of the file is not an entry</exception>
        /// <exception cref="IOException">The file cannot be read</exception>
        /// <exception cref="UnauthorizedAccessException">The file cannot be read</exception>
        public TlsClientDatabase Load()
        {
            var loaded = TlsClientDatabase.Load(_file.FullName);

            return _withBuiltIn ? TlsClientDatabase.BuiltIn.With(loaded) : loaded;
        }

        /// <summary>
        /// Gives the file to a running proxy each time it changes. A file that cannot be
        /// used leaves the current entries in place.
        /// </summary>
        public IAsyncDisposable Watch(
            FluxzySetting setting, IStandardStreamWriter status, IStandardStreamWriter diagnostic)
        {
            return new FileChangeWatcher(_file, () => {
                try {
                    var database = Load();

                    setting.SetTlsClientDatabase(database);

                    status.WriteLine($"TLS clients reloaded from {Name} ({database.Entries.Count} known)");
                }
                catch (Exception ex) when (IsLoadError(ex)) {
                    diagnostic.WriteLine(
                        $"TLS client file not reloaded, the previous entries are kept : {ex.Message}");
                }
            });
        }
    }
}
