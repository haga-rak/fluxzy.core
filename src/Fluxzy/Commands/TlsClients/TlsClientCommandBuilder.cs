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
using Fluxzy.Clients.H2;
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

        /// <summary>
        /// How long `listen` holds a connection that ended without a request before it prints it.
        /// A browser opens more connections than it uses and closes the spare ones as soon as one
        /// carries its request: that one tells more of the same client, and comes a moment later.
        /// </summary>
        private static readonly TimeSpan RequestlessClientDelay = TimeSpan.FromSeconds(1);

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("tls-client",
                "See the TLS fingerprint (JA4) and the HTTP/2 fingerprint of clients, and what the database of " +
                "known TLS clients says of them");

            command.AddCommand(BuildListenCommand(cancellationToken));
            command.AddCommand(BuildScanCommand());
            command.AddCommand(BuildListCommand());
            command.AddCommand(BuildLookupCommand());
            command.AddCommand(BuildMergeCommand());

            return command;
        }

        private static Option<bool> CreateJsonOption(string description)
        {
            return new Option<bool>(new[] { "--json", "-j" }, () => false, description);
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
            return new { entry.Ja4, entry.Name, entry.Platform, entry.Version, entry.H2Fingerprint };
        }

        private static IEnumerable<object> ToJsonClients(IEnumerable<TlsClientEntry> entries)
        {
            return entries.Select(e => (object) new { e.Name, e.Platform, e.Version, e.H2Fingerprint });
        }

        private static string Labels(IReadOnlyCollection<TlsClientEntry> entries)
        {
            return entries.Count == 0 ? Unknown : string.Join(", ", entries.Select(e => e.Label));
        }

        /// <summary>
        /// The clients known for a JA4 that are not known to send this HTTP/2 fingerprint: none
        /// when no HTTP/2 fingerprint is given
        /// </summary>
        private static List<TlsClientEntry> OnTlsAlone(TlsClientDatabase database, string ja4, string? h2Fingerprint)
        {
            var known = database.Find(ja4, h2Fingerprint);

            return database.Find(ja4).Where(e => !known.Contains(e)).ToList();
        }

        /// <summary>
        /// Who a client is, from both of its fingerprints. A client that sends the JA4 of a known
        /// client and not its HTTP/2 fingerprint is not that client: it is said to share its
        /// TLS fingerprint
        /// </summary>
        private static string Known(TlsClientDatabase database, string ja4, string? h2Fingerprint)
        {
            var known = database.Find(ja4, h2Fingerprint);

            if (known.Count != 0) {
                return Labels(known);
            }

            var onTlsAlone = OnTlsAlone(database, ja4, h2Fingerprint);

            return onTlsAlone.Count == 0
                ? Unknown
                : $"{Unknown}, the TLS fingerprint of {Labels(onTlsAlone)} with another HTTP/2 fingerprint";
        }

        private static Command BuildListCommand()
        {
            var command = new Command("list",
                "Print the known TLS clients, one `ja4;name;platform;version;h2` per line: the output is a file " +
                "that --tls-client-db reads. h2 is the HTTP/2 fingerprint the client was seen with, when it is known");

            var searchOption = new Option<string?>(
                "--search", "Keep the clients whose fingerprint, name, platform or version contains this text");

            command.AddOption(searchOption);
            command.AddOption(CreateJsonOption("Output as JSON"));
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(context => {
                var database = TlsClientDatabaseFile.FromOptions(context);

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

            var h2Option = new Option<string?>(
                "--h2",
                "The HTTP/2 fingerprint that came with the JA4, as `1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p`: " +
                "a client known to send another one is left out");

            command.AddArgument(ja4Argument);
            command.AddOption(h2Option);
            command.AddOption(CreateJsonOption("Output as JSON"));
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(context => {
                var database = TlsClientDatabaseFile.FromOptions(context);

                if (database == null) {
                    return;
                }

                var ja4 = context.ParseResult.GetValueForArgument(ja4Argument).Trim().ToLowerInvariant();

                if (!Ja4Syntax.IsValid(ja4)) {
                    Fail<object>(context, $"`{ja4}` is not a JA4 fingerprint", 2);

                    return;
                }

                var h2Text = context.ParseResult.GetValueForOption(h2Option);
                H2Fingerprint? h2Fingerprint = null;

                if (h2Text != null && !H2Fingerprint.TryParse(h2Text, out h2Fingerprint)) {
                    Fail<object>(context, $"`{h2Text}` is not an HTTP/2 fingerprint", 2);

                    return;
                }

                var description = Ja4Description.Read(ja4);
                var entries = database.Find(ja4, h2Fingerprint?.AkamaiText);
                var onTlsAlone = OnTlsAlone(database, ja4, h2Fingerprint?.AkamaiText);

                if (context.Value<bool>("json")) {
                    WriteJson(context.Console, new {
                        Ja4 = ja4,
                        description.Transport,
                        description.TlsVersion,
                        description.ServerName,
                        description.CipherSuites,
                        description.Extensions,
                        description.Alpn,
                        H2Fingerprint = h2Fingerprint?.AkamaiText,
                        Clients = ToJsonClients(entries),
                        TlsOnlyClients = h2Fingerprint == null ? null : ToJsonClients(onTlsAlone)
                    }, true);
                }
                else {
                    context.Console.Out.Write($"{ja4}\n{description}\n");

                    foreach (var label in entries.Count == 0 ? new[] { Unknown } : entries.Select(e => e.Label)) {
                        context.Console.Out.Write(label + "\n");
                    }

                    foreach (var entry in onTlsAlone) {
                        context.Console.Out.Write(
                            $"{entry.Label} sends this JA4 with another HTTP/2 fingerprint: " +
                            $"{entry.H2Fingerprint}\n");
                    }
                }

                if (entries.Count == 0) {
                    context.ExitCode = 1;
                }
            });

            return command;
        }

        private static Command BuildMergeCommand()
        {
            var command = new Command("merge",
                "Add to a file of TLS clients the lines of other files that tell something new, and print " +
                "them. A line is left out when the file already gives its JA4 and its HTTP/2 fingerprint to " +
                "a client of the same name and platform, whatever its version: the version says where a " +
                "fingerprint was first seen. A line completes the one of the same client that has no HTTP/2 " +
                "fingerprint, or comes after the lines of the same name and platform. Comments are kept");

            var filesArgument = new Argument<FileInfo[]>(
                "files", "Files of `ja4;name;platform;version;h2` lines, as `listen --append` writes them") {
                Arity = ArgumentArity.OneOrMore
            };

            var intoOption = new Option<FileInfo>(
                "--into", "The file that takes the new lines. It is created when it does not exist") {
                IsRequired = true
            };

            command.AddArgument(filesArgument);
            command.AddOption(intoOption);
            command.AddOption(CreateJsonOption("Output as JSON"));

            command.SetHandler(context => {
                var files = context.ParseResult.GetValueForArgument(filesArgument);
                var into = context.ParseResult.GetValueForOption(intoOption)!;

                List<MergedLine> merged;

                try {
                    var entries = new List<TlsClientEntry>();

                    foreach (var file in files) {
                        try {
                            entries.AddRange(TlsClientDatabase.Load(file.FullName).Entries);
                        }
                        catch (FormatException ex) {
                            throw new FormatException($"{file.Name}, {ex.Message}", ex);
                        }
                    }

                    var content = into.Exists ? File.ReadAllText(into.FullName) : string.Empty;
                    var result = TlsClientFileMerge.Merge(content, entries, out merged);

                    if (merged.Count != 0) {
                        into.Directory?.Create();

                        File.WriteAllText(into.FullName, result);
                    }
                }
                catch (Exception ex) when (TlsClientDatabaseFile.IsLoadError(ex)) {
                    Fail<object>(context, ex.Message);

                    return;
                }

                if (context.Value<bool>("json")) {
                    WriteJson(context.Console, merged.Select(m => new {
                        m.Entry.Ja4,
                        m.Entry.Name,
                        m.Entry.Platform,
                        m.Entry.Version,
                        m.Entry.H2Fingerprint,
                        Line = m.Entry.ToLine(),
                        Completes = m.Completed?.ToLine()
                    }), true);
                }
                else {
                    foreach (var line in merged) {
                        context.Console.Out.Write(line.Entry.ToLine() + "\n");
                    }
                }

                var completed = merged.Count(m => m.Completed != null);

                context.Console.Error.Write(merged.Count == 0
                    ? $"Nothing new for {into.Name}\n"
                    : $"{merged.Count - completed} line(s) added to {into.Name}, {completed} completed\n");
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
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(context => {
                var database = TlsClientDatabaseFile.FromOptions(context);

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
                "each JA4. A client needs no proxy setting: point it to https://<host>:<port>, with a host " +
                "name such as localhost and not an IP address, to which a client sends no server name and so " +
                "another JA4. It gets its " +
                "fingerprint as a text page, with a certificate of the fluxzy root authority. A client that " +
                "does not trust the certificate is printed too. A client that offers HTTP/2 is answered over " +
                "HTTP/2 and printed with its HTTP/2 fingerprint, read from its first request: when it was " +
                "printed before without it, for a connection it gave up, it is printed again. A connection " +
                "that ends without a request is printed a second later, unless the same client sent a " +
                "request in between. A connection " +
                "that resumes a TLS session is not printed: its JA4 is not the one of a first connection");

            var nameOption = new Option<string?>(
                "--name",
                "Name the clients that connect: each fingerprint is printed as the line " +
                "`ja4;name;platform;version;h2` of a file for --tls-client-db, h2 being the HTTP/2 fingerprint " +
                "of a client that sent a request over HTTP/2");

            var platformOption = new Option<string?>("--platform", "With --name, the platform of the entry");

            var versionOption = new Option<string?>(
                "--client-version", "With --name, the version of the entry");

            var appendOption = new Option<FileInfo?>(
                "--append",
                "With --name, add each line to this file, which is created when it does not exist. A line " +
                "the file already has is not added again, and the line of the same client without its HTTP/2 " +
                "fingerprint is completed");

            var countOption = new Option<int?>(
                "--count", "Exit after this many fingerprints printed");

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
            TlsClientDatabaseFile.AddOptions(command);

            command.SetHandler(async context => {
                var database = TlsClientDatabaseFile.FromOptions(context);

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
                Func<string, string?, TlsClientEntry>? createEntry = name == null
                    ? null
                    : (ja4, h2Fingerprint) => new TlsClientEntry(ja4, name, platform, version, h2Fingerprint);

                try {
                    // Fails now on a name that cannot be in a file, not at the first client
                    createEntry?.Invoke("t13d000000_000000000000_000000000000", null);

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

                var seen = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                var printed = 0;
                var withoutServerNameSaid = 0;
                var resumedSaid = 0;
                var outputLock = new object();
                var held = new List<Task>();
                var stopToken = stopSource.Token;

                void OnClient(ListenedClient client)
                {
                    if (client.SentRequest) {
                        Print(client);

                        return;
                    }

                    lock (held) {
                        held.Add(PrintLater(client));
                    }
                }

                async Task PrintLater(ListenedClient client)
                {
                    try {
                        await Task.Delay(RequestlessClientDelay, stopToken);
                    }
                    catch (OperationCanceledException) {
                        // The listener stops: now or never
                    }

                    Print(client);
                }

                void Print(ListenedClient client)
                {
                    var fingerprint = client.Fingerprint;

                    if (client.ResumesSession) {
                        // Browsers do it from their second connection on
                        if (Interlocked.Exchange(ref resumedSaid, 1) == 0) {
                            lock (outputLock) {
                                console.Error.Write(
                                    $"{fingerprint.Ja4} is not printed: its ClientHello resumes a TLS session, " +
                                    "with an extension more than on a first connection (pre_shared_key). " +
                                    "A client that was not printed before has to be started again\n");
                            }
                        }

                        return;
                    }

                    // Without the setting a client draws for each connection: two connections of one client
                    // have the same
                    var h2Fingerprint = client.H2Fingerprint?.AkamaiTextWithoutGrease;

                    lock (seen) {
                        // Two connections of one client report it once. The same JA4 is reported again
                        // with an HTTP/2 fingerprint it was not seen with: a connection given up in the
                        // handshake says less than the next one of the same client
                        if (!seen.TryGetValue(fingerprint.Ja4, out var seenWith)) {
                            seen[fingerprint.Ja4] = seenWith = new HashSet<string>(StringComparer.Ordinal);
                        }
                        else if (h2Fingerprint == null) {
                            return;
                        }

                        if (!seenWith.Add(h2Fingerprint ?? string.Empty)) {
                            return;
                        }
                    }

                    var known = database.Find(fingerprint.Ja4, h2Fingerprint);
                    var entry = createEntry?.Invoke(fingerprint.Ja4, h2Fingerprint);

                    lock (outputLock) {
                        if (client.ServerName == null && Interlocked.Exchange(ref withoutServerNameSaid, 1) == 0) {
                            console.Error.Write(
                                $"{fingerprint.Ja4} comes from a client that sent no server name, as a client " +
                                "does when it is given an IP address: it sends another JA4 to a host name\n");
                        }

                        if (json) {
                            var headersPriority = client.H2Fingerprint?.HeadersPriority;

                            WriteJson(console, new {
                                fingerprint.Ja4,
                                fingerprint.Ja3,
                                fingerprint.Ja3Hash,
                                client.ServerName,
                                Alpn = fingerprint.AlpnProtocols,
                                client.UserAgent,
                                H2Fingerprint = client.H2Fingerprint?.AkamaiText,
                                H2HeadersPriority = headersPriority == null
                                    ? null
                                    : new {
                                        headersPriority.Value.Weight,
                                        headersPriority.Value.StreamDependency,
                                        headersPriority.Value.Exclusive
                                    },
                                H2FirstStreamId = client.H2Fingerprint?.FirstStreamIdentifier,
                                Clients = ToJsonClients(known),
                                TlsOnlyClients = h2Fingerprint == null
                                    ? null
                                    : ToJsonClients(OnTlsAlone(database, fingerprint.Ja4, h2Fingerprint)),
                                Entry = entry?.ToLine()
                            }, false);
                        }
                        else if (entry != null) {
                            console.Out.Write(entry.ToLine() + "\n");
                        }
                        else {
                            var columns = new[] {
                                fingerprint.Ja4, h2Fingerprint, Known(database, fingerprint.Ja4, h2Fingerprint),
                                client.UserAgent
                            };

                            console.Out.Write(string.Join("  ", columns.Where(c => c != null)) + "\n");
                        }

                        if (entry != null) {
                            var others = known.Where(k => !k.NamesTheClientOf(entry)).ToList();

                            if (others.Count != 0) {
                                console.Error.Write(
                                    $"{fingerprint.Ja4} is also the fingerprint of {Labels(others)}\n");
                            }

                            if (appendFile != null) {
                                Append(console, appendFile, entry);
                            }
                        }
                    }

                    if (count != null && Interlocked.Increment(ref printed) >= count.Value) {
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

                // The listener is stopped: no connection is added to the ones that wait to be printed
                Task[] waiting;

                lock (held) {
                    waiting = held.ToArray();
                }

                await Task.WhenAll(waiting);
            });

            return command;
        }

        /// <summary>
        /// What a client reads when it asks the listener for a page
        /// </summary>
        private static string Page(ListenedClient client, TlsClientDatabase database)
        {
            var fingerprint = client.Fingerprint;

            var h2Fingerprint = client.H2Fingerprint?.AkamaiTextWithoutGrease;

            return $"ja4: {fingerprint.Ja4}\n" +
                   $"ja3: {fingerprint.Ja3}\n" +
                   $"ja3 hash: {fingerprint.Ja3Hash}\n" +
                   (h2Fingerprint == null ? string.Empty : $"h2: {h2Fingerprint}\n") +
                   $"known as: {Known(database, fingerprint.Ja4, h2Fingerprint)}\n" +
                   (client.ResumesSession
                       ? "this connection resumes a TLS session: the ja4 of a first connection is another one\n"
                       : string.Empty);
        }

        private static void Append(IConsole console, FileInfo file, TlsClientEntry entry)
        {
            try {
                var content = File.Exists(file.FullName) ? File.ReadAllText(file.FullName) : string.Empty;
                var sameClient = TlsClientDatabase.Parse(content).Entries.Where(e => e.NamesTheClientOf(entry)).ToList();

                // The same line, or a line that says more: the client with the HTTP/2 fingerprint
                // that this connection did not show
                var has = sameClient.FirstOrDefault(e => e.Equals(entry))
                          ?? (entry.H2Fingerprint == null ? sameClient.FirstOrDefault() : null);

                if (has != null) {
                    console.Error.Write($"{file.Name} already has {has.ToLine()}\n");

                    return;
                }

                // A line that says less is the one to complete
                var incomplete = sameClient.FirstOrDefault(e => e.H2Fingerprint == null);

                if (incomplete != null) {
                    File.WriteAllText(file.FullName, ReplaceLine(content, incomplete, entry));

                    console.Error.Write($"Completed in {file.Name}\n");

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

        /// <summary>
        /// The text of a file where the first line that holds <paramref name="entry" /> holds
        /// <paramref name="replacement" /> instead. The other lines, comments and line endings
        /// included, are left as they are.
        /// </summary>
        private static string ReplaceLine(string content, TlsClientEntry entry, TlsClientEntry replacement)
        {
            var lines = content.Split('\n');

            for (var i = 0; i < lines.Length; i++) {
                var line = lines[i].TrimEnd('\r');

                if (TlsClientDatabase.Parse(line).Entries.Contains(entry)) {
                    lines[i] = replacement.ToLine() + lines[i].Substring(line.Length);

                    break;
                }
            }

            return string.Join("\n", lines);
        }
    }
}
