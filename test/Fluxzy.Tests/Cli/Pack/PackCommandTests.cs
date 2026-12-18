using Fluxzy.Tests.Cli.Scaffolding;
using System.Threading.Tasks;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace Fluxzy.Tests.Cli.Pack
{
    public class PackCommandTests : CommandBase
    {
        public PackCommandTests()
            : base("pack")
        {

        }

        [Fact]
        public async Task To_Fluxzy_Archive()
        {
            const string sourceDirectory = ".artefacts/tests/pink-floyd";
            var fileName = $"Drop/{nameof(To_Fluxzy_Archive)}.fxzy";

            var runResult = await InternalRun(sourceDirectory, fileName);

            Assert.Equal(0, runResult.ExitCode);
            Assert.True(File.Exists(fileName));

            // The exact archive bytes are not portable: the zip container records OS specific file
            // attributes and the deflate output depends on the runtime. Rather than pinning a hash, verify
            // the archive opens and every entry round-trips byte for byte against its source file, since the
            // packager stores the directory files verbatim.
            using var archive = new ZipArchive(File.OpenRead(fileName), ZipArchiveMode.Read);

            Assert.NotEmpty(archive.Entries);

            foreach (var entry in archive.Entries) {
                var sourcePath = Path.Combine(sourceDirectory, entry.FullName);

                Assert.True(File.Exists(sourcePath), $"Archive entry '{entry.FullName}' has no matching source file");

                using var entryStream = entry.Open();
                using var buffer = new MemoryStream();
                entryStream.CopyTo(buffer);

                Assert.Equal(File.ReadAllBytes(sourcePath), buffer.ToArray());
            }
        }

        [Fact]
        public async Task To_HttpArchive()
        {
            var fileName = $"Drop/{nameof(To_HttpArchive)}.har";

            var runResult = await InternalRun($".artefacts/tests/pink-floyd", fileName);

            Assert.Equal(0, runResult.ExitCode);
            Assert.True(File.Exists(fileName));
        }

        [Fact]
        public async Task Fluxzy_Archive_To_HttpArchive()
        {
            var fileName = $"Drop/{nameof(Fluxzy_Archive_To_HttpArchive)}.har";

            var runResult = await InternalRun("_Files/Archives/pink-floyd.fxzy", fileName);

            Assert.Equal(0, runResult.ExitCode);

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fileName));

            Assert.Equal(18, document.RootElement.GetProperty("log").GetProperty("entries").GetArrayLength());
        }

        [Fact]
        public async Task HttpArchive_To_Fluxzy_Archive()
        {
            var fileName = $"Drop/{nameof(HttpArchive_To_Fluxzy_Archive)}.fxzy";

            var runResult = await InternalRun("_Files/Archives/with-payload.har", fileName);

            Assert.Equal(0, runResult.ExitCode);

            using var archiveReader = new Fluxzy.Readers.FluxzyArchiveReader(fileName);
            var exchange = Assert.Single(archiveReader.ReadAllExchanges());

            Assert.Equal("https://httpbin.org/post", exchange.FullUrl);
        }

        [Fact]
        public async Task Unknown_Input_Fails()
        {
            var runResult = await InternalRun("_Files/Archives/test.json", "Drop/unknown-input.fxzy");

            Assert.Equal(1, runResult.ExitCode);
        }

        [Theory]
        [InlineData("--format")]
        [InlineData("-f")]
        [InlineData("f")]
        public async Task Format_Option_Overrides_The_Extension(string option)
        {
            // The extension says nothing, the option decides. "f" is the former spelling.
            var fileName = $"Drop/format-option-{option.TrimStart('-')}{option.Length}.bin";

            var runResult = await InternalRun("_Files/Archives/pink-floyd.fxzy", fileName, option, "har");

            Assert.Equal(0, runResult.ExitCode);

            using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(fileName));

            Assert.Equal(18, document.RootElement.GetProperty("log").GetProperty("entries").GetArrayLength());
        }
    }
}
