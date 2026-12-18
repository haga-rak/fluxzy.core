// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Misc.Streams;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli.Dissects
{
    public class DissectFilterTests : CommandBase
    {
        private const string Archive = "_Files/Archives/pink-floyd.fxzy";

        public DissectFilterTests()
            : base("dissect")
        {
        }

        [Theory]
        [InlineData("--host", "*.wikimedia.org", 8)]
        [InlineData("--host", "EN.WIKIPEDIA.ORG", 8)]
        [InlineData("--host", "nomatch.example", 0)]
        [InlineData("--path", "/static/*", 3)]
        [InlineData("--path", "/\\.ico$/", 1)]
        [InlineData("--method", "get", 18)]
        [InlineData("--method", "POST,PUT", 0)]
        [InlineData("--status", "200", 17)]
        [InlineData("--status", "1xx", 1)]
        [InlineData("--status", "100-199,101", 1)]
        [InlineData("--status", "4xx,5xx", 0)]
        [InlineData("--content-type", "CSS", 2)]
        [InlineData("--limit", "3", 3)]
        [InlineData("--offset", "16", 2)]
        [InlineData("--url", "*wikimedia*Wiki*", 9)]
        [InlineData("--url", "/\\.ico$/", 1)]
        [InlineData("--header", "accept=*image*", 14)]
        [InlineData("--header", "ACCEPT", 17)]
        [InlineData("--header", "x-not-there", 0)]
        [InlineData("--response-header", "content-type=/javascript/", 1)]
        [InlineData("--grep", "JQuery", 4)]
        [InlineData("--grep", "/content-type: image\\/(png|webp)/", 6)]
        [InlineData("--min-duration", "60", 5)]
        [InlineData("--min-size", "10000", 2)]
        [InlineData("--since-id", "98", 3)]
        [InlineData("--from", "2024-01-01", 2)]
        [InlineData("--to", "2023-12-31T00:00:00+01:00", 16)]
        public async Task Filter_Count(string option, string value, int expected)
        {
            var runResult = await InternalRun(Archive, "--ndjson", option, value);

            Assert.Equal(0, runResult.ExitCode);

            var lines = runResult.StandardOutput.ReadAsString()
                                 .Split('\n', StringSplitOptions.RemoveEmptyEntries);

            Assert.Equal(expected, lines.Length);
        }

        [Theory]
        [InlineData("url", "45,98")]
        [InlineData("body", "98")]
        [InlineData("response-body", "98")]
        [InlineData("request-body", "")]
        [InlineData("request-headers", "45,56,57,98")]
        [InlineData("response-headers", "")]
        public async Task Grep_Looks_Where_Asked(string grepIn, string expectedIds)
        {
            var runResult = await InternalRun(Archive, "-f", "{id}", "--grep", "jquery", "--grep-in", grepIn);

            Assert.Equal(0, runResult.ExitCode);

            var ids = runResult.StandardOutput.ReadAsString()
                               .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.Equal(expectedIds, string.Join(",", ids));
        }

        [Theory]
        [InlineData("duration:desc", "92,95,93")]
        [InlineData("size:desc", "98,45,95")]
        [InlineData("id:desc", "186,184,99")]
        [InlineData("id", "45,47,49")]
        [InlineData("status", "186,45,47")]
        public async Task Sort_Orders_Before_Limit(string sort, string expectedIds)
        {
            var runResult = await InternalRun(Archive, "-f", "{id}", "--sort", sort, "--limit", "3");

            Assert.Equal(0, runResult.ExitCode);

            var ids = runResult.StandardOutput.ReadAsString()
                               .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.Equal(expectedIds, string.Join(",", ids));
        }

        [Fact]
        public async Task Sort_Puts_Exchanges_Without_Value_Last()
        {
            // The websocket exchange has no duration
            var runResult = await InternalRun(Archive, "-f", "{id}", "--sort", "duration");

            var ids = runResult.StandardOutput.ReadAsString()
                               .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.Equal(18, ids.Length);
            Assert.Equal("186", ids[^1]);
        }

        [Theory]
        [InlineData("bogus")]
        [InlineData("duration:down")]
        public async Task Invalid_Sort_Fails(string sort)
        {
            var runResult = await InternalRun(Archive, "--sort", sort);

            Assert.Equal(1, runResult.ExitCode);
        }

        [Fact]
        public async Task Header_Filters_Must_All_Match()
        {
            var runResult = await InternalRun(Archive, "-f", "{id}",
                "--header", "user-agent", "--header", "accept=*image*",
                "--response-header", "content-type=image/png");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal("96", runResult.StandardOutput.ReadAsString().Trim());
        }

        [Fact]
        public async Task Errors_Keeps_Failed_Exchanges_Only()
        {
            var runResult = await InternalRun(Archive, "--ndjson", "--errors");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal(string.Empty, runResult.StandardOutput.ReadAsString().Trim());
        }

        [Theory]
        [InlineData("--grep-in", "bogus")]
        [InlineData("--header", "=value")]
        [InlineData("--from", "not-a-date")]
        public async Task Invalid_Filter_Value_Fails(string option, string value)
        {
            var runResult = await InternalRun(Archive, "--grep", "x", option, value);

            Assert.Equal(1, runResult.ExitCode);
        }

        [Fact]
        public async Task Filters_Compose_With_Id_And_Limit()
        {
            var runResult = await InternalRun(Archive, "--ndjson",
                "--host", "upload.wikimedia.org", "--status", "2xx", "--offset", "1", "--limit", "2");

            Assert.Equal(0, runResult.ExitCode);

            var ids = runResult.StandardOutput.ReadAsString()
                               .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                               .Select(l => JsonDocument.Parse(l).RootElement)
                               .ToList();

            Assert.Equal(2, ids.Count);
            Assert.All(ids, e => Assert.Equal("upload.wikimedia.org", e.GetProperty("authority").GetString()));
        }

        [Fact]
        public async Task Filter_Works_With_Format_Output()
        {
            var runResult = await InternalRun(Archive, "-f", "{id}", "--path", "/\\.ico$/", "-u");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal("99", runResult.StandardOutput.ReadAsString().Trim());
        }

        [Fact]
        public async Task Invalid_Status_Filter_Fails()
        {
            var runResult = await InternalRun(Archive, "--status", "bogus");

            Assert.Equal(1, runResult.ExitCode);
        }
    }
}
