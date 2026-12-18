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
    public class StartNdJsonTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-ndjson-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        /// <summary>
        /// Runs start --ndjson, sends one request to each url, and returns what was printed
        /// </summary>
        private async Task<(JsonElement[] Lines, string StandardError)> Capture(
            string[] extraArgs, params string[] urls)
        {
            var readyFile = Path.Combine(_directory.FullName, "ready.json");
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            using var tokenSource = new CancellationTokenSource();

            var args = new[] { "start", "-l", "127.0.0.1:0", "--ndjson", "--ready-file", readyFile }
                       .Concat(extraArgs).ToArray();

            var exitCodeTask = FluxzyStartup.Run(args, console, tokenSource.Token);

            ReadyFileContent? ready = null;

            for (var i = 0; i < 200 && ready == null && !exitCodeTask.IsCompleted; i++) {
                await Task.Delay(50);
                ready = File.Exists(readyFile) ? ReadyFileContent.TryRead(readyFile) : null;
            }

            Assert.True(ready != null, standardError.GetOutput());

            using (var proxiedHttpClient = new ProxiedHttpClient(ready!.Endpoints.Single().Port)) {
                foreach (var url in urls) {
                    using var response = await proxiedHttpClient.Client.GetAsync(url);

                    await response.Content.ReadAsByteArrayAsync();
                }
            }

            // The line of an exchange is printed when it completes, which follows the response
            for (var i = 0; i < 200 && CountLines(standardOutput.GetOutput()) < urls.Length; i++) {
                await Task.Delay(50);
            }

            tokenSource.Cancel();

            Assert.Equal(0, await exitCodeTask);

            var lines = standardOutput.GetOutput()
                                      .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                                      .Select(l => JsonDocument.Parse(l).RootElement)
                                      .ToArray();

            return (lines, standardError.GetOutput());
        }

        private static int CountLines(string output)
        {
            return output.Count(c => c == '\n');
        }

        [Fact]
        public async Task One_Json_Line_Per_Completed_Exchange_And_Status_On_Stderr()
        {
            var plainUrl = $"{TestConstants.PlainHttp11}/ip";

            var (lines, standardError) = await Capture(
                new[] { "-d", Path.Combine(_directory.FullName, "dump") },
                TestConstants.TestDomain, plainUrl);

            // Stdout holds nothing but the exchanges: every line parsed as JSON
            Assert.Equal(2, lines.Length);
            Assert.Contains("Listen on", standardError);

            var urls = lines.Select(l => l.GetProperty("url").GetString()).ToList();

            Assert.Contains(TestConstants.TestDomain, urls);
            Assert.Contains(plainUrl, urls);

            foreach (var line in lines) {
                Assert.Equal(200, line.GetProperty("status").GetInt32());
                Assert.False(line.GetProperty("pending").GetBoolean());
                Assert.True(line.GetProperty("responseBodyLength").GetInt64() > 0);
                Assert.True(line.GetProperty("durationMs").GetDouble() > 0);
            }
        }

        [Fact]
        public async Task Body_Lengths_Are_Left_Out_Without_Archive()
        {
            var (lines, _) = await Capture(Array.Empty<string>(), $"{TestConstants.PlainHttp11}/ip");

            var line = Assert.Single(lines);

            Assert.Equal(200, line.GetProperty("status").GetInt32());
            Assert.False(line.TryGetProperty("responseBodyLength", out _));
            Assert.False(line.TryGetProperty("requestBodyLength", out _));
        }

        [Fact]
        public async Task NdJson_With_Pretty_Is_Rejected()
        {
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(new OutputWriterNotifier(true), standardError, "");

            var exitCode = await FluxzyStartup.Run(
                new[] { "start", "-l", "127.0.0.1:0", "--ndjson", "--pretty" }, console, CancellationToken.None);

            Assert.Equal(1, exitCode);
            Assert.Contains("--ndjson cannot be used with --pretty", standardError.GetOutput());
        }
    }
}
