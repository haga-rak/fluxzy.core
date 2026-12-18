// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Readers;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class StartStopConditionTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-stop-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Invoke(
            params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            var exitCode = await FluxzyStartup.Run(args, console, CancellationToken.None);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        [Fact]
        public async Task Timeout_Ends_The_Session_And_Packs_The_Archive()
        {
            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");
            var watch = Stopwatch.StartNew();

            var (exitCode, standardOutput, _) = await Invoke(
                "start", "-l", "127.0.0.1:0", "-o", outputFile, "--timeout", "1");

            Assert.Equal(0, exitCode);
            Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1));
            Assert.Contains("timeout of 1 s reached", standardOutput);
            Assert.True(File.Exists(outputFile));
        }

        [Fact]
        public async Task Idle_Timeout_Ends_The_Session_After_The_Last_Exchange()
        {
            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");

            var commandLineHost = new FluxzyCommandLineHost(
                new[] { "start", "-l", "127.0.0.1:0", "-o", outputFile, "--idle-timeout", "1" }, null);

            await using var fluxzyInstance = await commandLineHost.Run();

            using (var proxiedHttpClient = new ProxiedHttpClient(fluxzyInstance.ListenPort)) {
                using var response = await proxiedHttpClient.Client.GetAsync(TestConstants.TestDomain);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }

            // No cancellation from the test: the session ends by itself
            var exitCode = await commandLineHost.ExitCode.WaitAsync(TimeSpan.FromSeconds(20));

            Assert.Equal(0, exitCode);

            using var archiveReader = new FluxzyArchiveReader(outputFile);

            Assert.Single(archiveReader.ReadAllExchanges());
        }

        [Fact]
        public async Task Stop_Ends_The_Session_And_Returns_Once_The_Archive_Is_Packed()
        {
            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");
            var readyFile = Path.Combine(_directory.FullName, "ready.json");

            var commandLineHost = new FluxzyCommandLineHost(
                new[] { "start", "-l", "127.0.0.1:0", "-o", outputFile, "--ready-file", readyFile }, null);

            await using var fluxzyInstance = await commandLineHost.Run();

            using (var proxiedHttpClient = new ProxiedHttpClient(fluxzyInstance.ListenPort)) {
                using var response = await proxiedHttpClient.Client.GetAsync(TestConstants.TestDomain);
            }

            var (exitCode, standardOutput, standardError) = await Invoke("stop", readyFile);

            Assert.True(exitCode == 0, standardError);
            Assert.Contains("Session ended", standardOutput);

            // Nothing left to wait for when stop returns
            Assert.True(File.Exists(outputFile));
            Assert.False(File.Exists(readyFile));
            Assert.False(File.Exists(readyFile + ".stop"));
            Assert.Equal(0, await commandLineHost.ExitCode.WaitAsync(TimeSpan.FromSeconds(20)));

            using var archiveReader = new FluxzyArchiveReader(outputFile);

            Assert.Single(archiveReader.ReadAllExchanges());
        }

        [Fact]
        public async Task Stop_Without_Session_Fails()
        {
            var (exitCode, _, standardError) = await Invoke("stop", Path.Combine(_directory.FullName, "none.json"));

            Assert.Equal(1, exitCode);
            Assert.Contains("No running session", standardError);
        }

        [Fact]
        public async Task Stop_On_A_Session_That_Is_Gone_Fails()
        {
            var readyFile = Path.Combine(_directory.FullName, "ready.json");

            await File.WriteAllTextAsync(readyFile, "{ \"pid\": 2147483646, \"endpoints\": [] }");

            var (exitCode, _, standardError) = await Invoke("stop", readyFile);

            Assert.Equal(1, exitCode);
            Assert.Contains("not running anymore", standardError);
            Assert.False(File.Exists(readyFile + ".stop"));
        }

        [Fact]
        public async Task Run_Timeout_Ends_The_Command_And_Returns_124()
        {
            var longCommand = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? new[] { "ping", "-n", "60", "127.0.0.1" }
                : new[] { "sleep", "60" };

            var watch = Stopwatch.StartNew();

            var (exitCode, _, standardError) = await Invoke(
                new[] { "run", "--timeout", "1", "--" }.Concat(longCommand).ToArray());

            Assert.Equal(RunCommandBuilder.ExitCodeTimeout, exitCode);
            Assert.Contains("timeout of 1 s reached", standardError);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30));
        }

        [Theory]
        [InlineData("0")]
        [InlineData("-3")]
        [InlineData("abc")]
        public async Task Invalid_Timeout_Is_Rejected(string value)
        {
            var (exitCode, _, _) = await Invoke("start", "-l", "127.0.0.1:0", "--timeout", value);

            Assert.NotEqual(0, exitCode);
        }
    }
}
