// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class StartReadyFileTests
    {
        [Fact]
        public async Task ReadyFile_Describes_Running_Instance_And_Is_Removed_On_Exit()
        {
            var directory = Directory.CreateTempSubdirectory("fluxzy-ready-");
            var readyFile = Path.Combine(directory.FullName, "sub", "ready.json");
            var outputFile = Path.Combine(directory.FullName, "out.fxzy");

            try {
                var commandLineHost = new FluxzyCommandLineHost(
                    new[] { "start", "-l", "127.0.0.1:0", "-o", outputFile, "--ready-file", readyFile }, null);

                string caCertificatePath;

                await using (var fluxzyInstance = await commandLineHost.Run()) {
                    var content = ReadyFileContent.TryRead(readyFile);

                    Assert.NotNull(content);
                    Assert.Equal(Environment.ProcessId, content!.Pid);
                    Assert.Equal(outputFile, content.OutputFile);
                    Assert.NotNull(content.DumpDirectory);

                    var endPoint = Assert.Single(content.Endpoints);

                    Assert.Equal("127.0.0.1", endPoint.Address);
                    Assert.Equal(fluxzyInstance.ListenPort, endPoint.Port);

                    caCertificatePath = content.CaCertificatePath!;

                    Assert.Contains("BEGIN CERTIFICATE", await File.ReadAllTextAsync(caCertificatePath));

                    using var proxiedHttpClient = new ProxiedHttpClient(endPoint.Port);

                    using var response = await proxiedHttpClient.Client.GetAsync(TestConstants.TestDomain);

                    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                }

                Assert.Equal(0, await commandLineHost.ExitCode);
                Assert.True(File.Exists(outputFile));
                Assert.False(File.Exists(readyFile));
                Assert.False(File.Exists(caCertificatePath));
            }
            finally {
                directory.Delete(true);
            }
        }
    }
}
