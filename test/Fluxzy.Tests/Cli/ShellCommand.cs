// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class ShellCommand : CommandBase
    {
        public ShellCommand()
            : base("shell", true)
        {
        }

        [Fact]
        public async Task Print_With_Cert_File()
        {
            var certFile = ExportDefaultCertificate();

            var runResult = await InternalRun("--proxy", "127.0.0.1:1234", "--cert-file", certFile.FullName,
                "--print");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal("http://127.0.0.1:1234", ReadVariable(runResult.StdOut!, "https_proxy"));
            Assert.Equal("http://127.0.0.1:1234", ReadVariable(runResult.StdOut!, "HTTPS_PROXY"));
            Assert.Equal("1", ReadVariable(runResult.StdOut!, "NODE_USE_ENV_PROXY"));

            var certificatePath = ReadVariable(runResult.StdOut!, "NODE_EXTRA_CA_CERTS");
            var bundlePath = ReadVariable(runResult.StdOut!, "SSL_CERT_FILE");
            var certificate = File.ReadAllText(certificatePath);

            Assert.Contains("-----BEGIN CERTIFICATE-----", certificate);
            Assert.EndsWith(certificate, File.ReadAllText(bundlePath));
        }

        [Theory]
        [InlineData("{0}")]
        [InlineData("127.0.0.1:{0}")]
        [InlineData("http://127.0.0.1:{0}/")]
        public async Task Print_With_Running_Instance(string proxyFormat)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            await using var proxy = new Proxy(setting);
            var port = proxy.Run().First().Port;

            var runResult = await InternalRun("--proxy", string.Format(proxyFormat, port), "--print");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal($"http://127.0.0.1:{port}", ReadVariable(runResult.StdOut!, "https_proxy"));

            var certificatePath = ReadVariable(runResult.StdOut!, "NODE_EXTRA_CA_CERTS");

            Assert.Contains("-----BEGIN CERTIFICATE-----", File.ReadAllText(certificatePath));
        }

        [Fact]
        public async Task Fail_When_No_Instance()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint) listener.LocalEndpoint).Port;
            listener.Stop();

            var runResult = await InternalRun("--proxy", $"127.0.0.1:{port}", "--print");

            Assert.Equal(1, runResult.ExitCode);
            Assert.Contains("No fluxzy instance answers", runResult.StdErr);
        }

        [Fact]
        public async Task Fail_When_Invalid_Proxy()
        {
            var runResult = await InternalRun("--proxy", "not an address", "--print");

            Assert.Equal(1, runResult.ExitCode);
        }

        [Fact]
        public async Task Run_Command_With_Variables()
        {
            if (OperatingSystem.IsWindows())
                return;

            var certFile = ExportDefaultCertificate();
            var outFile = GetTempFile();

            var runResult = await InternalRun("--proxy", "127.0.0.1:1234", "--cert-file", certFile.FullName,
                "--", "sh", "-c", $"printf %s \"$https_proxy\" > '{outFile.FullName}'; exit 7");

            Assert.Equal(7, runResult.ExitCode);
            Assert.Equal("http://127.0.0.1:1234", File.ReadAllText(outFile.FullName));
        }

        private FileInfo ExportDefaultCertificate()
        {
            var certFile = GetTempFile();

            using (var stream = certFile.Create()) {
                new DefaultCertificateAuthorityManager().DumpDefaultCertificate(stream);
            }

            return certFile;
        }

        private static string ReadVariable(string output, string name)
        {
            var match = Regex.Match(output, $@"{name}\s?=\s?'([^']+)'");

            Assert.True(match.Success, $"{name} not found");

            return match.Groups[1].Value;
        }
    }
}
