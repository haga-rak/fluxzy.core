// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Clients.H2;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    /// <summary>
    ///     What fluxzy rule says of the filter on the HTTP/2 fingerprint of the client.
    /// </summary>
    public class RuleCommandH2FingerprintTests : IDisposable
    {
        private const string ArchiveWithoutFingerprint = "_Files/Archives/pink-floyd.fxzy";
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-rule-h2-fingerprint-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            var exitCode = await FluxzyStartup.Run(args, console, CancellationToken.None);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        private string RuleOnFingerprint(string pattern, string operation = "exact")
        {
            var path = Path.Combine(_directory.FullName, "h2.yaml");

            File.WriteAllText(path,
                $"""
                 rules:
                 - filter:
                     typeKind: H2ClientFingerprintFilter
                     pattern: '{pattern}'
                     operation: {operation}
                   actions:
                   - typeKind: ApplyCommentAction
                     comment: selected
                 """);

            return path;
        }

        [Fact]
        public async Task Validate_Says_Nothing_About_A_Fingerprint()
        {
            var (exitCode, output, _) = await Run("rule", "validate", RuleOnFingerprint(Chromium));

            Assert.Equal(0, exitCode);
            Assert.Equal("Valid, 1 rule(s)\n", output);
        }

        [Fact]
        public async Task Validate_Warns_About_An_Exact_Pattern_That_Is_Not_A_Fingerprint()
        {
            var (exitCode, output, _) = await Run("rule", "validate", RuleOnFingerprint("m,a,s,p"));

            // A warning leaves the file valid
            Assert.Equal(0, exitCode);
            Assert.Contains("warning: `m,a,s,p` is not an HTTP/2 fingerprint", output);
            Assert.Contains("Valid, 1 rule(s)", output);

            Assert.Equal("Valid, 1 rule(s)\n",
                (await Run("rule", "validate", RuleOnFingerprint("m,a,s,p", "endsWith"))).Output);
        }

        [Fact]
        public async Task Test_Selects_The_Exchanges_Of_A_Capture_That_Holds_The_Fingerprint()
        {
            await using var capture = await ClientH2FingerprintCapture.CreateWith(
                H2Fingerprint.Parse(Firefox, new H2StreamPriority(42), 3));

            var matching = await Run("rule", "test", RuleOnFingerprint(Firefox), capture.Directory);

            Assert.Equal(0, matching.ExitCode);
            Assert.Contains("1 of 1 exchange(s)", matching.Output);
            Assert.DoesNotContain("note:", matching.Output);

            var other = await Run("rule", "test", RuleOnFingerprint(Chromium), capture.Directory);

            Assert.Contains("0 of 1 exchange(s)", other.Output);
            Assert.DoesNotContain("note:", other.Output);
        }

        [Fact]
        public async Task Test_Says_When_The_Capture_Holds_No_Fingerprint()
        {
            var (exitCode, output, _) = await Run(
                "rule", "test", RuleOnFingerprint(Chromium), ArchiveWithoutFingerprint);

            Assert.Equal(0, exitCode);
            Assert.Contains("0 of ", output);
            Assert.Contains("note: this filter reads the HTTP/2 fingerprint of the client", output);
        }
    }
}
