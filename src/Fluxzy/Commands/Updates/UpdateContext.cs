// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Fluxzy.Cli.Commands.Updates
{
    /// <summary>
    /// What the update command knows of the machine and does to it, gathered here so that
    /// tests replace it.
    /// </summary>
    internal sealed class UpdateContext
    {
        public string BaseDirectory { get; init; } = AppContext.BaseDirectory;

        public string? ProcessPath { get; init; } = Environment.ProcessPath;

        public int ProcessId { get; init; } = Environment.ProcessId;

        public Version CurrentVersion { get; init; } = ReadCurrentVersion();

        /// <summary>
        /// The runtime identifier of the release archives, null when none is built for this
        /// machine
        /// </summary>
        public string? RuntimeIdentifier { get; init; } = ResolveRuntimeIdentifier();

        public Func<HttpMessageHandler> CreateHttpHandler { get; init; } = () => new SocketsHttpHandler();

        /// <summary>
        /// Runs a command to its end and returns what it wrote
        /// </summary>
        public Func<string, IReadOnlyList<string>, CapturedRun> Capture { get; init; } = DefaultCapture;

        /// <summary>
        /// Runs a command attached to the terminal and returns its exit code. With the last
        /// argument set, its standard output goes to standard error, leaving ours to JSON.
        /// </summary>
        public Func<string, IReadOnlyList<string>, bool, int> RunAttached { get; init; } = DefaultRunAttached;

        /// <summary>
        /// Starts a command that outlives this process
        /// </summary>
        public Action<string, IReadOnlyList<string>> StartDetached { get; init; } = DefaultStartDetached;

        /// <summary>
        /// Tells whether the fluxzy at this path starts
        /// </summary>
        public Func<string, bool> SmokeTest { get; init; } = DefaultSmokeTest;

        private static Version ReadCurrentVersion()
        {
            var assembly = typeof(UpdateContext).Assembly;

            // The file version is the 4 part version releases are tagged with, the assembly
            // version only keeps major and minor
            var fileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;

            return Version.TryParse(fileVersion, out var version)
                ? version
                : assembly.GetName().Version ?? new Version(0, 0);
        }

        private static string? ResolveRuntimeIdentifier()
        {
            if (RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.OrdinalIgnoreCase)) {
                return null;
            }

            var os = OperatingSystem.IsWindows() ? "win"
                : OperatingSystem.IsMacOS() ? "osx"
                : OperatingSystem.IsLinux() ? "linux"
                : null;

            var architecture = RuntimeInformation.ProcessArchitecture switch {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                Architecture.X86 when OperatingSystem.IsWindows() => "x86",
                _ => null
            };

            return os == null || architecture == null ? null : $"{os}-{architecture}";
        }

        private static Process Start(ProcessStartInfo startInfo, IReadOnlyList<string> arguments)
        {
            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }

            try {
                return Process.Start(startInfo)
                       ?? throw new UpdateException($"Could not start `{startInfo.FileName}`");
            }
            catch (Win32Exception) {
                throw new UpdateException($"`{startInfo.FileName}` was not found");
            }
        }

        private static CapturedRun DefaultCapture(string fileName, IReadOnlyList<string> arguments)
        {
            using var process = Start(new ProcessStartInfo(fileName) {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                UseShellExecute = false
            }, arguments);

            process.StandardInput.Close();

            var standardError = process.StandardError.ReadToEndAsync();
            var standardOutput = process.StandardOutput.ReadToEnd();

            process.WaitForExit();

            return new CapturedRun(process.ExitCode, standardOutput, standardError.GetAwaiter().GetResult());
        }

        private static int DefaultRunAttached(
            string fileName, IReadOnlyList<string> arguments, bool standardOutputToError)
        {
            using var process = Start(new ProcessStartInfo(fileName) {
                RedirectStandardOutput = standardOutputToError,
                UseShellExecute = false
            }, arguments);

            if (standardOutputToError) {
                using var error = Console.OpenStandardError();

                process.StandardOutput.BaseStream.CopyTo(error);
            }

            process.WaitForExit();

            return process.ExitCode;
        }

        private static void DefaultStartDetached(string fileName, IReadOnlyList<string> arguments)
        {
            using var process = Start(new ProcessStartInfo(fileName) {
                UseShellExecute = false
            }, arguments);
        }

        private static bool DefaultSmokeTest(string executablePath)
        {
            try {
                using var process = Start(new ProcessStartInfo(executablePath) {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false
                }, new[] { "--version" });

                process.StandardOutput.ReadToEndAsync();
                process.StandardError.ReadToEndAsync();

                if (!process.WaitForExit(60_000)) {
                    process.Kill(true);

                    return false;
                }

                return process.ExitCode == 0;
            }
            catch (Exception e) when (e is UpdateException or InvalidOperationException) {
                return false;
            }
        }
    }

    internal sealed record CapturedRun(int ExitCode, string StandardOutput, string StandardError);
}
