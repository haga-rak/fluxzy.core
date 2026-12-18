// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Misc.Streams;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli.Dissects
{
    public class DissectImportedFormatTests : CommandBase
    {
        public DissectImportedFormatTests()
            : base("dissect")
        {
        }

        private static string[] ImportDirectories()
        {
            var directory = Path.Combine(Path.GetTempPath(), "fluxzy.cli");

            return Directory.Exists(directory)
                ? Directory.GetDirectories(directory, "import-*")
                : Array.Empty<string>();
        }

        private static bool HoldsTheHarOfThisTest(string directory)
        {
            try {
                return Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
                                .Any(f => File.ReadAllText(f).Contains("httpbin.org"));
            }
            catch (IOException) {
                // Removed meanwhile, which is what is expected
                return false;
            }
        }

        [Theory]
        [InlineData("_Files/Archives/with-payload.har", "POST 200 https://httpbin.org/post")]
        [InlineData("_Files/Archives/minimal.har", "POST 302 https://extranet.2befficient.fr/ClientForm/SubmitForm")]
        [InlineData("_Files/Archives/minimal.saz", "POST 200 http://sandbox.smartizy.com:8899/global-health-check")]
        public async Task Har_And_Saz_Are_Read_Like_A_Fluxzy_Archive(string archive, string expectedFirst)
        {
            var runResult = await InternalRun(archive, "-f", "{method} {status} {url}", "--sort", "id",
                "--limit", "1");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal(expectedFirst, runResult.StandardOutput.ReadAsString().Trim());
        }

        [Fact]
        public async Task Bodies_Of_A_Har_Are_Available()
        {
            var runResult = await InternalRun("_Files/Archives/with-payload.har", "-f", "{response-body}");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Contains("\"custemail\": \"abc@abc.com\"", runResult.StandardOutput.ReadAsString());
        }

        [Fact]
        public async Task Summary_Of_A_Har_Reports_A_File_And_Leaves_No_Temp_Directory()
        {
            var before = ImportDirectories();

            var runResult = await InternalRun("summary", "_Files/Archives/with-payload.har", "--json");

            Assert.Equal(0, runResult.ExitCode);

            using var doc = JsonDocument.Parse(runResult.StandardOutput.ReadAsString());

            Assert.Equal("file", doc.RootElement.GetProperty("sourceType").GetString());
            Assert.Equal(1, doc.RootElement.GetProperty("exchanges").GetProperty("total").GetInt32());

            // Another test may be converting the same file right now, and its directory looks the same
            // as one this command would have left. Such a directory goes away by itself: only what
            // is still there after a while was left behind.
            var deadline = DateTime.UtcNow.AddSeconds(15);
            var remaining = ImportDirectories().Except(before).Where(HoldsTheHarOfThisTest).ToList();

            while (remaining.Count > 0 && DateTime.UtcNow < deadline) {
                await Task.Delay(100);

                remaining = remaining.Where(d => Directory.Exists(d) && HoldsTheHarOfThisTest(d)).ToList();
            }

            Assert.Empty(remaining);
        }
    }
}
