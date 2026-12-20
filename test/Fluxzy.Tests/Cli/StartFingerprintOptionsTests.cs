// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Readers;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Fluxzy.Tests.UnitTests.ClientHello;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    /// <summary>
    ///     The options of start and run about the TLS fingerprint of the client. A client goes
    ///     through the proxy with the ClientHello of a captured client, and the remote says
    ///     which ClientHello opened the connection the request came through.
    /// </summary>
    public class StartFingerprintOptionsTests : IDisposable
    {
        private const string HeaderName = "x-fluxzy-fingerprint-test";

        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-fingerprint-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static TlsClientHelloFingerprint Capture(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        private static Task<ProxyInstance> Start(params string[] args)
        {
            // The certificate of the remote is self-signed
            return new FluxzyCommandLineHost(
                new[] { "start", "-l", "127.0.0.1:0", "-k" }.Concat(args).ToArray(), null).Run();
        }

        /// <summary>
        ///     Runs a command to its end. start reports what stops it before the proxy runs on
        ///     stdout or on stderr, depending on the kind of error: both are returned together.
        /// </summary>
        private static async Task<(int ExitCode, string Output)> Run(params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            var exitCode = await FluxzyStartup.Run(args, console, CancellationToken.None);

            return (exitCode, standardOutput.GetOutput() + standardError.GetOutput());
        }

        /// <summary>
        ///     One request through the proxy, by a client that sends everything the captured
        ///     client sends.
        /// </summary>
        private static async Task<(ShapedResponse Response, UpstreamSeen Seen)> Get(
            ProxyInstance proxy, InProcessHost remote, string captureName)
        {
            var client = new AdvancedTlsSettings {
                ClientHelloMirror = ClientHelloMirror.Create(
                    Capture(captureName), BouncyCastleCapabilities.Instance, true)
            };

            var response = await TlsShapedClient.Get(
                new IPEndPoint(IPAddress.Loopback, proxy.ListenPort), "localhost", remote.Port, "/", client);

            Assert.True(response.StatusCode == 200, response.Body);

            return (response, JsonSerializer.Deserialize<UpstreamSeen>(response.Body, Json)!);
        }

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_directory.FullName, name);

            File.WriteAllText(path, content);

            return path;
        }

        private static string RuleAddingHeader(string filter, string value)
        {
            return $"""
                    rules:
                    - filter:
                    {filter}
                      actions:
                      - typeKind: AddResponseHeaderAction
                        headerName: {HeaderName}
                        headerValue: {value}
                    """;
        }

        private static string OnAnyExchange => "    typeKind: AnyFilter";

        private static string OnClientNamed(string name)
        {
            return $"""
                        typeKind: TlsClientNameFilter
                        pattern: {name}
                        operation: Exact
                    """;
        }

        private static string? Header(ShapedResponse response)
        {
            return response.Headers.TryGetValue(HeaderName, out var value) ? value : null;
        }

        [Theory]
        [InlineData("chrome")]
        [InlineData("node-tls")]
        public async Task Mirror_Fingerprint_Presents_The_Client_To_The_Remote(string name)
        {
            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start("--mirror-fingerprint");

            var (_, seen) = await Get(proxy, remote, name);

            Assert.Equal(Capture(name).Ja4, seen.Ja4);
        }

        [Fact]
        public async Task Without_The_Option_The_Remote_Sees_Fluxzy()
        {
            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start();

            var (_, chrome) = await Get(proxy, remote, "chrome");
            var (_, node) = await Get(proxy, remote, "node-tls");

            Assert.NotEqual(Capture("chrome").Ja4, chrome.Ja4);
            Assert.Equal(chrome.Ja4, node.Ja4);
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("best-effort", false)]
        [InlineData("exact", true)]
        [InlineData("Exact", true)]
        public async Task Mirror_Policy_Decides_What_Fluxzy_Cannot_Negotiate(string? policy, bool sameJa4)
        {
            // curl offers post_handshake_auth, which fluxzy cannot honour
            const string name = "curl-openssl";

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);

            await using var proxy = policy == null
                ? await Start("--mirror-fingerprint")
                : await Start("--mirror-fingerprint", "--mirror-policy", policy);

            var (_, seen) = await Get(proxy, remote, name);

            Assert.Equal(sameJa4, Capture(name).Ja4 == seen.Ja4);
        }

        [Fact]
        public async Task Mirror_Policy_Applies_To_The_Action_Of_A_Rule_File()
        {
            var ruleFile = WriteFile("rule.yaml",
                """
                rules:
                - filter:
                    typeKind: AnyFilter
                  actions:
                  - typeKind: MirrorClientFingerprintAction
                """);

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start("-r", ruleFile, "--mirror-policy", "exact");

            var (_, seen) = await Get(proxy, remote, "curl-openssl");

            Assert.Equal(Capture("curl-openssl").Ja4, seen.Ja4);
        }

        [Fact]
        public async Task The_Rule_File_Has_The_Last_Word_Over_Mirror_Fingerprint()
        {
            var ruleFile = WriteFile("rule.yaml",
                """
                rules:
                - filter:
                    typeKind: AnyFilter
                  actions:
                  - typeKind: ImpersonateAction
                    nameOrConfigFile: Chrome_Windows_131
                """);

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var mirroring = await Start("--mirror-fingerprint");
            await using var impersonating = await Start("--mirror-fingerprint", "-r", ruleFile);

            var (_, mirrored) = await Get(mirroring, remote, "node-tls");
            var (_, impersonated) = await Get(impersonating, remote, "node-tls");

            Assert.Equal(Capture("node-tls").Ja4, mirrored.Ja4);
            Assert.NotEqual(Capture("node-tls").Ja4, impersonated.Ja4);
            Assert.StartsWith("t13d", impersonated.Ja4);
        }

        [Fact]
        public async Task Mirror_Fingerprint_Stays_When_The_Rule_File_Is_Applied_Again()
        {
            var ruleFile = WriteFile("rule.yaml", RuleAddingHeader(OnAnyExchange, "first"));

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start("--mirror-fingerprint", "-r", ruleFile, "--watch-rules");

            var (firstResponse, _) = await Get(proxy, remote, "chrome");

            Assert.Equal("first", Header(firstResponse));

            var reloaded = proxy.WaitForRegexOnStandardOutput("(Rules reloaded)", 20);

            await File.WriteAllTextAsync(ruleFile, RuleAddingHeader(OnAnyExchange, "second"));
            await reloaded;

            var (secondResponse, seen) = await Get(proxy, remote, "chrome");

            Assert.Equal("second", Header(secondResponse));
            Assert.Equal(Capture("chrome").Ja4, seen.Ja4);
        }

        [Fact]
        public async Task Mirror_Fingerprint_Is_Rejected_Without_Decryption()
        {
            var (exitCode, output) = await Run(
                "start", "-l", "127.0.0.1:0", "--mirror-fingerprint", "--skip-ssl-decryption");

            Assert.Equal(1, exitCode);
            Assert.Contains("--mirror-fingerprint", output);
        }

        [Fact]
        public async Task An_Unknown_Mirror_Policy_Is_Rejected()
        {
            var (exitCode, output) = await Run(
                "start", "-l", "127.0.0.1:0", "--mirror-policy", "strict");

            Assert.NotEqual(0, exitCode);
            Assert.Contains("Invalid mirror policy 'strict'", output);
        }

        [Theory]
        [InlineData("best-effort", FingerprintMirrorPolicy.BestEffort)]
        [InlineData("BEST_EFFORT", FingerprintMirrorPolicy.BestEffort)]
        [InlineData("BestEffort", FingerprintMirrorPolicy.BestEffort)]
        [InlineData("exact", FingerprintMirrorPolicy.Exact)]
        public void A_Mirror_Policy_Is_Read_As_The_Command_Line_And_The_Settings_Write_It(
            string value, FingerprintMirrorPolicy expected)
        {
            Assert.True(StartCommandOptions.TryParseMirrorPolicy(value, out var policy));
            Assert.Equal(expected, policy);
        }

        [Theory]
        [InlineData("")]
        [InlineData("1")]
        [InlineData("exactly")]
        public void What_Is_Not_A_Mirror_Policy_Is_Not_Read(string value)
        {
            Assert.False(StartCommandOptions.TryParseMirrorPolicy(value, out _));
        }

        [Fact]
        public async Task Tls_Client_Db_Adds_Its_Clients_To_The_Ones_Of_Fluxzy()
        {
            var builtInName = TlsClientDatabase.BuiltIn.Find(Capture("chrome").Ja4).First().Name;
            var database = WriteFile("clients.txt", $"# probes\n{Capture("node-tls").Ja4};Checkout probe;Linux\n");

            var probeRule = WriteFile("probe.yaml", RuleAddingHeader(OnClientNamed("Checkout probe"), "probe"));
            var builtInRule = WriteFile("builtin.yaml", RuleAddingHeader(OnClientNamed(builtInName), "builtin"));

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);

            await using (var proxy = await Start("--tls-client-db", database, "-r", probeRule)) {
                Assert.Equal("probe", Header((await Get(proxy, remote, "node-tls")).Response));
                Assert.Null(Header((await Get(proxy, remote, "chrome")).Response));
            }

            await using (var proxy = await Start("--tls-client-db", database, "-r", builtInRule)) {
                Assert.Equal("builtin", Header((await Get(proxy, remote, "chrome")).Response));
            }

            await using (var proxy = await Start(
                             "--tls-client-db", database, "--no-builtin-tls-clients", "-r", builtInRule)) {
                Assert.Null(Header((await Get(proxy, remote, "chrome")).Response));
            }

            await using (var proxy = await Start(
                             "--tls-client-db", database, "--no-builtin-tls-clients", "-r", probeRule)) {
                Assert.Equal("probe", Header((await Get(proxy, remote, "node-tls")).Response));
            }
        }

        [Fact]
        public async Task Without_Tls_Client_Db_A_Client_Of_The_File_Is_Not_Known()
        {
            var probeRule = WriteFile("probe.yaml", RuleAddingHeader(OnClientNamed("Checkout probe"), "probe"));

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start("-r", probeRule);

            Assert.Null(Header((await Get(proxy, remote, "node-tls")).Response));
        }

        [Fact]
        public async Task Tls_Client_Db_Change_Applies_To_The_Next_Exchanges()
        {
            var entry = $"{Capture("node-tls").Ja4};Checkout probe\n";
            var database = WriteFile("clients.txt", "# nothing yet\n");
            var ruleFile = WriteFile("probe.yaml", RuleAddingHeader(OnClientNamed("Checkout probe"), "probe"));

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);
            await using var proxy = await Start("--tls-client-db", database, "-r", ruleFile, "--watch-rules");

            Assert.Null(Header((await Get(proxy, remote, "node-tls")).Response));

            var reloaded = proxy.WaitForRegexOnStandardOutput("(TLS clients reloaded)", 20);

            await File.WriteAllTextAsync(database, entry);
            await reloaded;

            Assert.Equal("probe", Header((await Get(proxy, remote, "node-tls")).Response));

            // A file that is not valid is reported and changes nothing
            var rejected = proxy.WaitForRegexOnStandardError("(TLS client file not reloaded)", 20);

            await File.WriteAllTextAsync(database, entry + "not an entry\n");
            await rejected;

            Assert.Equal("probe", Header((await Get(proxy, remote, "node-tls")).Response));
        }

        [Fact]
        public async Task A_Tls_Client_Db_That_Is_Not_Valid_Is_Rejected_With_Its_Line()
        {
            var database = WriteFile("clients.txt", $"{Capture("chrome").Ja4};Chrome\nnot an entry\n");

            var (exitCode, output) = await Run("start", "-l", "127.0.0.1:0", "--tls-client-db", database);

            Assert.Equal(1, exitCode);
            Assert.Contains("tls-client-db", output);
            Assert.Contains("Line 2", output);
        }

        [Fact]
        public async Task A_Tls_Client_Db_That_Does_Not_Exist_Is_Rejected()
        {
            var (exitCode, output) = await Run(
                "start", "-l", "127.0.0.1:0", "--tls-client-db", Path.Combine(_directory.FullName, "missing.txt"));

            Assert.Equal(1, exitCode);
            Assert.Contains("tls-client-db", output);
        }

        [Fact]
        public async Task No_Builtin_Tls_Clients_Needs_A_File()
        {
            var (exitCode, output) = await Run("start", "-l", "127.0.0.1:0", "--no-builtin-tls-clients");

            Assert.Equal(1, exitCode);
            Assert.Contains("--tls-client-db", output);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Collect_Fingerprint_Stores_The_Ja4_Of_Every_Client(bool collect)
        {
            var dumpDirectory = Path.Combine(_directory.FullName, "dump");

            await using var remote = await UpstreamHelloSetup.StartHost(HttpProtocols.Http1AndHttp2);

            await using (var proxy = collect
                             ? await Start("-d", dumpDirectory, "--collect-fingerprint")
                             : await Start("-d", dumpDirectory)) {
                await Get(proxy, remote, "chrome");
            }

            var exchange = Assert.Single(new DirectoryArchiveReader(dumpDirectory).ReadAllExchanges());

            Assert.Equal(collect ? Capture("chrome").Ja4 : null, exchange.ClientJa4);
        }

        [Fact]
        public async Task Run_Takes_The_Fingerprint_Options()
        {
            // curl reads CURL_CA_BUNDLE with OpenSSL only, the Windows build relies on schannel
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            var outputFile = Path.Combine(_directory.FullName, "out.fxzy");
            var database = WriteFile("clients.txt", "# none\n");

            var (exitCode, _) = await Run(
                "run", "-o", outputFile, "--collect-fingerprint", "--mirror-fingerprint", "--mirror-policy",
                "exact", "--tls-client-db", database, "--no-builtin-tls-clients", "--", "curl", "-s", "-o",
                Path.Combine(_directory.FullName, "body"), TestConstants.TestDomain);

            Assert.Equal(0, exitCode);

            using var archiveReader = new FluxzyArchiveReader(outputFile);
            var exchange = Assert.Single(archiveReader.ReadAllExchanges());

            Assert.Equal(200, exchange.StatusCode);
            Assert.True(Ja4Syntax.IsValid(exchange.ClientJa4!), exchange.ClientJa4);
        }
    }
}
