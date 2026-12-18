// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class DiffCommandTests : IDisposable
    {
        private const string Archive = "_Files/Archives/pink-floyd.fxzy";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-diff-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Diff(
            params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            var exitCode = await FluxzyStartup.Run(new[] { "diff" }.Concat(args).ToArray(), console,
                CancellationToken.None);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        /// <summary>
        /// Captures the given urls into a dump directory, with a response header that tells the capture
        /// </summary>
        private async Task<string> Capture(string name, string variant, params string[] urls)
        {
            var directory = Path.Combine(_directory.FullName, name);

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetOutDirectory(directory);
            setting.ConfigureRule().WhenAny().Do(new AddResponseHeaderAction("x-variant", variant));

            await using (var proxy = new Proxy(setting)) {
                var endPoint = proxy.Run().First();

                using var client = new HttpClient(new HttpClientHandler {
                    Proxy = new WebProxy($"http://127.0.0.1:{endPoint.Port}")
                });

                foreach (var url in urls) {
                    using var response = await client.GetAsync(url);

                    await response.Content.ReadAsByteArrayAsync();
                }
            }

            return directory;
        }

        [Fact]
        public async Task A_Capture_Is_Identical_To_Itself()
        {
            var (exitCode, standardOutput, _) = await Diff(Archive, Archive, "--exit-code");

            Assert.Equal(0, exitCode);
            Assert.Equal("18 same, 0 changed, 0 added, 0 removed", standardOutput.Trim());
        }

        [Fact]
        public async Task Added_Removed_And_Changed_Exchanges_Are_Reported()
        {
            var ip = $"{TestConstants.PlainHttp11}/ip";
            var swagger = $"{TestConstants.PlainHttp11}/swagger/index.html";
            var missing = $"{TestConstants.PlainHttp11}/not-there";

            var a = await Capture("a", "a", ip, swagger);
            var b = await Capture("b", "b", ip, missing);

            var (exitCode, standardOutput, standardError) = await Diff(a, b, "--json", "--exit-code");

            Assert.True(exitCode == 1, standardError);

            using var doc = JsonDocument.Parse(standardOutput);
            var root = doc.RootElement;

            Assert.Equal(swagger, root.GetProperty("removed").EnumerateArray().Single().GetProperty("url").GetString());
            Assert.Equal(missing, root.GetProperty("added").EnumerateArray().Single().GetProperty("url").GetString());

            var change = root.GetProperty("changed").EnumerateArray().Single();
            var difference = change.GetProperty("differences").EnumerateArray().Single();

            Assert.Equal(ip, change.GetProperty("a").GetProperty("url").GetString());
            Assert.Equal("response-header:x-variant", difference.GetProperty("field").GetString());
            Assert.Equal("a", difference.GetProperty("a").GetString());
            Assert.Equal("b", difference.GetProperty("b").GetString());

            Assert.False(root.GetProperty("summary").GetProperty("identical").GetBoolean());
        }

        [Fact]
        public async Task Ignored_Header_And_Query_Are_Left_Out()
        {
            var a = await Capture("a", "a", $"{TestConstants.PlainHttp11}/ip?run=1");
            var b = await Capture("b", "b", $"{TestConstants.PlainHttp11}/ip?run=2");

            var (strictExitCode, strictOutput, _) = await Diff(a, b, "--exit-code");

            Assert.Equal(1, strictExitCode);
            Assert.Contains("0 same, 0 changed, 1 added, 1 removed", strictOutput);

            var (exitCode, standardOutput, _) = await Diff(a, b, "--exit-code", "--ignore-query",
                "--ignore-header", "X-Variant");

            Assert.Equal(0, exitCode);
            Assert.Equal("1 same, 0 changed, 0 added, 0 removed", standardOutput.Trim());
        }

        [Fact]
        public async Task Without_Exit_Code_Option_Differences_Return_0()
        {
            var (exitCode, standardOutput, _) = await Diff(Archive, "--id", "90,91");

            Assert.Equal(0, exitCode);
            Assert.Contains("0 same, 1 changed", standardOutput);
        }

        [Fact]
        public async Task Two_Exchanges_Of_One_Capture_Are_Compared_With_Id()
        {
            var (exitCode, standardOutput, _) = await Diff(Archive, "--id", "90,91");

            Assert.Equal(0, exitCode);

            Assert.Contains("changed  GET https://upload.wikimedia.org/wikipedia/en/thumb/4/4a/Commons-logo.svg/" +
                            "20px-Commons-logo.svg.png -> ", standardOutput);

            Assert.Contains("  response-header:content-length: 590 -> 772", standardOutput);
            Assert.Contains("  response-body: 590 bytes, sha256 ", standardOutput);

            // The url is in the first line already
            Assert.DoesNotContain("request-header::path", standardOutput);
        }

        [Fact]
        public async Task An_Exchange_Is_Identical_To_Itself()
        {
            var (exitCode, standardOutput, _) = await Diff(Archive, "--id", "90,90", "--exit-code");

            Assert.Equal(0, exitCode);
            Assert.Equal("1 same, 0 changed, 0 added, 0 removed", standardOutput.Trim());
        }

        [Theory]
        [MemberData(nameof(InvalidArguments))]
        public async Task Invalid_Arguments_Fail(string[] args)
        {
            var (exitCode, _, _) = await Diff(args);

            Assert.Equal(1, exitCode);
        }

        public static IEnumerable<object[]> InvalidArguments()
        {
            yield return new object[] { new[] { Archive } };
            yield return new object[] { new[] { Archive, "--id", "90" } };
            yield return new object[] { new[] { Archive, "--id", "1,2" } };
            yield return new object[] { new[] { Archive, "_Files/Archives/not-there.fxzy" } };
        }
    }
}
