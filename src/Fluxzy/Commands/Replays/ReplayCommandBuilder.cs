// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Readers;
using Fluxzy.Utils;

namespace Fluxzy.Cli.Commands.Replays
{
    /// <summary>
    /// fluxzy replay capture: sends the requests of a capture again, through a proxy that
    /// records the new exchanges.
    /// </summary>
    public class ReplayCommandBuilder
    {
        /// <summary>
        /// Headers that belong to the connection of the original request, or that the client
        /// sets from the url and the body
        /// </summary>
        private static readonly HashSet<string> SkippedHeaders = new(StringComparer.OrdinalIgnoreCase) {
            "host", "content-length", "transfer-encoding", "connection", "proxy-connection", "keep-alive",
            "upgrade", "te", "trailer", "proxy-authorization"
        };

        public Command Build(CancellationToken cancellationToken)
        {
            var command = new Command("replay",
                "Send the requests of a capture again and record the new exchanges. " +
                "Compare both captures with `fluxzy diff`");

            var inputArgument = new Argument<string>(
                "input-file-or-directory",
                "The capture to replay: a fluxzy archive, a HAR or SAZ file, or a dump directory");

            var idOption = new Option<List<int>>(
                new[] { "--id", "-i" },
                parseArgument: result => {
                    var ids = new List<int>();

                    foreach (var rawValue in result.Tokens.SelectMany(t => t.Value.Split(',', ';'))) {
                        if (!int.TryParse(rawValue.Trim(), out var id)) {
                            result.ErrorMessage = $"Invalid exchange id `{rawValue}`";

                            return ids;
                        }

                        ids.Add(id);
                    }

                    return ids;
                },
                description: "Exchange ids to replay, comma separated. All the exchanges when left out") {
                Arity = ArgumentArity.OneOrMore
            };

            var outputFileOption = StartCommandOptions.CreateOutputFileOption();
            var dumpFolderOption = StartCommandOptions.CreateDumpToFolderOption();
            var ruleFileOption = StartCommandOptions.CreateRuleFileOption();
            var insecureOption = StartCommandOptions.CreateSkipRemoteCertificateValidation();

            command.AddArgument(inputArgument);
            command.AddOption(idOption);
            command.AddOption(outputFileOption);
            command.AddOption(dumpFolderOption);
            command.AddOption(ruleFileOption);
            command.AddOption(insecureOption);

            command.SetHandler(async context => {
                using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, context.GetCancellationToken());

                await Run(context,
                    context.ParseResult.GetValueForArgument(inputArgument),
                    context.ParseResult.GetValueForOption(idOption) ?? new List<int>(),
                    context.Value<FileInfo?>("output-file"),
                    context.Value<DirectoryInfo?>("dump-folder"),
                    context.Value<FileInfo?>("rule-file"),
                    context.Value<bool>("insecure"),
                    linkedSource.Token);
            });

            return command;
        }

        private static async Task Run(
            InvocationContext context, string input, List<int> ids, FileInfo? outputFile,
            DirectoryInfo? dumpFolder, FileInfo? ruleFile, bool insecure, CancellationToken token)
        {
            var console = context.Console;

            if (outputFile == null && dumpFolder == null) {
                throw new ArgumentException("An output is expected: --output-file or --dump-folder");
            }

            var importedArchives = new List<ImportedArchive>();

            var dumpDirectory = dumpFolder?.FullName
                                ?? Path.Combine(Path.GetTempPath(), "fluxzy.cli", $"replay-{Guid.NewGuid()}");

            try {
                using var reader = ImportedArchive.OpenReader(input, importedArchives);

                var exchanges = SelectExchanges(reader, ids);
                var setting = FluxzySetting.CreateLocalRandomPort();

                setting.SetOutDirectory(dumpDirectory);
                setting.SetSkipRemoteCertificateValidation(insecure);

                if (ruleFile != null) {
                    if (!ruleFile.Exists) {
                        throw new FileNotFoundException($"File not found : {ruleFile.FullName}");
                    }

                    setting.AddAlterationRules(RuleFileWatcher.Parse(await File.ReadAllTextAsync(ruleFile.FullName, token)));
                }

                var failed = 0;

                await using (var proxy = new Proxy(setting)) {
                    var endPoint = proxy.Run().First();

                    using var handler = new HttpClientHandler {
                        Proxy = new WebProxy($"http://{new IPEndPoint(IPAddress.Loopback, endPoint.Port)}"),
                        UseProxy = true,
                        AllowAutoRedirect = false,
                        UseCookies = false,
                        AutomaticDecompression = DecompressionMethods.None,

                        // The peer is the proxy started above, with its own authority
                        ServerCertificateCustomValidationCallback = (_, _, _, _) => true
                    };

                    using var client = new HttpClient(handler);

                    foreach (var exchange in exchanges) {
                        if (exchange.IsWebSocket) {
                            console.Out.WriteLine($"{exchange.Id} skipped, websocket: {exchange.FullUrl}");

                            continue;
                        }

                        if (UrlHelper.IsTunnelTarget(exchange.Method, exchange.RequestHeader.Path.Span)) {
                            // What went through a tunnel that was not decrypted is not in the capture
                            console.Out.WriteLine($"{exchange.Id} skipped, tunnel: {exchange.FullUrl}");

                            continue;
                        }

                        try {
                            using var request = CreateRequest(reader, exchange);
                            using var response = await client.SendAsync(request, token);

                            // Reading to the end lets the proxy record the whole body
                            await response.Content.CopyToAsync(Stream.Null, token);

                            console.Out.WriteLine(
                                $"{exchange.Id} {exchange.Method} {exchange.FullUrl} -> {(int) response.StatusCode}" +
                                (exchange.StatusCode == (int) response.StatusCode
                                    ? string.Empty
                                    : $" (was {exchange.StatusCode})"));
                        }
                        catch (Exception ex) when (ex is HttpRequestException or IOException
                                                       or InvalidOperationException or UriFormatException) {
                            failed++;
                            console.Error.WriteLine(
                                $"{exchange.Id} {exchange.Method} {exchange.FullUrl} failed: {ex.Message}");
                        }
                    }
                }

                if (outputFile != null) {
                    outputFile.Directory?.Create();

                    var packager = PackagerRegistry.Instance.InferPackagerFromFileName(outputFile.Name);

                    await using var outputStream = outputFile.Create();
                    await packager.Pack(dumpDirectory, outputStream, null);
                }

                if (failed > 0) {
                    context.ExitCode = 1;
                }
            }
            finally {
                foreach (var importedArchive in importedArchives) {
                    importedArchive.Dispose();
                }

                if (dumpFolder == null && Directory.Exists(dumpDirectory)) {
                    try {
                        Directory.Delete(dumpDirectory, true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    }
                }
            }
        }

        private static List<ExchangeInfo> SelectExchanges(IArchiveReader reader, List<int> ids)
        {
            var exchanges = reader.ReadAllExchanges().OrderBy(e => e.Id).ToList();

            if (ids.Count == 0) {
                return exchanges;
            }

            var byId = exchanges.ToDictionary(e => e.Id);
            var missing = ids.Where(id => !byId.ContainsKey(id)).ToList();

            if (missing.Count > 0) {
                throw new ArgumentException($"No exchange with id {string.Join(", ", missing)} in the capture");
            }

            // In the order asked
            return ids.Select(id => byId[id]).ToList();
        }

        internal static HttpRequestMessage CreateRequest(IArchiveReader reader, ExchangeInfo exchange)
        {
            var request = new HttpRequestMessage(new HttpMethod(exchange.Method), exchange.FullUrl);

            using (var bodyStream = reader.GetRequestBody(exchange.Id)) {
                if (bodyStream != null) {
                    var body = new MemoryStream();

                    bodyStream.CopyTo(body);

                    // The body is sent as stored, its content-encoding header still describes it
                    if (body.Length > 0) {
                        request.Content = new ByteArrayContent(body.ToArray());
                    }
                }
            }

            foreach (var header in exchange.GetRequestHeaders()) {
                var name = header.Name.ToString();

                if (name.StartsWith(':') || SkippedHeaders.Contains(name)) {
                    continue;
                }

                var value = header.Value.ToString();

                // Entity headers are refused by the request and accepted by its content
                if (!request.Headers.TryAddWithoutValidation(name, value)) {
                    request.Content ??= new ByteArrayContent(Array.Empty<byte>());
                    request.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }

            return request;
        }
    }
}
