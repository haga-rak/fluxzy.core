// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// A capture of another format (HAR, SAZ) converted to a fluxzy dump directory
    /// in the temp directory, removed on dispose.
    /// </summary>
    internal sealed class ImportedArchive : IDisposable
    {
        private static readonly ImportEngineProvider EngineProvider = new(new FxzyDirectoryPackager());

        private ImportedArchive(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        /// <summary>
        /// Converts a HAR or SAZ file. Null when the file is a fluxzy archive, which is read
        /// in place, or of no known format.
        /// </summary>
        public static ImportedArchive? TryImport(string fileName)
        {
            return Create(fileName, false);
        }

        /// <summary>
        /// Any archive file as a dump directory, fluxzy archives included. Null when the format
        /// is not known.
        /// </summary>
        public static ImportedArchive? TryUnpack(string fileName)
        {
            return Create(fileName, true);
        }

        private static ImportedArchive? Create(string fileName, bool includeFluxzyArchive)
        {
            var engine = EngineProvider.GetImportEngine(fileName);

            if (engine == null || (!includeFluxzyArchive && engine is FxzyImportEngine)) {
                return null;
            }

            var directory = Path.Combine(Path.GetTempPath(), "fluxzy.cli", $"import-{Guid.NewGuid()}");

            global::System.IO.Directory.CreateDirectory(directory);

            var result = new ImportedArchive(directory);

            try {
                engine.WriteToDirectory(fileName, directory);
            }
            catch {
                result.Dispose();

                throw;
            }

            return result;
        }

        public void Dispose()
        {
            try {
                global::System.IO.Directory.Delete(Directory, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Nothing more to do when a file is still in use
            }
        }
    }
}
