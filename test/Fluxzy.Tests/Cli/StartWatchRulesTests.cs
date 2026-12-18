// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class StartWatchRulesTests : IDisposable
    {
        private const string HeaderName = "x-fluxzy-watch-test";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-watch-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static string RuleAddingHeader(string value)
        {
            return $"""
                    rules:
                    - filter:
                        typeKind: AnyFilter
                      actions:
                      - typeKind: AddResponseHeaderAction
                        headerName: {HeaderName}
                        headerValue: {value}
                    """;
        }

        private static async Task<string?> GetHeader(HttpClient client)
        {
            using var response = await client.GetAsync(TestConstants.TestDomain);

            return response.Headers.TryGetValues(HeaderName, out var values) ? values.Single() : null;
        }

        [Fact]
        public async Task Rule_File_Change_Applies_To_The_Next_Exchanges()
        {
            var ruleFile = Path.Combine(_directory.FullName, "rule.yaml");

            await File.WriteAllTextAsync(ruleFile, RuleAddingHeader("first"));

            var commandLineHost = new FluxzyCommandLineHost(
                new[] { "start", "-l", "127.0.0.1:0", "-r", ruleFile, "--watch-rules" }, null);

            await using var fluxzyInstance = await commandLineHost.Run();
            using var proxiedHttpClient = new ProxiedHttpClient(fluxzyInstance.ListenPort);

            Assert.Equal("first", await GetHeader(proxiedHttpClient.Client));

            var reloaded = fluxzyInstance.WaitForRegexOnStandardOutput("(Rules reloaded)", 20);

            await File.WriteAllTextAsync(ruleFile, RuleAddingHeader("second"));
            await reloaded;

            Assert.Equal("second", await GetHeader(proxiedHttpClient.Client));

            // A file that does not parse is reported and changes nothing
            var rejected = fluxzyInstance.WaitForRegexOnStandardError("(Rule file not reloaded)", 20);

            await File.WriteAllTextAsync(ruleFile, "rules: [ {filter: {typeKind: Nope}} ]");
            await rejected;

            Assert.Equal("second", await GetHeader(proxiedHttpClient.Client));
        }

        [Fact]
        public async Task Watch_Rules_Without_Rule_File_Is_Rejected()
        {
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(new OutputWriterNotifier(true), standardError,
                RuleAddingHeader("first"));

            var exitCode = await FluxzyStartup.Run(
                new[] { "start", "-l", "127.0.0.1:0", "--rule-stdin", "--watch-rules" }, console,
                CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Contains("--watch-rules", standardError.GetOutput());
        }
    }
}
