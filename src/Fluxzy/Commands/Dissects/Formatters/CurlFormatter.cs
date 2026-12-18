// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Threading.Tasks;
using Fluxzy.Utils.Curl;

namespace Fluxzy.Cli.Commands.Dissects.Formatters
{
    /// <summary>
    /// The request of an exchange as a curl command line. A body that is binary or larger
    /// than 8 KB is written to a file of the temp directory that the command refers to.
    /// </summary>
    internal class CurlFormatter : IDissectionFormatter<EntryInfo>
    {
        private const string BinaryPayloadOption = "--data-binary";

        private readonly CommandLineVariant _variant;

        // Created on first use, the directory is only needed by exchanges with such a body
        private readonly Lazy<CurlExportFolderManagement> _folderManager = new(() =>
            new CurlExportFolderManagement(Path.Combine(Path.GetTempPath(), "fluxzy.cli", "curl")));

        public CurlFormatter(string indicator, CommandLineVariant variant)
        {
            Indicator = indicator;
            _variant = variant;
        }

        public string Indicator { get; }

        public Task Write(EntryInfo payload, StreamWriter stdOutWriter)
        {
            var folderManager = _folderManager.Value;
            var converter = new CurlRequestConverter(folderManager);
            var result = converter.BuildCurlRequest(payload.ArchiveReader, payload.Exchange, null);

            if (result.FileName != null) {
                // The command must work from any directory
                var index = result.Args.FindIndex(a => a is CommandLineOption { Name: BinaryPayloadOption });

                if (index >= 0) {
                    result.Args[index] = new CommandLineOption(BinaryPayloadOption,
                        "@" + folderManager.GetTemporaryPathFor(result.Id));
                }
            }

            return stdOutWriter.WriteAsync(
                _variant == CommandLineVariant.Cmd ? result.FlatCmdArgs : result.FlatBashArgs);
        }
    }
}
