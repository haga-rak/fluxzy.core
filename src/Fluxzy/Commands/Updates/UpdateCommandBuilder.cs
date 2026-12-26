// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.Dissects.Json;
using Fluxzy.Core;

namespace Fluxzy.Cli.Commands.Updates
{
    /// <summary>
    /// fluxzy update: brings fluxzy to its latest version. An install owned by a package
    /// manager (npm, winget, Homebrew) is updated by that package manager, only a standalone
    /// install has its files replaced by fluxzy itself.
    /// </summary>
    internal class UpdateCommandBuilder
    {
        public const string NpmPackage = "@fluxzy/cli";

        public const string WingetPackage = "Fluxzy.Fluxzy";

        private readonly UpdateContext _updateContext;

        public UpdateCommandBuilder(UpdateContext? updateContext = null)
        {
            _updateContext = updateContext ?? new UpdateContext();
        }

        public Command Build(EnvironmentProvider environmentProvider, CancellationToken cancellationToken)
        {
            var command = new Command("update",
                "Update fluxzy to its latest version, through the package manager it was installed with " +
                "(npm, winget, Homebrew) or by replacing a standalone install");

            var checkOption = new Option<bool>(
                "--check", () => false, "Tell whether a newer version exists, without installing it");

            var jsonOption = new Option<bool>(new[] { "--json", "-j" }, () => false, "Output as JSON");

            command.AddOption(checkOption);
            command.AddOption(jsonOption);

            command.SetHandler(async context => {
                using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, context.GetCancellationToken());

                var json = context.ParseResult.GetValueForOption(jsonOption);

                var status = await Run(environmentProvider, context.ParseResult.GetValueForOption(checkOption),
                    json, context.Console.Error, linkedSource.Token);

                context.Console.Out.Write(json
                    ? JsonSerializer.Serialize(status, DissectJsonOptions.Indented) + "\n"
                    : status.ToText() + "\n");
            });

            return command;
        }

        private async Task<UpdateStatus> Run(
            EnvironmentProvider environmentProvider, bool check, bool json,
            IStandardStreamWriter log, CancellationToken token)
        {
            var channel = InstallChannelDetector.Detect(
                _updateContext.BaseDirectory, _updateContext.ProcessPath, environmentProvider);

            using var client = new HttpClient(_updateContext.CreateHttpHandler()) {
                Timeout = TimeSpan.FromMinutes(10)
            };

            client.DefaultRequestHeaders.UserAgent.ParseAdd("fluxzy-cli");

            var source = new ReleaseSource(client);

            switch (channel) {
                case InstallChannel.Container:
                    throw new UpdateException(
                        "fluxzy runs in a container: pull a newer image instead of updating it in place.");

                case InstallChannel.Npm:
                    return await RunNpm(source, check, token);

                case InstallChannel.Homebrew:
                    return RunHomebrew(check, json);

                case InstallChannel.Winget:
                    return RunWinget(check);

                case InstallChannel.Standalone:
                    return await RunStandalone(source, channel, check, log, token);

                default:
                    if (!check) {
                        throw new UpdateException(
                            "Cannot tell how this fluxzy was installed, so it is left untouched. " +
                            $"Releases are available at {ReleaseSource.RepositoryUrl}/releases");
                    }

                    return await RunStandalone(source, channel, true, log, token);
            }
        }

        private async Task<UpdateStatus> RunNpm(ReleaseSource source, bool check, CancellationToken token)
        {
            var latest = await source.GetLatestNpmVersion(token);
            var status = CreateStatus(InstallChannel.Npm, latest);

            if (check || status.UpdateAvailable != true) {
                return status;
            }

            // Reached when the binary is called without its npm launcher, which is the one
            // running npm: it is not locked by the files npm replaces.
            throw new UpdateException(
                $"fluxzy {latest} is available. This install is managed by npm, " +
                $"update it with `npm install -g {NpmPackage}@latest`");
        }

        private UpdateStatus RunHomebrew(bool check, bool json)
        {
            var (brew, formula) = LocateHomebrew(_updateContext.BaseDirectory);

            // Without it, brew answers from the formulae it fetched last
            _updateContext.Capture(brew, new[] { "update", "--quiet" });

            var outdated = _updateContext.Capture(brew, new[] { "outdated", "--json=v2", formula });

            if (outdated.ExitCode != 0) {
                throw new UpdateException(
                    $"`brew outdated {formula}` failed: {outdated.StandardError.Trim()}");
            }

            var latest = ReadHomebrewLatest(outdated.StandardOutput);

            if (latest == null) {
                return CreateStatus(InstallChannel.Homebrew, _updateContext.CurrentVersion.ToString());
            }

            var status = new UpdateStatus {
                Channel = Format(InstallChannel.Homebrew),
                CurrentVersion = _updateContext.CurrentVersion.ToString(),
                LatestVersion = latest,
                UpdateAvailable = true
            };

            if (check) {
                return status;
            }

            var exitCode = _updateContext.RunAttached(brew, new[] { "upgrade", formula }, json);

            if (exitCode != 0) {
                throw new UpdateException($"`brew upgrade {formula}` failed with exit code {exitCode}");
            }

            return status with { Updated = true };
        }

        private UpdateStatus RunWinget(bool check)
        {
            var status = new UpdateStatus {
                Channel = Format(InstallChannel.Winget),
                CurrentVersion = _updateContext.CurrentVersion.ToString()
            };

            if (check) {
                // winget writes a localized table: only its exit code is relied on, it is 0
                // when the package is listed as upgradable
                var listed = _updateContext.Capture("winget", new[] {
                    "list", "--id", WingetPackage, "--exact", "--upgrade-available",
                    "--accept-source-agreements", "--disable-interactivity"
                });

                return status with { UpdateAvailable = listed.ExitCode == 0 };
            }

            // winget removes the files of the installed version, which Windows refuses as long
            // as this process runs: the upgrade starts once it has exited.
            _updateContext.StartDetached("powershell.exe", new[] {
                "-NoProfile", "-Command",
                $"Wait-Process -Id {_updateContext.ProcessId} -ErrorAction SilentlyContinue; " +
                $"winget upgrade --id {WingetPackage} --exact"
            });

            return status with { HandedOver = true };
        }

        private async Task<UpdateStatus> RunStandalone(
            ReleaseSource source, InstallChannel channel, bool check, IStandardStreamWriter log,
            CancellationToken token)
        {
            var (tag, latest) = await source.GetLatestRelease(token);
            var status = CreateStatus(channel, latest);

            if (check || status.UpdateAvailable != true) {
                return status;
            }

            var installDirectory = _updateContext.BaseDirectory;
            var executableName = Path.GetFileName(_updateContext.ProcessPath!);

            if (_updateContext.RuntimeIdentifier == null) {
                throw new UpdateException(
                    "No release is built for this platform. " +
                    $"See {ReleaseSource.RepositoryUrl}/releases/tag/{tag}");
            }

            var assetName = ReleaseSource.GetAssetName(latest, _updateContext.RuntimeIdentifier);
            var assetUrl = ReleaseSource.GetAssetUrl(tag, assetName);

            StandaloneUpdater.CleanLeftovers(installDirectory);

            var staging = StandaloneUpdater.CreateStagingDirectory(installDirectory);

            try {
                var archivePath = Path.Combine(staging, assetName);
                var newFiles = Path.Combine(staging, "new");

                log.WriteLine($"Downloading {assetUrl}");

                var expectedSha256 = await source.GetSha256(assetUrl, token);

                await source.Download(assetUrl, archivePath, token);
                StandaloneUpdater.VerifySha256(archivePath, expectedSha256);

                ZipFile.ExtractToDirectory(archivePath, newFiles);

                if (!File.Exists(Path.Combine(newFiles, executableName))) {
                    throw new UpdateException(
                        $"{assetName} does not contain `{executableName}`. Nothing was changed.");
                }

                // From here the install directory changes: not interrupted halfway
                var swap = StandaloneUpdater.Swap(newFiles, installDirectory);

                if (!_updateContext.SmokeTest(Path.Combine(installDirectory, executableName))) {
                    swap.Rollback();

                    throw new UpdateException(
                        $"fluxzy {latest} does not start on this machine. The previous version was restored.");
                }

                swap.Commit();

                return status with { Updated = true };
            }
            finally {
                StandaloneUpdater.TryDeleteDirectory(staging);
            }
        }

        private UpdateStatus CreateStatus(InstallChannel channel, string latest)
        {
            return new UpdateStatus {
                Channel = Format(channel),
                CurrentVersion = _updateContext.CurrentVersion.ToString(),
                LatestVersion = latest,
                UpdateAvailable = IsNewer(latest, _updateContext.CurrentVersion)
            };
        }

        /// <summary>
        /// Compares on the parts the channel publishes: npm versions have 3 of them, where
        /// GitHub releases have 4.
        /// </summary>
        internal static bool IsNewer(string latest, Version current)
        {
            if (!Version.TryParse(latest, out var latestVersion)) {
                return false;
            }

            var fieldCount = latestVersion.Revision >= 0 ? 4 : latestVersion.Build >= 0 ? 3 : 2;

            var comparable = fieldCount switch {
                4 => new Version(current.Major, current.Minor, Math.Max(current.Build, 0),
                    Math.Max(current.Revision, 0)),
                3 => new Version(current.Major, current.Minor, Math.Max(current.Build, 0)),
                _ => new Version(current.Major, current.Minor)
            };

            return latestVersion > comparable;
        }

        /// <summary>
        /// From `.../Cellar/fluxzy/1.2.3/libexec/`, the brew of that prefix and the formula name
        /// </summary>
        internal static (string Brew, string Formula) LocateHomebrew(string baseDirectory)
        {
            const string marker = "/Cellar/";

            var normalized = baseDirectory.Replace('\\', '/');
            var index = normalized.IndexOf(marker, StringComparison.Ordinal);

            if (index < 0) {
                return ("brew", "fluxzy");
            }

            var formula = normalized.Substring(index + marker.Length).Split('/')[0];
            var brew = normalized.Substring(0, index) + "/bin/brew";

            return (File.Exists(brew) ? brew : "brew", formula.Length == 0 ? "fluxzy" : formula);
        }

        /// <summary>
        /// The version brew would install, null when the formula is not outdated
        /// </summary>
        internal static string? ReadHomebrewLatest(string outdatedJson)
        {
            try {
                using var document = JsonDocument.Parse(outdatedJson);

                if (document.RootElement.TryGetProperty("formulae", out var formulae)
                    && formulae.ValueKind == JsonValueKind.Array) {
                    foreach (var formula in formulae.EnumerateArray()) {
                        if (formula.TryGetProperty("current_version", out var version)
                            && version.ValueKind == JsonValueKind.String) {
                            return version.GetString();
                        }
                    }
                }

                return null;
            }
            catch (JsonException) {
                throw new UpdateException("`brew outdated` did not answer with JSON");
            }
        }

        private static string Format(InstallChannel channel)
        {
            return channel.ToString().ToLowerInvariant();
        }
    }

    /// <summary>
    /// The outcome of `fluxzy update`, written as text or as JSON.
    /// </summary>
    internal sealed record UpdateStatus
    {
        public required string Channel { get; init; }

        public required string CurrentVersion { get; init; }

        /// <summary>
        /// Null when the package manager does not tell it
        /// </summary>
        public string? LatestVersion { get; init; }

        /// <summary>
        /// Null when the package manager was not asked
        /// </summary>
        public bool? UpdateAvailable { get; init; }

        public bool Updated { get; init; }

        /// <summary>
        /// True when the package manager goes on with the update after this process
        /// </summary>
        public bool? HandedOver { get; init; }

        public string ToText()
        {
            if (Updated) {
                return $"Updated fluxzy {CurrentVersion} -> {LatestVersion}";
            }

            if (HandedOver == true) {
                return $"{Channel} now updates fluxzy {CurrentVersion}, its output follows";
            }

            if (UpdateAvailable != true) {
                return $"fluxzy {CurrentVersion} is up to date ({Channel})";
            }

            var latest = LatestVersion == null ? "A newer fluxzy" : $"fluxzy {LatestVersion}";

            return $"{latest} is available (installed: {CurrentVersion}, {Channel}). " +
                   "Run `fluxzy update` to install it.";
        }
    }
}
