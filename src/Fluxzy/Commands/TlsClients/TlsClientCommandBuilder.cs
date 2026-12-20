// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// fluxzy tls-client: what the database of TLS clients knows, and what to add to it. A
    /// TLS client is known by the JA4 of its ClientHello: `TlsClientNameFilter` selects
    /// exchanges on the name the database gives to it.
    /// </summary>
    public class TlsClientCommandBuilder
    {
        private const string Unknown = "(unknown)";

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("tls-client",
                "See the TLS fingerprint (JA4) of clients, and what the database of known TLS clients says of them");

            command.AddCommand(BuildListenCommand(cancellationToken));
            command.AddCommand(BuildScanCommand());
            command.AddCommand(BuildListCommand());
            command.AddCommand(BuildLookupCommand());

            return command;
        }

        private static Option<bool> CreateJsonOption(string description)
        {
            return new Option<bool>(new[] { "--json", "-j" }, () => false, description);
        }

        private static void AddDatabaseOptions(Command command)
        {
            command.AddOption(StartCommandOptions.CreateTlsClientDatabaseOption());
            command.AddOption(StartCommandOptions.CreateNoBuiltInTlsClientsOption());
        }

        /// <summary>
        /// The database the options of the command ask for. Null when they cannot be
        /// honoured: the reason is on stderr and the exit code is set.
        /// </summary>
        private static TlsClientDatabase? ReadDatabase(InvocationContext context)
        {
            var file = context.Value<FileInfo?>("tls-client-db");
            var noBuiltIn = context.Value<bool>("no-builtin-tls-clients");

            if (file == null) {
                if (!noBuiltIn) {
                    return TlsClientDatabase.BuiltIn;
                }

                return Fail<TlsClientDatabase>(context, "--no-builtin-tls-clients needs --tls-client-db");
            }

            try {
                return new TlsClientDatabaseFile(file, !noBuiltIn).Load();
            }
            catch (Exception ex) when (TlsClientDatabaseFile.IsLoadError(ex)) {
                return Fail<TlsClientDatabase>(context, $"Error while reading tls-client-db : {ex.Message}");
            }
        }

        private static T? Fail<T>(InvocationContext context, string message, int exitCode = 1)
            where T : class
        {
            context.Console.Error.Write(message + "\n");
            context.ExitCode = exitCode;

            return null;
        }

        private static void WriteJson(IConsole console, object value, bool indented)
        {
            console.Out.Write(JsonSerializer.Serialize(
                value, indented ? DissectJsonOptions.Indented : DissectJsonOptions.Compact) + "\n");
        }

        private static object ToJson(TlsClientEntry entry)
        {
            return new { entry.Ja4, entry.Name, entry.Platform, entry.Version };
        }

        private static IEnumerable<object> ToJsonClients(IEnumerable<TlsClientEntry> entries)
        {
            return entries.Select(e => (object) new { e.Name, e.Platform, e.Version });
        }

        private static string Labels(IReadOnlyCollection<TlsClientEntry> entries)
        {
            return entries.Count == 0 ? Unknown : string.Join(", ", entries.Select(e => e.Label));
        }

        private static Command BuildListCommand()
        {
            var command = new Command("list",
                "Print the known TLS clients, one `ja4;name;platform;version` per line: the output is a file " +
                "that --tls-client-db reads");

            var searchOption = new Option<string?>(
                "--search", "Keep the clients whose fingerprint, name, platform or version contains this text");

            command.AddOption(searchOption);
            command.AddOption(CreateJsonOption("Output as JSON"));
            AddDatabaseOptions(command);

            command.SetHandler(context => {
                var database = ReadDatabase(context);

                if (database == null) {
                    return;
                }

                var search = context.ParseResult.GetValueForOption(searchOption);

                var entries = database.Entries
                                      .Where(e => search == null
                                                  || e.ToLine().Contains(search, StringComparison.OrdinalIgnoreCase))
                                      .ToList();

                if (context.Value<bool>("json")) {
                    WriteJson(context.Console, entries.Select(ToJson), true);

                    return;
                }

                foreach (var entry in entries) {
                    context.Console.Out.Write(entry.ToLine() + "\n");
                }
            });

            return command;
        }

        private static Command BuildLookupCommand()
        {
            var command = new Command("lookup",
                "Tell what a JA4 says of its ClientHello and which known TLS clients send it. " +
                "The exit code is 1 when no known client sends it");

            var ja4Argument = new Argument<string>("ja4", "A JA4 fingerprint, as t13d1516h2_8daaf6152771_02713d6af862");

            command.AddArgument(ja4Argument);
            command.AddOption(CreateJsonOption("Output as JSON"));
            AddDatabaseOptions(command);

            command.SetHandler(context => {
                var database = ReadDatabase(context);

                if (database == null) {
                    return;
                }

                var ja4 = context.ParseResult.GetValueForArgument(ja4Argument).Trim().ToLowerInvariant();

                if (!Ja4Syntax.IsValid(ja4)) {
                    Fail<object>(context, $"`{ja4}` is not a JA4 fingerprint", 2);

                    return;
                }

                var description = Ja4Description.Read(ja4);
                var entries = database.Find(ja4);

                if (context.Value<bool>("json")) {
                    WriteJson(context.Console, new {
                        Ja4 = ja4,
                        description.Transport,
                        description.TlsVersion,
                        description.ServerName,
                        description.CipherSuites,
                        description.Extensions,
                        description.Alpn,
                        Clients = ToJsonClients(entries)
                    }, true);
                }
                else {
                    context.Console.Out.Write($"{ja4}\n{description}\n");

                    foreach (var label in entries.Count == 0 ? new[] { Unknown } : entries.Select(e => e.Label)) {
                        context.Console.Out.Write(label + "\n");
                    }
                }

                if (entries.Count == 0) {
                    context.ExitCode = 1;
                }
            });

            return command;
        }

        private static Command BuildScanCommand()
        {
            var command = new Command("scan",
                "List the TLS fingerprints of a capture: how many exchanges came with each JA4, the known " +
                "clients that send it and the User-Agent headers seen with it. A capture holds the JA4 of its " +
                "clients when it is made with --collect-fingerprint, or with a rule that reads the fingerprint");

            var inputArgument = new Argument<string>(
                "input-file-or-directory", "A fluxzy archive file or a dump directory");

            var unknownOption = new Option<bool>(
                "--unknown", () => false, "Keep the fingerprints that no known client sends");

            var suggestOption = new Option<bool>(
                "--suggest", () => false,
                "Print the entries the capture would add to the known clients, as lines of a file for " +
                "--tls-client-db. A client is named after its User-Agent header, which is what it says of " +
                "itself: read the lines before using them");

            command.AddArgument(inputArgument);
            command.AddOption(unknownOption);
            command.AddOption(suggestOption);
            command.AddOption(CreateJsonOption("Output as JSON"));
            AddDatabaseOptions(command);

            command.SetHandler(context => {
                var database = ReadDatabase(context);

                if (database == null) {
                    return;
                }

                var input = context.ParseResult.GetValueForArgument(inputArgument);
                var json = context.Value<bool>("json");
                var importedArchives = new List<ImportedArchive>();

                List<ScannedFingerprint> fingerprints;

                try {
                    var reader = ImportedArchive.OpenReader(input, importedArchives);

                    try {
                        fingerprints = TlsClientScan.Read(reader.ReadAllExchanges(), database);
                    }
                    finally {
                        (reader as IDisposable)?.Dispose();
                    }
                }
                catch (FileNotFoundException ex) {
                    Fail<object>(context, ex.Message);

                    return;
                }
                finally {
                    foreach (var importedArchive in importedArchives) {
                        importedArchive.Dispose();
                    }
                }

                if (fingerprints.Count == 0) {
                    context.Console.Error.Write(
                        "No exchange of this capture holds a JA4. Capture with --collect-fingerprint, or " +
                        "with a rule that reads the fingerprint, to have it.\n");
                }

                if (context.ParseResult.GetValueForOption(unknownOption)) {
                    fingerprints = fingerprints.Where(f => f.Clients.Count == 0).ToList();
                }

                if (context.ParseResult.GetValueForOption(suggestOption)) {
                    WriteSuggestions(context.Console, fingerprints, json);
                }
                else {
                    WriteFingerprints(context.Console, fingerprints, json);
                }
            });

            return command;
        }

        private static void WriteFingerprints(IConsole console, List<ScannedFingerprint> fingerprints, bool json)
        {
            if (json) {
                WriteJson(console, fingerprints.Select(f => new {
                    f.Ja4,
                    f.Exchanges,
                    Clients = ToJsonClients(f.Clients),
                    UserAgents = f.UserAgents.Select(u => new { u.Value, u.Exchanges })
                }), true);

                return;
            }

            var rows = fingerprints
                       .Select(f => (
                           Exchanges: f.Exchanges.ToString(), f.Ja4, Clients: Labels(f.Clients),
                           UserAgent: f.UserAgents.Count switch {
                               0 => string.Empty,
                               1 => f.UserAgents[0].Value,
                               _ => $"{f.UserAgents[0].Value} (+{f.UserAgents.Count - 1} more)"
                           }))
                       .ToList();

            if (rows.Count == 0) {
                return;
            }

            var exchangesWidth = rows.Max(r => r.Exchanges.Length);
            var clientsWidth = rows.Max(r => r.Clients.Length);

            foreach (var row in rows) {
                console.Out.Write(
                    ($"{row.Exchanges.PadLeft(exchangesWidth)}  {row.Ja4}  {row.Clients.PadRight(clientsWidth)}  " +
                     row.UserAgent).TrimEnd() + "\n");
            }
        }

        private static void WriteSuggestions(IConsole console, List<ScannedFingerprint> fingerprints, bool json)
        {
            var suggestions = TlsClientScan.Suggest(fingerprints);

            if (json) {
                WriteJson(console, suggestions.Select(s => new {
                    s.Entry.Ja4,
                    s.Entry.Name,
                    s.Entry.Platform,
                    s.Entry.Version,
                    s.Exchanges,
                    s.UserAgent
                }), true);

                return;
            }

            foreach (var suggestion in suggestions) {
                console.Out.Write(
                    $"# {suggestion.Exchanges} exchange(s), {OnOneLine(suggestion.UserAgent)}\n" +
                    $"{suggestion.Entry.ToLine()}\n");
            }

            // What cannot be named is still worth knowing about
            var named = suggestions.Select(s => s.Entry.Ja4).ToHashSet(StringComparer.Ordinal);

            foreach (var fingerprint in fingerprints.Where(f => f.Clients.Count == 0 && !named.Contains(f.Ja4))) {
                console.Out.Write(
                    $"# {fingerprint.Exchanges} exchange(s), no User-Agent header names the client of " +
                    $"{fingerprint.Ja4}\n");
            }
        }

        private static string OnOneLine(string value)
        {
            return value.Replace('\r', ' ').Replace('\n', ' ');
        }

        private static Command BuildListenCommand(CancellationToken cancellationToken)
        {
            var command = new Command("listen",
                "Answer TLS connections and print the fingerprint of each client that connects, once for " +
                "each JA4. A client needs no proxy setting: point it to https://<address>:<port>. It gets its " +
                "fingerprint as a text page, with a certificate of the fluxzy root authority. A client that " +
                "does not trust the certificate is printed too");

            var nameOption = new Option<string?>(
                "--name",
                "Name the clients that connect: each fingerprint is printed as the line " +
                "`ja4;name;platform;version` of a file for --tls-client-db");

            var platformOption = new Option<string?>("--platform", "With --name, the platform of the entry");

            var versionOption = new Option<string?>(
                "--client-version", "With --name, the version of the entry");

            var appendOption = new Option<FileInfo?>(
                "--append",
                "With --name, add each line to this file, which is created when it does not exist. A line " +
                "the file already has is not added again");

            var countOption = new Option<int?>(
                "--count", "Exit after this many different fingerprints");

            countOption.AddValidator(result => {
                if (result.GetValueOrDefault<int?>() is <= 0) {
                    result.ErrorMessage = "--count must be greater than 0";
                }
            });

            command.AddOption(StartCommandOptions.CreateListenInterfaceOption(44345));
            command.AddOption(nameOption);
            command.AddOption(platformOption);
            command.AddOption(versionOption);
            command.AddOption(appendOption);
            command.AddOption(countOption);
            command.AddOption(StartCommandOptions.CreateTimeoutOption());
            command.AddOption(CreateJsonOption("Print one JSON object per fingerprint (newline delimited)"));
            AddDatabaseOptions(command);

            command.SetHandler(async context => {
                var database = ReadDatabase(context);

                if (database == null) {
                    return;
                }

                var console = context.Console;
                var name = context.ParseResult.GetValueForOption(nameOption);
                var platform = context.ParseResult.GetValueForOption(platformOption);
                var version = context.ParseResult.GetValueForOption(versionOption);
                var appendFile = context.ParseResult.GetValueForOption(appendOption);
                var count = context.ParseResult.GetValueForOption(countOption);
                var timeout = context.Value<int?>("timeout");
                var json = context.Value<bool>("json");

                if (name == null && (platform != null || version != null || appendFile != null)) {
                    Fail<object>(context, "--platform, --client-version and --append need --name");

                    return;
                }

                // The name each client gets, when one is given
                Func<string, TlsClientEntry>? createEntry = name == null
                    ? null
                    : ja4 => new TlsClientEntry(ja4, name, platform, version);

                try {
                    // Fails now on a name that cannot be in a file, not at the first client
                    createEntry?.Invoke("t13d000000_000000000000_000000000000");

                    if (appendFile is { Exists: true }) {
                        TlsClientDatabase.Load(appendFile.FullName);
                    }
                }
                catch (Exception ex) when (ex is ArgumentException || TlsClientDatabaseFile.IsLoadError(ex)) {
                    Fail<object>(context, ex.Message);

                    return;
                }

                using var stopSource = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, context.GetCancellationToken());

                if (timeout != null) {
                    stopSource.CancelAfter(TimeSpan.FromSeconds(timeout.Value));
                }

                var seen = new ConcurrentDictionary<string, bool>(StringComparer.Ordinal);
                var outputLock = new object();

                void OnClient(ListenedClient client)
                {
                    var fingerprint = client.Fingerprint;

                    // Two connections of one client report it once
                    if (!seen.TryAdd(fingerprint.Ja4, true)) {
                        return;
                    }

                    var known = database.Find(fingerprint.Ja4);
                    var entry = createEntry?.Invoke(fingerprint.Ja4);

                    lock (outputLock) {
                        if (json) {
                            WriteJson(console, new {
                                fingerprint.Ja4,
                                fingerprint.Ja3,
                                fingerprint.Ja3Hash,
                                client.ServerName,
                                Alpn = fingerprint.AlpnProtocols,
                                client.UserAgent,
                                Clients = ToJsonClients(known),
                                Entry = entry?.ToLine()
                            }, false);
                        }
                        else if (entry != null) {
                            console.Out.Write(entry.ToLine() + "\n");
                        }
                        else {
                            console.Out.Write(
                                $"{fingerprint.Ja4}  {Labels(known)}  {client.UserAgent}".TrimEnd() + "\n");
                        }

                        if (entry != null) {
                            var others = known.Where(k => !k.Equals(entry)).ToList();

                            if (others.Count != 0) {
                                console.Error.Write(
                                    $"{fingerprint.Ja4} is also the fingerprint of {Labels(others)}\n");
                            }

                            if (appendFile != null) {
                                Append(console, appendFile, entry);
                            }
                        }
                    }

                    if (count != null && seen.Count >= count.Value) {
                        stopSource.Cancel();
                    }
                }

                var setting = FluxzySetting.CreateDefault();

                using var certificateProvider = new CertificateProvider(
                    setting.CaCertificate, new InMemoryCertificateCache());

                await using (var listener = new TlsClientListener(
                                 certificateProvider, client => Page(client, database), OnClient)) {
                    IReadOnlyList<IPEndPoint> endPoints;

                    try {
                        endPoints = listener.Start(context.Value<List<IPEndPoint>>("listen-interface"));
                    }
                    catch (SocketException ex) {
                        Fail<object>(context, $"Cannot listen : {ex.Message}");

                        return;
                    }

                    console.Error.Write(
                        $"Listening on {string.Join(", ", endPoints.Select(e => $"https://{e}"))}\n");

                    try {
                        await Task.Delay(-1, stopSource.Token);
                    }
                    catch (OperationCanceledException) {
                    }
                }
            });

            return command;
        }

        /// <summary>
        /// What a client reads when it asks the listener for a page
        /// </summary>
        private static string Page(ListenedClient client, TlsClientDatabase database)
        {
            var fingerprint = client.Fingerprint;

            return $"ja4: {fingerprint.Ja4}\n" +
                   $"ja3: {fingerprint.Ja3}\n" +
                   $"ja3 hash: {fingerprint.Ja3Hash}\n" +
                   $"known as: {Labels(database.Find(fingerprint.Ja4))}\n";
        }

        private static void Append(IConsole console, FileInfo file, TlsClientEntry entry)
        {
            try {
                var content = File.Exists(file.FullName) ? File.ReadAllText(file.FullName) : string.Empty;

                if (TlsClientDatabase.Parse(content).Entries.Contains(entry)) {
                    console.Error.Write($"{file.Name} already has {entry.ToLine()}\n");

                    return;
                }

                file.Directory?.Create();

                // A file that does not end with a line break would get the entry on its last line
                var separator = content.Length == 0 || content.EndsWith('\n') ? string.Empty : "\n";

                File.AppendAllText(file.FullName, separator + entry.ToLine() + "\n");

                console.Error.Write($"Added to {file.Name}\n");
            }
            catch (Exception ex) when (TlsClientDatabaseFile.IsLoadError(ex)) {
                console.Error.Write($"Not added to {file.Name} : {ex.Message}\n");
            }
        }
    }
}
