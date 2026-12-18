// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.CommandLine.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using Fluxzy.Core;

namespace Fluxzy.Cli.Commands
{
    public class ShellCommandBuilder
    {
        public Command Build(EnvironmentProvider environmentProvider)
        {
            var command = new Command("shell",
                "Open a shell, or run a command, whose HTTP clients go through a running fluxzy instance " +
                "and trust its root certificate");

            var proxyOption = new Option<string>(
                new[] { "--proxy", "-x" },
                description: "Address of the running fluxzy instance",
                getDefaultValue: () => "127.0.0.1:44344");

            var certFileOption = new Option<FileInfo?>(
                new[] { "--cert-file", "-c" },
                description: "Root certificate to trust (PEM or DER). " +
                             "By default, it is downloaded from the running fluxzy instance");

            var shellOption = new Option<string?>(
                new[] { "--shell", "-s" },
                description: "Shell to open. Default is the SHELL environment variable, or COMSPEC on Windows");

            var printOption = new Option<bool>(
                new[] { "--print", "-p" },
                description: "Print the environment variables instead of opening a shell. " +
                             "Usage: eval \"$(fluxzy shell --print)\"");

            var commandArgument = new Argument<string[]>(
                "command",
                description: "Command to run instead of a shell, after --") {
                Arity = ArgumentArity.ZeroOrMore
            };

            command.AddOption(proxyOption);
            command.AddOption(certFileOption);
            command.AddOption(shellOption);
            command.AddOption(printOption);
            command.AddArgument(commandArgument);

            command.SetHandler(async context => {
                var parseResult = context.ParseResult;

                var endPoint = ShellEnvironment.ParseEndPoint(parseResult.GetValueForOption(proxyOption)!);
                var certFile = parseResult.GetValueForOption(certFileOption);
                var print = parseResult.GetValueForOption(printOption);
                var childCommand = parseResult.GetValueForArgument(commandArgument);

                var certificate = certFile != null
                    ? await ShellEnvironment.ReadCertificate(certFile)
                    : await ShellEnvironment.DownloadCertificate(endPoint);

                var variables = ShellEnvironment.Build(endPoint, certificate);

                if (print) {
                    context.Console.Out.Write(ShellEnvironment.Format(variables, environmentProvider));

                    return;
                }

                string fileName;
                IEnumerable<string> arguments;

                if (childCommand.Length > 0) {
                    fileName = childCommand[0];
                    arguments = childCommand.Skip(1);
                }
                else {
                    fileName = parseResult.GetValueForOption(shellOption)
                               ?? ShellEnvironment.GetDefaultShell(environmentProvider);
                    arguments = Array.Empty<string>();

                    context.Console.Error.WriteLine(
                        $"fluxzy: {fileName} goes through http://{endPoint}. Type exit to leave.");
                }

                context.ExitCode = await Run(fileName, arguments, variables);
            });

            return command;
        }

        private static async Task<int> Run(
            string fileName, IEnumerable<string> arguments, IReadOnlyList<KeyValuePair<string, string?>> variables)
        {
            var startInfo = new ProcessStartInfo(fileName) {
                UseShellExecute = false
            };

            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }

            foreach (var (key, value) in variables) {
                if (value == null)
                    startInfo.Environment.Remove(key);
                else
                    startInfo.Environment[key] = value;
            }

            Process process;

            try {
                process = Process.Start(startInfo)
                          ?? throw new InvalidOperationException($"Unable to start {fileName}");
            }
            catch (Win32Exception e) {
                throw new InvalidOperationException($"Unable to start {fileName}: {e.Message}");
            }

            using (process) {
                // Ctrl+C belongs to the child: this process stays until it ends
                await process.WaitForExitAsync();

                return process.ExitCode;
            }
        }
    }

    public static class ShellEnvironment
    {
        public static string ParseEndPoint(string value)
        {
            var result = value.Trim();
            var schemeIndex = result.IndexOf("://", StringComparison.Ordinal);

            if (schemeIndex >= 0)
                result = result.Substring(schemeIndex + 3);

            result = result.TrimEnd('/');

            if (int.TryParse(result, out _))
                result = $"127.0.0.1:{result}";

            if (!Uri.TryCreate($"http://{result}", UriKind.Absolute, out var uri) || uri.IsDefaultPort)
                throw new ArgumentException($"Invalid proxy address `{value}`. Expected host:port.");

            return uri.Authority;
        }

        public static async Task<string> ReadCertificate(FileInfo file)
        {
            if (!file.Exists)
                throw new FileNotFoundException($"Certificate file not found: {file.FullName}");

            var content = await File.ReadAllBytesAsync(file.FullName);
            var text = Encoding.ASCII.GetString(content);

            if (text.Contains("-----BEGIN CERTIFICATE-----"))
                return NormalizePem(text);

            using var certificate =
                X509CertificateLoader.LoadCertificate(content);

            return NormalizePem(certificate.ExportCertificatePem());
        }

        public static async Task<string> DownloadCertificate(string endPoint)
        {
            using var handler = new HttpClientHandler { UseProxy = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };

            string content;

            try {
                content = await client.GetStringAsync($"http://{endPoint}/ca");
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) {
                throw new InvalidOperationException(
                    $"No fluxzy instance answers on {endPoint}. " +
                    "Start one with `fluxzy start`, or set its address with --proxy.");
            }

            if (!content.Contains("-----BEGIN CERTIFICATE-----"))
                throw new InvalidOperationException(
                    $"The instance on {endPoint} did not provide its root certificate. " +
                    "Set it with --cert-file.");

            return NormalizePem(content);
        }

        public static IReadOnlyList<KeyValuePair<string, string?>> Build(
            string endPoint, string certificatePem, string? directory = null)
        {
            directory ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "fluxzy", "shell");

            using var certificate = X509Certificate2.CreateFromPem(certificatePem);

            // Not disposed: the files have to outlive this process with --print
            var certificateAuthority =
                ExportedCertificateAuthority.Create(certificatePem, directory, certificate.Thumbprint);

            var result = RunCommandBuilder
                         .CreateEnvironmentVariables($"http://{endPoint}", certificateAuthority).ToList();

            // Node.js reads the proxy variables only when asked to
            result.Add(new("NODE_USE_ENV_PROXY", "1"));

            return result;
        }

        public static string Format(
            IReadOnlyList<KeyValuePair<string, string?>> variables, EnvironmentProvider environmentProvider)
        {
            var powerShell = OperatingSystem.IsWindows()
                             && string.IsNullOrEmpty(environmentProvider.GetEnvironmentVariable("SHELL"));

            var builder = new StringBuilder();

            foreach (var (key, value) in variables) {
                if (value == null) {
                    builder.Append(powerShell
                        ? $"Remove-Item Env:{key} -ErrorAction SilentlyContinue\n"
                        : $"unset {key}\n");

                    continue;
                }

                builder.Append(powerShell
                    ? $"$env:{key} = '{value.Replace("'", "''")}'\n"
                    : $"export {key}='{value.Replace("'", "'\\''")}'\n");
            }

            return builder.ToString();
        }

        public static string GetDefaultShell(EnvironmentProvider environmentProvider)
        {
            var shell = environmentProvider.GetEnvironmentVariable("SHELL");

            if (!string.IsNullOrEmpty(shell))
                return shell;

            if (OperatingSystem.IsWindows())
                return environmentProvider.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";

            return "/bin/sh";
        }

        private static string NormalizePem(string pem)
        {
            return pem.Replace("\r\n", "\n").Trim() + "\n";
        }
    }
}
