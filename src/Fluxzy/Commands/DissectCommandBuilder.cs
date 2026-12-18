// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.Parsing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.Dissects;
using Fluxzy.Cli.Commands.Dissects.Formatters;
using Fluxzy.Cli.Commands.Dissects.Summary;
using Fluxzy.Cli.Commands.Dissects.Json;
using System.Text.Json;
using Fluxzy.Core.Pcap.Pcapng.Merge;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands
{
    public class DissectCommandBuilder
    {
        // HAR and SAZ inputs converted for the time of the command
        private readonly List<ImportedArchive> _importedArchives = new();

        private void ReleaseImportedArchives()
        {
            foreach (var importedArchive in _importedArchives) {
                importedArchive.Dispose();
            }

            _importedArchives.Clear();
        }

        public Command Build()
        {
            var command = new Command("dissect",
                "Read content of a previously captured file or directory.");

            command.AddAlias("dis");
            
            var archiveReaderArgument = CreateInputFileOrDirectoryArgument(); 

            command.AddCommand(BuildExportPcapCommand());
            command.AddCommand(BuildSummaryCommand());

            command.AddOption(CreateExchangeIdsOption());
            command.AddOption(HostOption);
            command.AddOption(PathOption);
            command.AddOption(MethodOption);
            command.AddOption(StatusOption);
            command.AddOption(ContentTypeOption);
            command.AddOption(UrlOption);
            command.AddOption(HeaderOption);
            command.AddOption(ResponseHeaderOption);
            command.AddOption(GrepOption);
            command.AddOption(GrepInOption);
            command.AddOption(MinDurationOption);
            command.AddOption(MinSizeOption);
            command.AddOption(ErrorsOption);
            command.AddOption(SinceIdOption);
            command.AddOption(FromOption);
            command.AddOption(ToOption);
            command.AddOption(SortOption);
            command.AddOption(OffsetOption);
            command.AddOption(LimitOption);
            command.AddOption(CreateFormatOption());
            command.AddOption(CreateJsonOption());
            command.AddOption(CreateNdJsonOption());
            command.AddOption(WithHeadersOption);
            command.AddOption(WithWebSocketOption);
            command.AddOption(MaxBodyBytesOption);
            command.AddOption(CreateOutputFileOption());
            command.AddOption(CreateUniqueOption());
            command.AddArgument(archiveReaderArgument);

            command.SetHandler(context => Run(context, archiveReaderArgument));

            return command;
        }

        private static Command BuildExportPcapCommand()
        {
            var exportCommand = new Command("pcap", "Export pcapng files from an archive or dump directory.");

            var inputFileOrDirectory = new Argument<string>(
                "input-file-or-directory",
                description: "Input file or directory",
                parse: a => a.Tokens.First().Value)
            {
                Arity = ArgumentArity.ExactlyOne
            };
            
            var outFileOption = new Option<FileInfo>(
                "output-file",
                description: "Input file or directory",
                parseArgument: a => new FileInfo(a.Tokens.First().Value))
            {
                Arity = ArgumentArity.ExactlyOne,
                IsRequired = true,
            };

            outFileOption.AddAlias("-o");

            exportCommand.AddArgument(inputFileOrDirectory);
            exportCommand.AddOption(outFileOption);

            exportCommand.SetHandler((fileOrDirectory, outFile) => {

                if (File.Exists(fileOrDirectory)) {
                    using var outStream = File.Create(outFile.FullName);

                    PcapMerge.MergeArchive(fileOrDirectory,
                        outStream);

                    return Task.CompletedTask; 
                }

                if (Directory.Exists(fileOrDirectory)) {
                    using var outStream = File.Create(outFile.FullName);

                    PcapMerge.MergeDumpDirectory(fileOrDirectory,
                        outStream);

                    return Task.CompletedTask; 
                }

                throw new InvalidOperationException($"{fileOrDirectory} is neither a file or a directory");
            }, inputFileOrDirectory, outFileOption);

            return exportCommand;
        }


        private Command BuildSummaryCommand()
        {
            var summaryCommand = new Command("summary",
                "Print an overview of an archive: counts, hosts, status and method histograms, errors, time span.");

            var archiveReaderArgument = CreateInputFileOrDirectoryArgument();
            var jsonOption = CreateJsonOption();
            var outFileOption = CreateOutputFileOption();

            var maxHostsOption = new Option<int>(
                "--max-hosts",
                description: "Number of hosts to list, most requested first",
                getDefaultValue: () => 20);

            var groupByOption = new Option<string?>(
                "--group-by",
                $"Add a breakdown by one of: {string.Join(", ", ArchiveSummaryBuilder.GroupKeys)}, " +
                "with count, errors, bytes and duration per group");

            var maxGroupsOption = new Option<int>(
                "--max-groups",
                description: "Number of groups to list, most requested first",
                getDefaultValue: () => 20);

            summaryCommand.AddArgument(archiveReaderArgument);
            summaryCommand.AddOption(jsonOption);
            summaryCommand.AddOption(outFileOption);
            summaryCommand.AddOption(maxHostsOption);
            summaryCommand.AddOption(groupByOption);
            summaryCommand.AddOption(maxGroupsOption);

            summaryCommand.SetHandler(async context => {
                var archiveReader = context.ParseResult.GetValueForArgument(archiveReaderArgument);
                var json = context.ParseResult.GetValueForOption(jsonOption);
                var outputFile = context.ParseResult.GetValueForOption(outFileOption);
                var maxHosts = context.ParseResult.GetValueForOption(maxHostsOption);

                var sourceName = context.ParseResult.Tokens
                                        .Select(t => t.Value)
                                        .FirstOrDefault(v => File.Exists(v) || Directory.Exists(v)) ?? string.Empty;

                // An imported file is read from a directory but remains a file for the caller
                var source = Directory.Exists(sourceName) ? "directory" : "file";

                try {
                    using var _ = archiveReader;

                    var summary = ArchiveSummaryBuilder.Build(archiveReader, sourceName, source, maxHosts,
                        context.ParseResult.GetValueForOption(groupByOption),
                        context.ParseResult.GetValueForOption(maxGroupsOption));

                    outputFile?.Directory?.Create();

                    var stdout = outputFile != null ? outputFile.Create() :
                        context.Console is OutputConsole outputConsole ?
                            outputConsole.BinaryStdout : Console.OpenStandardOutput();

                    await using var writer = new StreamWriter(stdout, new UTF8Encoding(false),
                        leaveOpen: outputFile == null);

                    if (json) {
                        await writer.WriteAsync(JsonSerializer.Serialize(summary, DissectJsonOptions.Indented));
                        await writer.WriteLineAsync();
                    }
                    else {
                        ArchiveSummaryTextWriter.Write(summary, writer);
                    }

                    await writer.FlushAsync();
                }
                finally {
                    ReleaseImportedArchives();
                }
            });

            return summaryCommand;
        }

        private async Task Run(InvocationContext context, Argument<IArchiveReader> archiveReaderArgument)
        {
            var exchangeIds = context.Value<List<int>?>("id");
            var format = context.Value<string>("format");
            var outputFile = context.Value<FileInfo?>("output-file");
            var mustBeUnique = context.Value<bool>("unique");
            var json = context.Value<bool>("json");
            var ndJson = context.Value<bool>("ndjson");

            var archiveReader = context.ParseResult.GetValueForArgument(archiveReaderArgument);

            var outputMode = ndJson ? DissectOutputMode.NdJson
                : json ? DissectOutputMode.Json
                : DissectOutputMode.Format;

            var filter = new ExchangeFilterOptions {
                ExchangeIds = exchangeIds?.ToHashSet(),
                Host = context.ParseResult.GetValueForOption(HostOption),
                Path = context.ParseResult.GetValueForOption(PathOption),
                Method = context.ParseResult.GetValueForOption(MethodOption),
                Status = context.ParseResult.GetValueForOption(StatusOption),
                ContentType = context.ParseResult.GetValueForOption(ContentTypeOption),
                Url = context.ParseResult.GetValueForOption(UrlOption),
                RequestHeaders = context.ParseResult.GetValueForOption(HeaderOption),
                ResponseHeaders = context.ParseResult.GetValueForOption(ResponseHeaderOption),
                Grep = context.ParseResult.GetValueForOption(GrepOption),
                GrepIn = context.ParseResult.GetValueForOption(GrepInOption),
                MinDurationMs = context.ParseResult.GetValueForOption(MinDurationOption),
                MinSize = context.ParseResult.GetValueForOption(MinSizeOption),
                ErrorsOnly = context.ParseResult.GetValueForOption(ErrorsOption),
                SinceId = context.ParseResult.GetValueForOption(SinceIdOption),
                From = context.ParseResult.GetValueForOption(FromOption),
                To = context.ParseResult.GetValueForOption(ToOption),
                Offset = context.ParseResult.GetValueForOption(OffsetOption),
                Limit = context.ParseResult.GetValueForOption(LimitOption)
            };

            var dissectionOptions = new DissectionOptions(mustBeUnique, exchangeIds?.ToHashSet(), format,
                outputMode, filter,
                context.ParseResult.GetValueForOption(WithHeadersOption),
                context.ParseResult.GetValueForOption(MaxBodyBytesOption),
                context.ParseResult.GetValueForOption(SortOption),
                context.ParseResult.GetValueForOption(WithWebSocketOption));
            var flowManager = new DissectionFlowManager(new SequentialFormatter(),
                FormatterRegistration.Formatters);

            outputFile?.Directory?.Create();

            Stream? outputFileStream = null;

            try {
                using var _ = archiveReader;

                var stdout = outputFile != null ? (outputFileStream = outputFile.Create()) :
                    (context.Console is OutputConsole outputConsole ?
                        outputConsole.BinaryStdout : Console.OpenStandardOutput());

                var stdErr = context.Console is OutputConsole outputConsole2 ?
                    outputConsole2.BinaryStderr : Console.OpenStandardError();

                var result = await flowManager.Apply(archiveReader, stdout, stdErr, dissectionOptions);

                if (!result)
                    context.ExitCode = 1;
            }
            finally {
                // ReSharper disable once MethodHasAsyncOverload
                outputFileStream?.Dispose();
                ReleaseImportedArchives();
            }
        }

        private Argument<IArchiveReader> CreateInputFileOrDirectoryArgument()
        {
            var argument = new Argument<IArchiveReader>(
                  "input-file-or-directory",
                  description: "A fluxzy archive, a HAR or SAZ file, or a dump directory to dissect",
                  parse: t => {
                      var inputFileOrDirectory = t.Tokens.First().Value;

                      try {
                          if (Directory.Exists(inputFileOrDirectory)) {
                              return new DirectoryArchiveReader(inputFileOrDirectory);
                          }

                          if (File.Exists(inputFileOrDirectory)) {
                              var importedArchive = ImportedArchive.TryImport(inputFileOrDirectory);

                              if (importedArchive == null) {
                                  return new FluxzyArchiveReader(inputFileOrDirectory);
                              }

                              _importedArchives.Add(importedArchive);

                              return new DirectoryArchiveReader(importedArchive.Directory);
                          }

                          t.ErrorMessage = $"Input file or directory \"{inputFileOrDirectory}\" does not exists";
                      }
                      catch (Exception ex) {
                          t.ErrorMessage = $"Cannot read {inputFileOrDirectory} : {ex.Message}";
                      }

                      return null!;
                  })
            {
                Arity = ArgumentArity.ExactlyOne
            };

            return argument;
        }


        private static readonly Option<string?> HostOption = new(
            "--host",
            "Keep exchanges whose host matches this glob (* and ?), case insensitive. Example: *.wikipedia.org");

        private static readonly Option<string?> PathOption = new(
            "--path",
            "Keep exchanges whose path (with query) matches this glob. Wrap in slashes for a regex: \"/^\\/api\\/.*/\"");

        private static readonly Option<string?> MethodOption = new(
            "--method",
            "Keep exchanges with one of these methods, comma separated. Example: GET,POST");

        private static readonly Option<string?> StatusOption = new(
            "--status",
            "Keep exchanges with one of these statuses: code (404), range (400-499) or class (5xx), comma separated");

        private static readonly Option<string?> ContentTypeOption = new(
            "--content-type",
            "Keep exchanges whose simplified content type contains this text. Example: json");

        private static readonly Option<string?> UrlOption = new(
            "--url",
            "Keep exchanges whose full url matches this glob. Wrap in slashes for a regex");

        private static readonly Option<List<string>> HeaderOption = new(
            "--header",
            "Keep exchanges having this request header, as name or name=value where value is a glob " +
            "or a regex in slashes. Example: --header \"accept=*json*\". Can be repeated") {
            Arity = ArgumentArity.OneOrMore
        };

        private static readonly Option<List<string>> ResponseHeaderOption = new(
            "--response-header",
            "Keep exchanges having this response header, same syntax as --header. Can be repeated") {
            Arity = ArgumentArity.OneOrMore
        };

        private static readonly Option<string?> GrepOption = new(
            "--grep",
            "Keep exchanges containing this text, case insensitive, in the url, the headers or the decoded " +
            "bodies. Wrap in slashes for a regex. Bodies over 16 MB are not searched");

        private static readonly Option<string?> GrepInOption = new(
            "--grep-in",
            "Where --grep looks, comma separated: url, headers, request-headers, response-headers, body, " +
            "request-body, response-body. Everywhere by default");

        private static readonly Option<double?> MinDurationOption = new(
            "--min-duration",
            "Keep exchanges that lasted at least this many milliseconds");

        private static readonly Option<long?> MinSizeOption = new(
            "--min-size",
            "Keep exchanges whose response body has at least this many bytes as stored");

        private static readonly Option<bool> ErrorsOption = new(
            "--errors",
            () => false,
            "Keep exchanges that failed: transport error, status 528 or no response");

        private static readonly Option<int?> SinceIdOption = new(
            "--since-id",
            "Keep exchanges whose id is greater than this one. Useful to poll a dump directory");

        private static readonly Option<DateTime?> FromOption = new(
            "--from",
            parseArgument: ParseInstant,
            description: "Keep exchanges started at this instant or later. " +
                         "Example: 2026-12-18T14:15:24Z, UTC when no offset is given");

        private static readonly Option<DateTime?> ToOption = new(
            "--to",
            parseArgument: ParseInstant,
            description: "Keep exchanges started at this instant or earlier");

        private static DateTime? ParseInstant(ArgumentResult result)
        {
            var rawValue = result.Tokens.First().Value;

            if (!DateTime.TryParse(rawValue, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal
                    | DateTimeStyles.AdjustToUniversal, out var instant)) {
                result.ErrorMessage = $"Invalid instant `{rawValue}`. Example: 2026-12-18T14:15:24Z";

                return null;
            }

            return instant;
        }

        private static readonly Option<string?> SortOption = new(
            "--sort",
            $"Order the matching exchanges by one of: {string.Join(", ", ExchangeSorter.Fields)}. " +
            "Append :desc for the reverse order. Applied before --offset and --limit. " +
            "Example: --sort duration:desc --limit 5");

        private static readonly Option<int> OffsetOption = new(
            "--offset",
            () => 0,
            "Skip this many matching exchanges");

        private static readonly Option<int?> LimitOption = new(
            "--limit",
            "Output at most this many matching exchanges");

        private static readonly Option<bool> WithWebSocketOption = new(
            "--with-ws",
            () => false,
            "Include the messages of websocket exchanges in --json and --ndjson output, as text for text " +
            "messages and base64 otherwise. --max-body-bytes applies to each message");

        private static readonly Option<bool> WithHeadersOption = new(
            "--with-headers",
            () => false,
            "Include request and response headers in --json and --ndjson output");

        private static readonly Option<int?> MaxBodyBytesOption = new(
            "--max-body-bytes",
            "Truncate body placeholders to this many bytes and append a [truncated] marker");

        private static Option<List<int>?> CreateExchangeIdsOption()
        {
            var option = new Option<List<int>?>(
                "--id",
                result => {
                    var listResult = new List<int>();

                    foreach (var token in result.Tokens) {
                        var rawValue = token.Value;

                        var rawStringArray = rawValue
                                             .Trim()
                                             .Split(new[] { ';', ',' }, StringSplitOptions.None);

                        if (!rawStringArray.Any()) {
                            result.ErrorMessage = $"Invalid exchange id {token.Value}, cannot be empty";

                            return null!;
                        }

                        foreach (var rawString in rawStringArray) {
                            if (!int.TryParse(rawString.Trim(), out var value)) {
                                result.ErrorMessage = $"Invalid exchange id in {token.Value}. Value {rawString}";

                                return null!;
                            }

                            listResult.Add(value);
                        }
                    }

                    return listResult;
                },
                description: "Exchange ids, comma separated exchange list"
            );

            option.AddAlias("-i");
            option.Arity = ArgumentArity.ZeroOrMore;
            option.SetDefaultValue(null);

            return option;
        }

        private static Option<string> CreateFormatOption()
        {
            var defaultFormatValue = "{id} - {url} - {status}";

            var option = new Option<string>(
                "--format",
                description: "Specify how to format each matching exchanges to the outputted result." +
                             " The default value is \"{id} - {url} - {status}\"\r\n" +
                             $"Possible format values are : {string.Join(", ", FormatterRegistration.Indicators)}.\r\n" +
                             "Use this option to extract specific part of an exchange. Example: \"{response-body}\" for response body content, ...\r\n" +
                             "{request-header:Name} and {response-header:Name} select a single header.\r\n" +
                             "{curl} gives the request as a curl command for a POSIX shell, {curl-cmd} for cmd.exe.\r\n" +
                             "{ws-messages} gives the messages of a websocket exchange, one JSON object per line.\r\n" +
                             "{request-body-proto} and {response-body-proto} give a gRPC body as numbered protobuf fields.",
                getDefaultValue: () => defaultFormatValue) {
                Arity = ArgumentArity.ZeroOrOne
            };

            option.AddAlias("-f");

            return option;
        }

        private static Option<FileInfo?> CreateOutputFileOption()
        {
            var option = new Option<FileInfo?>(
                "--output-file",
                parseArgument: result => {
                    if (!result.Tokens.Any())
                        return null;

                    return new FileInfo(result.Tokens.First().Value);
                },
                description: "Output the formatted result to a file instead of stdout") {
                Arity = ArgumentArity.ZeroOrOne
            };

            option.AddAlias("-o");
            option.SetDefaultValue(null);

            return option;
        }

        private static Option<bool> CreateJsonOption()
        {
            var option = new Option<bool>(
                "--json",
                description: "Output matching exchanges as a JSON array with a stable schema. Overrides --format.",
                getDefaultValue: () => false) {
                Arity = ArgumentArity.ZeroOrOne
            };

            option.AddAlias("-j");

            return option;
        }

        private static Option<bool> CreateNdJsonOption()
        {
            var option = new Option<bool>(
                "--ndjson",
                description: "Output one JSON object per line (newline delimited). Same schema as --json.",
                getDefaultValue: () => false) {
                Arity = ArgumentArity.ZeroOrOne
            };

            return option;
        }

        private static Option<bool> CreateUniqueOption()
        {
            var option = new Option<bool>(
                       "--unique",
                      description: "Result must be unique or exit error",
                      getDefaultValue: () => false)
            {
                Arity = ArgumentArity.ZeroOrOne
            };

            option.AddAlias("-u");

            return option;
        }
    }
}
