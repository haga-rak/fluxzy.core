// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Readers;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class RunCommandTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-run-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Run(
            params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            // The output must not depend on whether this machine trusts the built-in root CA,
            // that warning is covered by EmbeddedCertificateTrustWarningTests
            var environment = new OverlayEnvironmentProvider(new() {
                [EmbeddedCertificateWarning.DisableVariable] = "1"
            });

            var exitCode = await FluxzyStartup.Run(new[] { "run" }.Concat(args).ToArray(), console,
                CancellationToken.None, environment);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        private static string[] Shell(string script)
        {
            return RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? new[] { "cmd", "/c", script }
                : new[] { "sh", "-c", script };
        }

        [Fact]
        public async Task Plain_Http_Request_Of_The_Command_Is_Captured()
        {
            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");
            var url = $"{TestConstants.PlainHttp11}/ip";

            var (exitCode, standardOutput, standardError) = await Run(
                "-o", outputFile, "--", "curl", "-s", "-o", Path.Combine(_directory.FullName, "body"), url);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, standardOutput);
            Assert.Equal(string.Empty, standardError);

            using var archiveReader = new FluxzyArchiveReader(outputFile);
            var exchange = Assert.Single(archiveReader.ReadAllExchanges());

            Assert.Equal(url, exchange.FullUrl);
            Assert.Equal(200, exchange.StatusCode);
        }

        [Fact]
        public async Task Https_Request_Of_The_Command_Trusts_The_Exported_Authority()
        {
            // curl reads CURL_CA_BUNDLE with OpenSSL only, the Windows build relies on schannel
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");

            var (exitCode, _, _) = await Run(
                "-o", outputFile, "--", "curl", "-s", "-o", Path.Combine(_directory.FullName, "body"),
                TestConstants.TestDomain);

            Assert.Equal(0, exitCode);

            using var archiveReader = new FluxzyArchiveReader(outputFile);
            var exchange = Assert.Single(archiveReader.ReadAllExchanges());

            Assert.Equal(TestConstants.TestDomain, exchange.FullUrl);
            Assert.Equal(200, exchange.StatusCode);
        }

        [Fact]
        public async Task A_Valid_Rule_File_Prints_Nothing()
        {
            var ruleFile = Path.Combine(_directory.FullName, "rule.yaml");

            await File.WriteAllTextAsync(ruleFile, """
                                                   rules:
                                                   - filter:
                                                       typeKind: AnyFilter
                                                     actions:
                                                     - typeKind: AddResponseHeaderAction
                                                       headerName: x-test
                                                       headerValue: a
                                                   """);

            var (exitCode, standardOutput, standardError) = await Run(
                new[] { "-r", ruleFile, "--" }.Concat(Shell("exit 0")).ToArray());

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, standardOutput);
            Assert.Equal(string.Empty, standardError);
        }

        [Fact]
        public async Task Exit_Code_Of_The_Command_Is_Returned()
        {
            var (exitCode, _, _) = await Run(new[] { "--" }.Concat(Shell("exit 7")).ToArray());

            Assert.Equal(7, exitCode);
        }

        [Fact]
        public async Task Unknown_Command_Returns_127()
        {
            var (exitCode, _, standardError) = await Run("--", "fluxzy-no-such-command-4f1c");

            Assert.Equal(RunCommandBuilder.ExitCodeCommandNotFound, exitCode);
            Assert.Contains("fluxzy-no-such-command-4f1c", standardError);
        }

        [Fact]
        public async Task Invalid_Rule_File_Returns_125_Without_Running_The_Command()
        {
            var ruleFile = Path.Combine(_directory.FullName, "rule.yaml");
            var marker = Path.Combine(_directory.FullName, "marker");

            await File.WriteAllTextAsync(ruleFile, "rules: [ {filter: {typeKind: Nope}} ]");

            var (exitCode, _, standardError) = await Run(
                new[] { "-r", ruleFile, "--" }.Concat(Shell($"echo ran > \"{marker}\"")).ToArray());

            Assert.Equal(RunCommandBuilder.ExitCodeFluxzyFailure, exitCode);
            Assert.Contains("Nope", standardError);
            Assert.False(File.Exists(marker));
        }

        [Fact]
        public void Environment_Points_To_The_Proxy_And_The_Authority()
        {
            using var certificateAuthority = ExportedCertificateAuthority.Create(
                FluxzySetting.CreateDefault(), Guid.NewGuid().ToString());

            var variables = RunCommandBuilder.CreateEnvironmentVariables(
                    new[] { new IPEndPoint(IPAddress.Any, 4567) }, new NetworkCredential("us er", "p@ss"),
                    certificateAuthority)
                .ToDictionary(v => v.Key, v => v.Value);

            Assert.Equal("http://us%20er:p%40ss@127.0.0.1:4567", variables["HTTPS_PROXY"]);
            Assert.Equal(variables["HTTPS_PROXY"], variables["http_proxy"]);
            Assert.Null(variables["NO_PROXY"]);
            Assert.Equal(certificateAuthority.BundlePath, variables["SSL_CERT_FILE"]);
            Assert.Equal(certificateAuthority.CertificatePath, variables["NODE_EXTRA_CA_CERTS"]);

            var authority = File.ReadAllText(certificateAuthority.CertificatePath).Trim();
            var bundle = File.ReadAllText(certificateAuthority.BundlePath).Trim();

            Assert.EndsWith(authority, bundle);
            Assert.True(bundle.Length > authority.Length, "The bundle holds the system roots too");
        }

        [Fact]
        public void Proxy_Url_Of_An_Ipv6_Endpoint_Is_Bracketed()
        {
            Assert.Equal("http://[::1]:80",
                RunCommandBuilder.CreateProxyUrl(new IPEndPoint(IPAddress.IPv6Any, 80), null));
        }
    }
}
