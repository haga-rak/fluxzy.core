// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class ErrorOutputTests
    {
        private const string Archive = "_Files/Archives/pink-floyd.fxzy";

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
        public async Task Argument_Error_Gives_The_Message_And_A_Hint_Not_The_Help()
        {
            var (exitCode, standardOutput, standardError) = await Invoke("dissect", "not-there.fxzy");

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, standardOutput);

            Assert.Equal(
                "Input file or directory \"not-there.fxzy\" does not exists\n" +
                "Run `fluxzy dissect --help` for usage.\n",
                standardError.Replace("\r\n", "\n"));
        }

        [Fact]
        public async Task Hint_Names_The_Subcommand()
        {
            var (exitCode, _, standardError) = await Invoke("dissect", "summary");

            Assert.Equal(1, exitCode);
            Assert.Contains("Run `fluxzy dissect summary --help` for usage.", standardError);
        }

        [Fact]
        public async Task Argument_Error_Is_Json_When_Json_Is_Asked()
        {
            var (exitCode, standardOutput, standardError) = await Invoke("dissect", "not-there.fxzy", "--json");

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, standardOutput);

            using var document = JsonDocument.Parse(standardError);
            var error = document.RootElement.GetProperty("error");

            Assert.Equal("usage", error.GetProperty("kind").GetString());
            Assert.Contains("not-there.fxzy", error.GetProperty("message").GetString());
            Assert.Equal("fluxzy dissect --help", error.GetProperty("help").GetString());
        }

        [Fact]
        public async Task Failure_Is_Json_When_Json_Is_Asked()
        {
            var (exitCode, _, standardError) = await Invoke("dissect", Archive, "--status", "bogus", "--ndjson");

            Assert.Equal(1, exitCode);

            using var document = JsonDocument.Parse(standardError);
            var error = document.RootElement.GetProperty("error");

            Assert.Equal("failure", error.GetProperty("kind").GetString());
            Assert.Contains("Invalid status filter", error.GetProperty("message").GetString());
            Assert.False(error.TryGetProperty("help", out _));
        }

        [Fact]
        public async Task Failure_Is_Text_Otherwise()
        {
            var (exitCode, _, standardError) = await Invoke("dissect", Archive, "--status", "bogus");

            Assert.Equal(1, exitCode);
            Assert.StartsWith("Invalid status filter \"bogus\"", standardError);
        }

        [Fact]
        public async Task Without_Any_Argument_The_Help_Is_Still_Shown()
        {
            var (exitCode, standardOutput, standardError) = await Invoke();

            Assert.Equal(1, exitCode);
            Assert.Contains("Required command was not provided.", standardError);
            Assert.Contains("Commands:", standardOutput);
        }

        [Fact]
        public async Task Help_Option_Is_Unchanged()
        {
            var (exitCode, standardOutput, standardError) = await Invoke("dissect", "--help");

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, standardError);
            Assert.Contains("Usage:", standardOutput);
        }
    }
}
