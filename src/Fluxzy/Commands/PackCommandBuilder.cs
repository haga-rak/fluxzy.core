// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.IO;
using System.Linq;

namespace Fluxzy.Cli.Commands
{
    public class PackCommandBuilder
    {
        public Command Build()
        {
            var command = new Command("pack", "Export a fluxzy result directory to a specific archive format, or convert an archive file to another format");

            var inputDirectoryArgument = BuildInputDirectoryOption();
            var outputFileArgument = BuildOutputFileArgument();
            var outputFileFormatOption = BuildOutputFileFormatOption();

            command.Add(inputDirectoryArgument);
            command.Add(outputFileArgument);
            command.Add(outputFileFormatOption);

            // The name the format option had before it got its dash: still read, no longer shown
            var legacyFormatOption = new Option<string>("f", getDefaultValue: () => null!) {
                Arity = ArgumentArity.ExactlyOne,
                IsHidden = true
            };

            command.Add(legacyFormatOption);

            command.SetHandler(async (directory, outputFile, formatValue, legacyFormat) => {
                var format = formatValue ?? legacyFormat;

                // An archive file is converted: it is unpacked to a directory first
                using var importedArchive = !directory.Exists && File.Exists(directory.FullName)
                    ? ImportedArchive.TryUnpack(directory.FullName)
                    : null;

                if (importedArchive != null) {
                    directory = new DirectoryInfo(importedArchive.Directory);
                }

                if (!directory.Exists)
                    throw new InvalidOperationException(
                        $"{directory.FullName} is neither a directory nor a fluxzy, HAR or SAZ archive");

                outputFile.Directory?.Create();

                var packager = format == null!
                    ? PackagerRegistry.Instance.InferPackagerFromFileName(outputFile.Name)
                    : PackagerRegistry.Instance.GetPackageOrDefault(format);

                using var outputFileStream = outputFile.Create();

                await packager.Pack(directory.FullName, outputFileStream, null);
            }, inputDirectoryArgument, outputFileArgument, outputFileFormatOption, legacyFormatOption);

            return command;
        }

        private static Argument<DirectoryInfo> BuildInputDirectoryOption()
        {
            var argument = new Argument<DirectoryInfo>(
                "input-directory",
                description: "a fluxzy folder result to export, or an archive file (fxzy, har, saz) to convert",
                parse: t => new DirectoryInfo(t.Tokens.First().Value)) {
                Arity = ArgumentArity.ExactlyOne
            };

            return argument;
        }

        private static Argument<FileInfo> BuildOutputFileArgument()
        {
            var argument = new Argument<FileInfo>(
                "output-file",
                description: "the archive file to create",
                parse: t => new FileInfo(t.Tokens.First().Value)) {
                Arity = ArgumentArity.ExactlyOne
            };

            return argument;
        }

        private static Option<string> BuildOutputFileFormatOption()
        {
            var option = new Option<string>(
                "--format",
                description: "The output file format among fluxzy, har and saz. " +
                             "Inferred from the extension of the output file when left out",
                getDefaultValue: () => null!) {
                Arity = ArgumentArity.ExactlyOne
            };

            option.AddAlias("-f");

            return option;
        }
    }
}
