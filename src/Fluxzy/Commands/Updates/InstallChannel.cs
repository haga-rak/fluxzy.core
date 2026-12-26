// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using Fluxzy.Cli.Dockering;
using Fluxzy.Core;

namespace Fluxzy.Cli.Commands.Updates
{
    /// <summary>
    /// How the running fluxzy was installed, which decides who is allowed to replace its files.
    /// </summary>
    internal enum InstallChannel
    {
        /// <summary>
        /// Not an installed fluxzy (run through `dotnet fluxzy.dll`, a test host...)
        /// </summary>
        Unknown = 0,

        /// <summary>
        /// An archive of the GitHub releases, extracted by the user
        /// </summary>
        Standalone,

        Npm,

        Winget,

        Homebrew,

        Container
    }

    internal static class InstallChannelDetector
    {
        /// <summary>
        /// Set by a launcher that knows the channel better than a path can tell,
        /// the npm wrapper being the first of them.
        /// </summary>
        public const string ChannelVariable = "FLUXZY_INSTALL_CHANNEL";

        public static InstallChannel Detect(
            string baseDirectory, string? processPath, EnvironmentProvider environmentProvider)
        {
            if (ContainerEnvironmentHelper.IsInContainer(environmentProvider)
                || environmentProvider.EnvironmentVariableActive("DOTNET_RUNNING_IN_CONTAINER")) {
                return InstallChannel.Container;
            }

            var declared = environmentProvider.GetEnvironmentVariable(ChannelVariable);

            if (!string.IsNullOrWhiteSpace(declared)
                && Enum.TryParse<InstallChannel>(declared.Trim(), true, out var declaredChannel)
                && Enum.IsDefined(declaredChannel)
                && declaredChannel != InstallChannel.Unknown) {
                return declaredChannel;
            }

            var normalized = baseDirectory.Replace('\\', '/');

            if (normalized.Contains("/node_modules/@fluxzy/cli-", StringComparison.OrdinalIgnoreCase)) {
                return InstallChannel.Npm;
            }

            if (normalized.Contains("/Microsoft/WinGet/Packages/", StringComparison.OrdinalIgnoreCase)) {
                return InstallChannel.Winget;
            }

            if (normalized.Contains("/Cellar/fluxzy/", StringComparison.Ordinal)) {
                return InstallChannel.Homebrew;
            }

            // The app host of a published fluxzy sits next to its assemblies. Anything else
            // (dotnet fluxzy.dll, a test host) is not an install this command may rewrite.
            if (processPath != null
                && string.Equals(Path.GetFileNameWithoutExtension(processPath), "fluxzy",
                    StringComparison.OrdinalIgnoreCase)
                && File.Exists(Path.Combine(baseDirectory, Path.GetFileName(processPath)))) {
                return InstallChannel.Standalone;
            }

            return InstallChannel.Unknown;
        }
    }
}
