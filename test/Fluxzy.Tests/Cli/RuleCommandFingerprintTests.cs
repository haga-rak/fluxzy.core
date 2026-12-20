// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    /// <summary>
    ///     What fluxzy rule says of the filters on the TLS fingerprint of the client.
    /// </summary>
    public class RuleCommandFingerprintTests : IDisposable
    {
        private const string ArchiveWithoutJa4 = "_Files/Archives/pink-floyd.fxzy";

        private static readonly string NodeJa4 = ClientJa4Capture.Fingerprint("node-tls").Ja4;

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-rule-fingerprint-");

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

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_directory.FullName, name);

            File.WriteAllText(path, content);

            return path;
        }

        private string RuleOnClientNamed(string name)
        {
            return WriteFile("name.yaml",
                $"""
                 rules:
                 - filter:
                     typeKind: TlsClientNameFilter
                     pattern: {name}
                   actions:
                   - typeKind: ApplyCommentAction
                     comment: selected
                 """);
        }

        private string RuleOnClientNamedInACombination(string name)
        {
            return WriteFile("combination.yaml",
                $"""
                 rules:
                 - filter:
                     typeKind: FilterCollection
                     operation: and
                     children:
                     - typeKind: AnyFilter
                     - typeKind: TlsClientNameFilter
                       pattern: {name}
                   actions:
                   - typeKind: ApplyCommentAction
                     comment: selected
                 """);
        }

        private string RuleOnFingerprint(string pattern)
        {
            return WriteFile("fingerprint.yaml",
                $"""
                 rules:
                 - filter:
                     typeKind: TlsClientFingerprintFilter
                     pattern: {pattern}
                   actions:
                   - typeKind: ApplyCommentAction
                     comment: selected
                 """);
        }

        private string ClientFile()
        {
            return WriteFile("clients.txt", $"{NodeJa4};Checkout probe;Linux\n");
        }

        private static Task<ClientJa4Capture> CaptureOfNode()
        {
            return ClientJa4Capture.Create("node-tls", setting => setting.SetCollectTlsClientFingerprint(true));
        }

        [Fact]
        public async Task Validate_Warns_About_A_Name_No_Known_Client_Has()
        {
            var (exitCode, output, _) = await Run("rule", "validate", RuleOnClientNamed("Chrmoe"));

            // A warning leaves the file valid
            Assert.Equal(0, exitCode);
            Assert.Contains("warning: No known TLS client matches `Chrmoe`", output);
            Assert.Contains("Valid, 1 rule(s)", output);
        }

        [Fact]
        public async Task Validate_Says_Nothing_About_A_Known_Client()
        {
            var (exitCode, output, _) = await Run("rule", "validate", RuleOnClientNamed("Chrome"));

            Assert.Equal(0, exitCode);
            Assert.Equal("Valid, 1 rule(s)\n", output);
        }

        [Fact]
        public async Task Validate_Knows_The_Clients_Of_Tls_Client_Db()
        {
            var ruleFile = RuleOnClientNamedInACombination("Checkout probe");

            var (_, without, _) = await Run("rule", "validate", ruleFile);
            var (_, with, _) = await Run("rule", "validate", ruleFile, "--tls-client-db", ClientFile());

            Assert.Contains("warning: No known TLS client matches `Checkout probe`", without);
            Assert.Equal("Valid, 1 rule(s)\n", with);

            // Chrome is not a client of the file
            var (_, alone, _) = await Run(
                "rule", "validate", RuleOnClientNamed("Chrome"), "--tls-client-db", ClientFile(),
                "--no-builtin-tls-clients");

            Assert.Contains("warning: No known TLS client matches `Chrome`", alone);
        }

        [Fact]
        public async Task Validate_Warns_About_An_Exact_Fingerprint_That_Is_Not_A_Ja4()
        {
            var (exitCode, output, _) = await Run(
                "rule", "validate", RuleOnFingerprint("8944762a59231c1283eb83955660552e"), "--json");

            var root = JsonDocument.Parse(output).RootElement;
            var message = Assert.Single(root.GetProperty("messages").EnumerateArray());

            Assert.Equal(0, exitCode);
            Assert.True(root.GetProperty("valid").GetBoolean());
            Assert.Equal("warning", message.GetProperty("level").GetString());
            Assert.Contains("is not a JA4 fingerprint", message.GetProperty("message").GetString());

            Assert.Equal("Valid, 1 rule(s)\n", (await Run("rule", "validate", RuleOnFingerprint(NodeJa4))).Output);
        }

        [Theory]
        [InlineData("validate")]
        [InlineData("test")]
        public async Task Options_On_The_Client_File_That_Cannot_Be_Honoured_Are_Rejected(string command)
        {
            var ruleFile = RuleOnClientNamed("Chrome");
            var badFile = WriteFile("bad.txt", "not an entry\n");

            var args = command == "test"
                ? new[] { "rule", command, ruleFile, ArchiveWithoutJa4 }
                : new[] { "rule", command, ruleFile };

            var noFile = await Run(args.Append("--no-builtin-tls-clients").ToArray());
            var notValid = await Run(args.Concat(new[] { "--tls-client-db", badFile }).ToArray());

            Assert.Equal(1, noFile.ExitCode);
            Assert.Equal(string.Empty, noFile.Output);
            Assert.Contains("--tls-client-db", noFile.Error);

            Assert.Equal(1, notValid.ExitCode);
            Assert.Equal(string.Empty, notValid.Output);
            Assert.Contains("Line 1", notValid.Error);
        }

        [Fact]
        public async Task Start_Warns_About_A_Name_No_Known_Client_Has()
        {
            var (exitCode, output, _) = await Run(
                "start", "-l", "127.0.0.1:0", "-r", RuleOnClientNamed("Chrmoe"), "--timeout", "1");

            Assert.Equal(0, exitCode);
            Assert.Contains("No known TLS client matches `Chrmoe`", output);

            var (_, known, _) = await Run(
                "start", "-l", "127.0.0.1:0", "-r", RuleOnClientNamed("Checkout probe"), "--tls-client-db",
                ClientFile(), "--timeout", "1");

            Assert.DoesNotContain("No known TLS client", known);
        }

        [Fact]
        public async Task Test_Says_When_The_Capture_Holds_No_Ja4()
        {
            var (exitCode, output, _) = await Run("rule", "test", RuleOnClientNamed("Chrome"), ArchiveWithoutJa4);

            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal(0, exitCode);
            Assert.Equal(3, lines.Length);
            Assert.StartsWith("  0 of ", lines[1]);
            Assert.StartsWith("  note: this filter reads the TLS fingerprint of the client", lines[2]);
            Assert.Contains("--collect-fingerprint", lines[2]);

            var (_, json, _) = await Run(
                "rule", "test", RuleOnClientNamedInACombination("Chrome"), ArchiveWithoutJa4, "--json");

            var rule = Assert.Single(JsonDocument.Parse(json).RootElement.GetProperty("rules").EnumerateArray());

            Assert.Contains("--collect-fingerprint", rule.GetProperty("note").GetString());
        }

        [Fact]
        public async Task Test_Has_No_Note_For_A_Rule_That_Does_Not_Read_The_Fingerprint()
        {
            var ruleFile = WriteFile("host.yaml",
                """
                rules:
                - filter:
                    typeKind: AnyFilter
                  actions:
                  - typeKind: ApplyCommentAction
                    comment: selected
                """);

            var (_, output, _) = await Run("rule", "test", ruleFile, ArchiveWithoutJa4, "--json");

            var rule = Assert.Single(JsonDocument.Parse(output).RootElement.GetProperty("rules").EnumerateArray());

            Assert.False(rule.TryGetProperty("note", out _));
            Assert.NotEqual(0, rule.GetProperty("matchCount").GetInt32());
        }

        [Fact]
        public async Task Test_Selects_On_The_Ja4_Of_A_Capture_That_Holds_It()
        {
            using var capture = await CaptureOfNode();

            var (_, matching, _) = await Run("rule", "test", RuleOnFingerprint(NodeJa4), capture.Directory);
            var (_, other, _) = await Run(
                "rule", "test", RuleOnFingerprint("t13d1516h2_8daaf6152771_02713d6af862"), capture.Directory);

            Assert.Contains("  1 of 1 exchange(s)", matching);
            Assert.Contains("  0 of 1 exchange(s)", other);
            Assert.DoesNotContain("note:", matching + other);
        }

        [Fact]
        public async Task Test_Names_Clients_With_Tls_Client_Db()
        {
            using var capture = await CaptureOfNode();

            foreach (var ruleFile in new[] {
                         RuleOnClientNamed("Checkout probe"), RuleOnClientNamedInACombination("Checkout probe")
                     }) {
                var (_, without, _) = await Run("rule", "test", ruleFile, capture.Directory);
                var (_, with, _) = await Run(
                    "rule", "test", ruleFile, capture.Directory, "--tls-client-db", ClientFile());

                Assert.Contains("  0 of 1 exchange(s)", without);
                Assert.Contains("  1 of 1 exchange(s)", with);
            }

            // Node.js is a client of fluxzy, that the file can put aside
            var (_, builtIn, _) = await Run("rule", "test", RuleOnClientNamed("Node.js"), capture.Directory);

            var (_, alone, _) = await Run(
                "rule", "test", RuleOnClientNamed("Node.js"), capture.Directory, "--tls-client-db", ClientFile(),
                "--no-builtin-tls-clients");

            Assert.Contains("  1 of 1 exchange(s)", builtIn);
            Assert.Contains("  0 of 1 exchange(s)", alone);
        }
    }
}
