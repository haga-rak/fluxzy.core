// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Fluxzy.Cli.Commands.Updates
{
    /// <summary>
    /// Replaces the files of a standalone install with those of a newer release.
    /// Files are renamed, never overwritten: a running executable and its loaded libraries
    /// accept a rename on every OS, and a rename can be undone.
    /// </summary>
    internal static class StandaloneUpdater
    {
        public const string StagingPrefix = ".fluxzy-update-";

        public const string BackupPrefix = ".fluxzy-old-";

        /// <summary>
        /// Left in a backup directory once the update it belongs to is over: only then may
        /// another fluxzy process delete it.
        /// </summary>
        public const string CommittedMarker = ".committed";

        /// <summary>
        /// Creates the directory receiving the download, inside the install directory so that
        /// the final renames stay on one volume.
        /// </summary>
        public static string CreateStagingDirectory(string installDirectory)
        {
            var staging = Path.Combine(installDirectory, StagingPrefix + Guid.NewGuid().ToString("N"));

            try {
                Directory.CreateDirectory(staging);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                throw new UpdateException(
                    $"The install directory `{installDirectory}` is not writable. " +
                    "Run the command again with enough privileges.");
            }

            return staging;
        }

        public static void VerifySha256(string filePath, string expectedSha256)
        {
            using var stream = File.OpenRead(filePath);
            var actual = Convert.ToHexString(SHA256.HashData(stream));

            if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase)) {
                throw new UpdateException(
                    $"The downloaded archive is corrupted (sha256 {actual.ToLowerInvariant()}, " +
                    $"expected {expectedSha256.ToLowerInvariant()}). Nothing was changed.");
            }
        }

        /// <summary>
        /// Moves every file of <paramref name="newFilesDirectory" /> into the install
        /// directory, keeping the files they replace aside. Undone before throwing when a
        /// file cannot be moved.
        /// </summary>
        public static FileSwap Swap(string newFilesDirectory, string installDirectory)
        {
            var backupDirectory = Path.Combine(installDirectory, BackupPrefix + Guid.NewGuid().ToString("N"));
            var swap = new FileSwap(backupDirectory);

            try {
                Directory.CreateDirectory(backupDirectory);

                foreach (var newFile in Directory.EnumerateFiles(newFilesDirectory, "*",
                             SearchOption.AllDirectories).ToList()) {
                    var relativePath = Path.GetRelativePath(newFilesDirectory, newFile);
                    var target = Path.Combine(installDirectory, relativePath);
                    string? backup = null;

                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);

                    if (File.Exists(target)) {
                        backup = Path.Combine(backupDirectory, relativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);

                        if (!OperatingSystem.IsWindows()) {
                            File.SetUnixFileMode(newFile, File.GetUnixFileMode(target));
                        }

                        File.Move(target, backup);
                    }

                    // Recorded before the second move, so that a failure there is undone too
                    swap.Record(target, backup);
                    File.Move(newFile, target);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                swap.Rollback();

                throw new UpdateException(
                    $"Could not replace the files of `{installDirectory}`: {e.Message} " +
                    "The previous version was restored.");
            }

            return swap;
        }

        /// <summary>
        /// Removes what earlier updates could not: on Windows the files of a running fluxzy
        /// cannot be deleted, so their backup outlives the update.
        /// </summary>
        public static void CleanLeftovers(string installDirectory)
        {
            try {
                foreach (var directory in Directory.EnumerateDirectories(installDirectory, BackupPrefix + "*")) {
                    if (File.Exists(Path.Combine(directory, CommittedMarker))) {
                        TryDeleteDirectory(directory);
                    }
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                // Not ours to clean, or not there anymore
            }
        }

        public static void TryDeleteDirectory(string directory)
        {
            try {
                // The marker goes last: a directory half deleted is still known as deletable
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                                              .OrderBy(f => Path.GetFileName(f) == CommittedMarker)) {
                    File.Delete(file);
                }

                Directory.Delete(directory, true);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                // Still in use, the next run takes care of it
            }
        }
    }

    /// <summary>
    /// The file replacements of one update, until it is either kept or undone.
    /// </summary>
    internal sealed class FileSwap
    {
        private readonly string _backupDirectory;
        private readonly List<(string Target, string? Backup)> _moves = new();

        public FileSwap(string backupDirectory)
        {
            _backupDirectory = backupDirectory;
        }

        public void Record(string target, string? backup)
        {
            _moves.Add((target, backup));
        }

        /// <summary>
        /// Puts the previous files back
        /// </summary>
        public void Rollback()
        {
            for (var i = _moves.Count - 1; i >= 0; i--) {
                var (target, backup) = _moves[i];

                try {
                    if (backup == null) {
                        File.Delete(target);

                        continue;
                    }

                    if (File.Exists(backup)) {
                        File.Move(backup, target, true);
                    }
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                    // Keep restoring the other files
                }
            }

            _moves.Clear();
            StandaloneUpdater.TryDeleteDirectory(_backupDirectory);
        }

        /// <summary>
        /// Keeps the new files and drops the previous ones
        /// </summary>
        public void Commit()
        {
            _moves.Clear();

            try {
                File.WriteAllText(Path.Combine(_backupDirectory, StandaloneUpdater.CommittedMarker), string.Empty);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) {
                return;
            }

            StandaloneUpdater.TryDeleteDirectory(_backupDirectory);
        }
    }

    /// <summary>
    /// An update that cannot go on, with a message meant for the user.
    /// </summary>
    internal sealed class UpdateException : Exception
    {
        public UpdateException(string message)
            : base(message)
        {
        }
    }
}
