// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Threading.Tasks;
using Fluxzy.Core;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli.Certificates
{
    public class CertificateDefaultCommand : CommandBase
    {
        public CertificateDefaultCommand()
            : base("certificate", true)
        {

        }

        [Fact]
        public async Task Get()
        {
            var runResult = await InternalRun("default");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Contains("[Subject]", runResult.StdOut);
            Assert.Contains("[Private Key]", runResult.StdOut);
        }

        [Theory]
        [InlineData("_Files/Certificates/client-cert.clear.pifix", true)]
        [InlineData("_Files/Certificates/fluxzytest.txt", false)]
        [InlineData("_Files/Certificates/missing_file.txt", false)]
        public async Task Set(string certPath, bool succeed)
        {
            var directory = "set_test";

            if (System.IO.Directory.Exists(directory)) {
                System.IO.Directory.Delete(directory, true);
            }

            var environmentProvider = new DictionaryEnvironmentProvider(new () {
                ["appdata"] = directory
            });

            var runResult = await InternalRun(environmentProvider, "default", certPath);

            if (succeed) {
                Assert.Equal(0, runResult.ExitCode);
            }
            else {
                Assert.NotEqual(0, runResult.ExitCode);
            }
        }

        [Fact]
        public async Task List()
        {
            var runResult = await InternalRun("list");

            Assert.Equal(0, runResult.ExitCode);
        }

        [Fact]
        public async Task Export()
        {
            var runResult = await InternalRun("export", "defaultcert.pem");

            Assert.Equal(0, runResult.ExitCode);
        }

        [Theory]
        [InlineData("_Files/Certificates/client-cert.clear.pifix", 1)]
        [InlineData("_Files/Certificates/client-cert.pifix", 1)]
        [InlineData("_Files/Certificates/fluxzytest.txt", 1)]
        [InlineData(null, null)]
        public async Task Check(string? filePath, int? exitCode)
        {
            var runResult = filePath == null ?
                await InternalRun("check") : await InternalRun("check", filePath);

            if (exitCode != null)
                Assert.Equal(exitCode, runResult.ExitCode);
        }

        [Fact]
        public async Task Get_As_Json()
        {
            var runResult = await InternalRun("default", "--json");

            Assert.Equal(0, runResult.ExitCode);

            using var document = System.Text.Json.JsonDocument.Parse(runResult.StdOut!);
            var root = document.RootElement;

            Assert.StartsWith("CN=", root.GetProperty("subject").GetString());
            Assert.Equal(40, root.GetProperty("thumbprint").GetString()!.Length);
            Assert.True(root.GetProperty("hasPrivateKey").GetBoolean());
            Assert.True(root.GetProperty("notAfter").GetDateTime() > root.GetProperty("notBefore").GetDateTime());

            // Trust is the matter of check
            Assert.False(root.TryGetProperty("trusted", out _));
        }

        [Fact]
        public async Task List_As_Json()
        {
            var runResult = await InternalRun("list", "--json");

            Assert.Equal(0, runResult.ExitCode);

            using var document = System.Text.Json.JsonDocument.Parse(runResult.StdOut!);

            Assert.Equal(System.Text.Json.JsonValueKind.Array, document.RootElement.ValueKind);

            Assert.All(document.RootElement.EnumerateArray(), c => {
                Assert.False(string.IsNullOrEmpty(c.GetProperty("thumbprint").GetString()));
                Assert.True(c.TryGetProperty("subject", out _));
            });
        }

        [Fact]
        public async Task Check_As_Json_Tells_A_Certificate_That_Is_Not_Trusted()
        {
            var certificateFile = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                $"fluxzy-untrusted-{System.Guid.NewGuid()}.p12");

            try {
                var createResult = await InternalRun("create", certificateFile, "Fluxzy Test Not Trusted");

                Assert.Equal(0, createResult.ExitCode);

                var runResult = await InternalRun("check", certificateFile, "--json");

                Assert.Equal(1, runResult.ExitCode);

                // The output of both commands is in the same buffer: the answer is the last object
                var output = runResult.StdOut!;

                using var document = System.Text.Json.JsonDocument.Parse(output[output.IndexOf('{')..]);
                var root = document.RootElement;

                Assert.False(root.GetProperty("trusted").GetBoolean());
                Assert.Equal("CN=Fluxzy Test Not Trusted", root.GetProperty("subject").GetString());
            }
            finally {
                System.IO.File.Delete(certificateFile);
            }
        }
    }
}
