// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Cli.Commands.TlsClients;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    internal static class TlsClientCommand
    {
        public const string ChromeUserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " +
            "Chrome/131.0.0.0 Safari/537.36";

        public const string EdgeUserAgent = ChromeUserAgent + " Edg/131.0.0.0";

        public static TlsClientHelloFingerprint Capture(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        /// <summary>
        ///     The settings of a client that sends everything the captured client sends.
        /// </summary>
        public static AdvancedTlsSettings ClientOf(string name)
        {
            return new AdvancedTlsSettings {
                ClientHelloMirror = ClientHelloMirror.Create(Capture(name), BouncyCastleCapabilities.Instance, true)
            };
        }

        /// <summary>
        ///     Runs fluxzy tls-client with these arguments, to its end.
        /// </summary>
        public static async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, "");

            var exitCode = await FluxzyStartup.Run(
                new[] { "tls-client" }.Concat(args).ToArray(), console, CancellationToken.None);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        public static string[] Lines(string output)
        {
            return output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public class TlsClientListAndLookupTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-tls-client-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_directory.FullName, name);

            File.WriteAllText(path, content);

            return path;
        }

        [Fact]
        public async Task List_Prints_A_File_That_Holds_The_Known_Clients()
        {
            var (exitCode, output, error) = await TlsClientCommand.Run("list");

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, error);
            Assert.Equal(TlsClientDatabase.BuiltIn.Entries, TlsClientDatabase.Parse(output).Entries);
            Assert.Equal(TlsClientDatabase.BuiltIn.Entries.Count, TlsClientCommand.Lines(output).Length);
        }

        [Fact]
        public async Task List_Keeps_What_Search_Finds()
        {
            var (_, output, _) = await TlsClientCommand.Run("list", "--search", "FIREFOX");

            var entries = TlsClientDatabase.Parse(output).Entries;

            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.Equal("Firefox", e.Name));
            Assert.Equal(TlsClientDatabase.BuiltIn.Entries.Count(e => e.Name == "Firefox"), entries.Count);
        }

        [Fact]
        public async Task List_Reads_The_File_Of_Tls_Client_Db()
        {
            var ja4 = TlsClientCommand.Capture("node-tls").Ja4;
            var file = WriteFile("clients.txt", $"{ja4};Checkout probe;Linux\n");

            var (_, added, _) = await TlsClientCommand.Run("list", "--tls-client-db", file);
            var (_, alone, _) = await TlsClientCommand.Run(
                "list", "--tls-client-db", file, "--no-builtin-tls-clients");

            Assert.Equal(TlsClientDatabase.BuiltIn.Entries.Count + 1, TlsClientCommand.Lines(added).Length);
            Assert.Equal($"{ja4};Checkout probe;Linux\n", alone);
        }

        [Fact]
        public async Task List_As_Json()
        {
            var (_, output, _) = await TlsClientCommand.Run("list", "--json", "--search", "headless");

            var entry = Assert.Single(JsonDocument.Parse(output).RootElement.EnumerateArray());

            Assert.Equal("Chrome", entry.GetProperty("name").GetString());
            Assert.Equal("Linux", entry.GetProperty("platform").GetString());
            Assert.Equal("158 (headless shell)", entry.GetProperty("version").GetString());
            Assert.True(Ja4Syntax.IsValid(entry.GetProperty("ja4").GetString()));
        }

        [Fact]
        public async Task List_Prints_The_Http2_Fingerprint_Of_A_Client_Seen_With_One()
        {
            var ja4 = TlsClientCommand.Capture("chrome").Ja4;

            var lines =
                $"{ja4};Checkout probe;Linux;3;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p\n" +
                $"{ja4};Other probe\n";

            var file = WriteFile("clients.txt", lines);

            var (_, output, _) = await TlsClientCommand.Run(
                "list", "--tls-client-db", file, "--no-builtin-tls-clients");

            var (_, json, _) = await TlsClientCommand.Run(
                "list", "--tls-client-db", file, "--no-builtin-tls-clients", "--json");

            // The output is the file
            Assert.Equal(lines, output);

            var entries = JsonDocument.Parse(json).RootElement.EnumerateArray().ToList();

            Assert.Equal(2, entries.Count);

            // As the filter and a capture give it
            Assert.Equal(
                "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p",
                entries[0].GetProperty("h2Fingerprint").GetString());

            Assert.False(entries[1].TryGetProperty("h2Fingerprint", out _));
        }

        [Fact]
        public async Task List_Search_Finds_A_Client_On_Its_Http2_Fingerprint()
        {
            var (_, output, _) = await TlsClientCommand.Run("list", "--search", "|m,s,a,p");

            var entries = TlsClientDatabase.Parse(output).Entries;

            Assert.Contains(entries, e => e.Name == "curl");
            Assert.All(entries, e => Assert.EndsWith("|m,s,a,p", e.H2Fingerprint));
        }

        [Fact]
        public async Task A_File_With_An_Http2_Fingerprint_As_Other_Tools_Print_It_Is_Rejected_With_How_To_Write_It()
        {
            var ja4 = TlsClientCommand.Capture("chrome").Ja4;

            var file = WriteFile(
                "clients.txt", $"{ja4};Checkout probe;Linux;3;1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p\n");

            var (exitCode, _, error) = await TlsClientCommand.Run("list", "--tls-client-db", file);

            Assert.Equal(1, exitCode);
            Assert.Contains("Line 1", error);
            Assert.Contains("separated by `,`", error);
        }

        [Theory]
        [InlineData("list", "--no-builtin-tls-clients")]
        [InlineData("lookup", "t13d1516h2_8daaf6152771_02713d6af862", "--no-builtin-tls-clients")]
        [InlineData("scan", "_Files/Archives/pink-floyd.fxzy", "--no-builtin-tls-clients")]
        [InlineData("listen", "--no-builtin-tls-clients")]
        public async Task No_Builtin_Tls_Clients_Needs_A_File(params string[] args)
        {
            var (exitCode, output, error) = await TlsClientCommand.Run(args);

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.Contains("--tls-client-db", error);
        }

        [Fact]
        public async Task A_File_That_Is_Not_Valid_Is_Rejected_With_Its_Line()
        {
            var file = WriteFile("clients.txt", "# clients\nnot an entry\n");

            var (exitCode, _, error) = await TlsClientCommand.Run("list", "--tls-client-db", file);

            Assert.Equal(1, exitCode);
            Assert.Contains("Line 2", error);
        }

        [Fact]
        public async Task Lookup_Names_A_Known_Fingerprint()
        {
            var entry = TlsClientDatabase.BuiltIn.Entries.First(e => e.Version == "158 (headless shell)");

            // Upper case and spaces around are accepted
            var (exitCode, output, _) = await TlsClientCommand.Run("lookup", $" {entry.Ja4.ToUpperInvariant()} ");

            Assert.Equal(0, exitCode);

            Assert.Equal(new[] {
                entry.Ja4,
                "TLS 1.3 over TCP, server name sent, 15 cipher suite(s), 16 extension(s), ALPN h2",
                "Chrome Linux 158 (headless shell)"
            }, TlsClientCommand.Lines(output));
        }

        [Fact]
        public async Task Lookup_Of_A_Fingerprint_Nobody_Is_Known_To_Send_Exits_With_1()
        {
            const string ja4 = "t12i0203h1_0123456789ab_0123456789ab";

            var (exitCode, output, error) = await TlsClientCommand.Run("lookup", ja4);

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, error);

            Assert.Equal(new[] {
                ja4,
                "TLS 1.2 over TCP, no server name, 2 cipher suite(s), 3 extension(s), ALPN http/1.1",
                "(unknown)"
            }, TlsClientCommand.Lines(output));
        }

        [Fact]
        public async Task Lookup_With_The_Http2_Fingerprint_Names_The_Client_Known_To_Send_Both()
        {
            const string ja4 = "t13d1516h2_8daaf6152771_d8a2da3f94cd";

            // With the setting Chrome 139 draws for each connection, which is not compared
            var (exitCode, output, _) = await TlsClientCommand.Run(
                "lookup", ja4, "--h2", "1:65536;2:0;4:6291456;6:262144;6794:1827553265|15663105|0|m,a,s,p");

            Assert.Equal(0, exitCode);
            Assert.Contains("Chrome Windows 139", TlsClientCommand.Lines(output).Skip(2));
        }

        [Fact]
        public async Task Lookup_With_Another_Http2_Fingerprint_Than_The_Known_Client_Exits_With_1()
        {
            const string ja4 = "t13d1516h2_8daaf6152771_d8a2da3f94cd";
            const string curl = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";

            var (exitCode, output, error) = await TlsClientCommand.Run("lookup", ja4, "--h2", curl);

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, error);

            var lines = TlsClientCommand.Lines(output).Skip(2).ToList();

            Assert.Equal("(unknown)", lines[0]);

            Assert.Contains(
                "Chrome Windows 139 sends this JA4 with another HTTP/2 fingerprint: " +
                "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p", lines.Skip(1));

            var (jsonExitCode, json, _) = await TlsClientCommand.Run("lookup", ja4, "--h2", curl, "--json");

            var root = JsonDocument.Parse(json).RootElement;

            Assert.Equal(1, jsonExitCode);
            Assert.Equal(curl, root.GetProperty("h2Fingerprint").GetString());
            Assert.Equal(0, root.GetProperty("clients").GetArrayLength());

            var tlsOnly = root.GetProperty("tlsOnlyClients").EnumerateArray()
                              .First(c => c.GetProperty("version").GetString() == "139");

            Assert.Equal("Chrome", tlsOnly.GetProperty("name").GetString());

            Assert.Equal(
                "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p",
                tlsOnly.GetProperty("h2Fingerprint").GetString());
        }

        [Fact]
        public async Task Lookup_With_An_Http2_Fingerprint_Still_Names_A_Client_Known_On_Its_Ja4_Alone()
        {
            // Chrome 131 on Windows has no HTTP/2 fingerprint in the database of fluxzy
            var (exitCode, output, _) = await TlsClientCommand.Run(
                "lookup", "t13d1516h2_8daaf6152771_02713d6af862", "--h2", "3:100;4:65536;2:0|1048510465|0|m,s,a,p",
                "--json");

            var root = JsonDocument.Parse(output).RootElement;

            Assert.Equal(0, exitCode);
            Assert.True(root.GetProperty("clients").GetArrayLength() >= 3);
            Assert.Equal(0, root.GetProperty("tlsOnlyClients").GetArrayLength());
        }

        [Fact]
        public async Task Lookup_Without_Http2_Fingerprint_Says_Nothing_Of_It()
        {
            var (_, output, _) = await TlsClientCommand.Run(
                "lookup", "t13d1516h2_8daaf6152771_d8a2da3f94cd", "--json");

            var root = JsonDocument.Parse(output).RootElement;

            Assert.False(root.TryGetProperty("h2Fingerprint", out _));
            Assert.False(root.TryGetProperty("tlsOnlyClients", out _));
            Assert.NotEqual(0, root.GetProperty("clients").GetArrayLength());
        }

        [Fact]
        public async Task Lookup_Of_What_Is_Not_An_Http2_Fingerprint_Exits_With_2()
        {
            var (exitCode, output, error) = await TlsClientCommand.Run(
                "lookup", "t13d1516h2_8daaf6152771_d8a2da3f94cd", "--h2", "chromium");

            Assert.Equal(2, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.Contains("`chromium` is not an HTTP/2 fingerprint", error);
        }

        [Fact]
        public async Task Lookup_Of_What_Is_Not_A_Ja4_Exits_With_2()
        {
            var (exitCode, output, error) = await TlsClientCommand.Run("lookup", "771,4865-4866,0-23,29,0");

            Assert.Equal(2, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.Contains("is not a JA4 fingerprint", error);
        }

        [Fact]
        public async Task Lookup_As_Json()
        {
            var ja4 = TlsClientCommand.Capture("node-tls").Ja4;
            var file = WriteFile("clients.txt", $"{ja4};Checkout probe;Linux;3\n{ja4};Other probe\n");

            var (exitCode, output, _) = await TlsClientCommand.Run(
                "lookup", ja4, "--json", "--tls-client-db", file, "--no-builtin-tls-clients");

            var root = JsonDocument.Parse(output).RootElement;
            var clients = root.GetProperty("clients").EnumerateArray().ToList();

            Assert.Equal(0, exitCode);
            Assert.Equal(ja4, root.GetProperty("ja4").GetString());
            Assert.Equal("TCP", root.GetProperty("transport").GetString());
            Assert.StartsWith("TLS 1.", root.GetProperty("tlsVersion").GetString());
            Assert.True(root.GetProperty("serverName").GetBoolean());
            Assert.Equal(int.Parse(ja4.Substring(4, 2)), root.GetProperty("cipherSuites").GetInt32());
            Assert.Equal(int.Parse(ja4.Substring(6, 2)), root.GetProperty("extensions").GetInt32());

            Assert.Equal(2, clients.Count);
            Assert.Equal("Checkout probe", clients[0].GetProperty("name").GetString());
            Assert.Equal("3", clients[0].GetProperty("version").GetString());
            Assert.Equal("Other probe", clients[1].GetProperty("name").GetString());
            Assert.False(clients[1].TryGetProperty("platform", out _));
        }

        [Theory]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862", "TLS 1.3", "TCP", true, 15, 16, "h2")]
        [InlineData("q13d0312h3_55b375c5d22e_06cda9e17597", "TLS 1.3", "QUIC", true, 3, 12, "h3")]
        [InlineData("t10i990000_0123456789ab_0123456789ab", "TLS 1.0", "TCP", false, 99, 0, null)]
        [InlineData("dd2d0101dt_0123456789ab_0123456789ab", "DTLS 1.2", "DTLS", true, 1, 1, "dt")]
        [InlineData("ts3i0100h1_0123456789ab_0123456789ab", "SSL 3.0", "TCP", false, 1, 0, "http/1.1")]
        public void A_Ja4_Is_Described(
            string ja4, string tlsVersion, string transport, bool serverName, int cipherSuites, int extensions,
            string? alpn)
        {
            Assert.True(Ja4Syntax.IsValid(ja4));

            var description = Ja4Description.Read(ja4);

            Assert.Equal(tlsVersion, description.TlsVersion);
            Assert.Equal(transport, description.Transport);
            Assert.Equal(serverName, description.ServerName);
            Assert.Equal(cipherSuites, description.CipherSuites);
            Assert.Equal(extensions, description.Extensions);
            Assert.Equal(alpn, description.Alpn);
        }

        [Theory]
        [InlineData(TlsClientCommand.ChromeUserAgent, "Chrome", "Windows", "131")]
        [InlineData(TlsClientCommand.EdgeUserAgent, "Edge", "Windows", "131")]
        [InlineData("Mozilla/5.0 (X11; Ubuntu; Linux x86_64; rv:142.0) Gecko/20100101 Firefox/142.0",
            "Firefox", "Linux", "142")]
        [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) " +
                    "Version/18.1 Safari/605.1.15", "Safari", "macOS", "18")]
        [InlineData("curl/8.21.0", "curl", null, "8.21")]
        [InlineData("  python-requests/2.32.5", "python-requests", null, "2.32")]
        [InlineData("Java/25", "Java", null, "25")]
        [InlineData("Go-http-client/2.0", "Go-http-client", null, "2.0")]
        public void A_User_Agent_Names_A_Client(string userAgent, string name, string? platform, string version)
        {
            var client = UserAgentClient.TryRead(userAgent)!;

            Assert.Equal(name, client.Name);
            Assert.Equal(platform, client.Platform);
            Assert.Equal(version, client.Version);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("node")]
        [InlineData("a;b/1.0")]
        public void A_User_Agent_That_Names_Nobody(string userAgent)
        {
            Assert.Null(UserAgentClient.TryRead(userAgent));
        }
    }

    public class TlsClientScanTests : IAsyncLifetime
    {
        private const string JavaUserAgent = "Java/25.0.1";

        private static readonly string ChromeJa4 = TlsClientCommand.Capture("chrome").Ja4;
        private static readonly string JavaJa4 = TlsClientCommand.Capture("java-jsse").Ja4;
        private static readonly string NodeJa4 = TlsClientCommand.Capture("node-tls").Ja4;
        private static readonly string PythonJa4 = TlsClientCommand.Capture("python-ssl").Ja4;

        private ClientJa4Capture _capture = null!;
        private string _database = null!;

        /// <summary>
        ///     Four clients: Chrome three times, once saying it is Edge, Java with its name,
        ///     Node.js with a name nobody can read and Python without a name.
        /// </summary>
        public async Task InitializeAsync()
        {
            _capture = await ClientJa4Capture.Create(
                setting => setting.SetCollectTlsClientFingerprint(true),
                async setup => {
                    await Get(setup, "chrome", TlsClientCommand.ChromeUserAgent);
                    await Get(setup, "java-jsse", JavaUserAgent);
                    await Get(setup, "chrome", TlsClientCommand.EdgeUserAgent);
                    await Get(setup, "node-tls", "node");
                    await Get(setup, "chrome", TlsClientCommand.ChromeUserAgent);
                    await Get(setup, "python-ssl", null);
                });

            // Only Chrome is known
            _database = Path.Combine(_capture.Directory, "clients.txt");

            await File.WriteAllTextAsync(_database, $"{ChromeJa4};Chrome;Windows;131\n");
        }

        public Task DisposeAsync()
        {
            _capture.Dispose();

            return Task.CompletedTask;
        }

        private static async Task Get(UpstreamHelloSetup setup, string captureName, string? userAgent)
        {
            var response = await TlsShapedClient.Get(
                setup.ProxyEndPoint, "localhost", setup.HostPort, "/", TlsClientCommand.ClientOf(captureName),
                userAgent);

            Assert.True(response.StatusCode == 200, response.Body);
        }

        private Task<(int ExitCode, string Output, string Error)> Scan(params string[] args)
        {
            return TlsClientCommand.Run(new[] {
                "scan", _capture.Directory, "--tls-client-db", _database, "--no-builtin-tls-clients"
            }.Concat(args).ToArray());
        }

        [Fact]
        public async Task Scan_Lists_Each_Fingerprint_With_Its_Clients()
        {
            var (exitCode, output, error) = await Scan();

            var lines = TlsClientCommand.Lines(output);

            Assert.Equal(0, exitCode);
            Assert.Equal(string.Empty, error);
            Assert.Equal(4, lines.Length);

            // The most frequent first, with its most frequent User-Agent
            Assert.Equal(
                $"3  {ChromeJa4}  Chrome Windows 131  {TlsClientCommand.ChromeUserAgent} (+1 more)", lines[0]);

            Assert.Contains($"1  {JavaJa4}  (unknown)           {JavaUserAgent}", lines);
            Assert.Contains($"1  {NodeJa4}  (unknown)           node", lines);
            Assert.Contains($"1  {PythonJa4}  (unknown)", lines);

            // Then by fingerprint
            Assert.Equal(lines.Skip(1).OrderBy(l => l, StringComparer.Ordinal), lines.Skip(1));
        }

        [Fact]
        public async Task Scan_With_The_Clients_Of_Fluxzy()
        {
            var (_, output, _) = await TlsClientCommand.Run("scan", _capture.Directory);

            var expected = string.Join(", ", TlsClientDatabase.BuiltIn.Find(ChromeJa4).Select(e => e.Label));

            Assert.NotEqual(string.Empty, expected);
            Assert.Contains($"3  {ChromeJa4}  {expected}", TlsClientCommand.Lines(output)[0]);
        }

        [Fact]
        public async Task Scan_Unknown_Keeps_What_Nobody_Is_Known_To_Send()
        {
            var (_, output, _) = await Scan("--unknown");

            var lines = TlsClientCommand.Lines(output);

            Assert.Equal(3, lines.Length);
            Assert.DoesNotContain(lines, l => l.Contains(ChromeJa4));
            Assert.All(lines, l => Assert.Contains("(unknown)", l));
        }

        [Fact]
        public async Task Scan_As_Json()
        {
            var (_, output, _) = await Scan("--json");

            var fingerprints = JsonDocument.Parse(output).RootElement.EnumerateArray().ToList();
            var chrome = fingerprints[0];
            var python = fingerprints.Single(f => f.GetProperty("ja4").GetString() == PythonJa4);

            Assert.Equal(4, fingerprints.Count);

            Assert.Equal(ChromeJa4, chrome.GetProperty("ja4").GetString());
            Assert.Equal(3, chrome.GetProperty("exchanges").GetInt32());
            Assert.Equal("Chrome", chrome.GetProperty("clients")[0].GetProperty("name").GetString());

            Assert.Equal(
                new[] { (TlsClientCommand.ChromeUserAgent, 2), (TlsClientCommand.EdgeUserAgent, 1) },
                chrome.GetProperty("userAgents").EnumerateArray()
                      .Select(u => (u.GetProperty("value").GetString()!, u.GetProperty("exchanges").GetInt32())));

            Assert.Equal(0, python.GetProperty("clients").GetArrayLength());
            Assert.Equal(0, python.GetProperty("userAgents").GetArrayLength());
        }

        [Fact]
        public async Task Scan_Suggest_Prints_The_Entries_The_Capture_Would_Add()
        {
            var (exitCode, output, _) = await Scan("--suggest");

            Assert.Equal(0, exitCode);

            // Chrome 131 on Windows is known already: it is not suggested again
            Assert.Equal(new[] {
                $"# 1 exchange(s), {TlsClientCommand.EdgeUserAgent}",
                $"{ChromeJa4};Edge;Windows;131",
                $"# 1 exchange(s), {JavaUserAgent}",
                $"{JavaJa4};Java;;25.0"
            }, TlsClientCommand.Lines(output).Take(4));

            // What has no name to suggest is said, as comments
            var comments = TlsClientCommand.Lines(output).Skip(4).ToList();

            Assert.Equal(2, comments.Count);
            Assert.Contains(comments, c => c.StartsWith("# 1 exchange(s), no User-Agent") && c.EndsWith(NodeJa4));
            Assert.Contains(comments, c => c.StartsWith("# 1 exchange(s), no User-Agent") && c.EndsWith(PythonJa4));

            // The output is a file for --tls-client-db
            Assert.Equal(
                new[] { new TlsClientEntry(ChromeJa4, "Edge", "Windows", "131"), new TlsClientEntry(JavaJa4, "Java", null, "25.0") },
                TlsClientDatabase.Parse(output).Entries);
        }

        [Fact]
        public void Suggest_Does_Not_Give_Again_A_Client_Known_With_Its_Http2_Fingerprint()
        {
            var known = TlsClientDatabase.Parse(
                $"{ChromeJa4};Chrome;Windows;131;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p");

            var userAgents = new[] {
                new ScannedUserAgent(TlsClientCommand.ChromeUserAgent, 2),
                new ScannedUserAgent(TlsClientCommand.EdgeUserAgent, 1)
            };

            var suggestions = TlsClientScan.Suggest(new[] {
                new ScannedFingerprint(ChromeJa4, 3, known.Find(ChromeJa4), userAgents)
            });

            Assert.Equal(new TlsClientEntry(ChromeJa4, "Edge", "Windows", "131"), Assert.Single(suggestions).Entry);
        }

        [Fact]
        public async Task Scan_Suggest_Of_Unknown_Fingerprints_As_Json()
        {
            var (_, output, _) = await Scan("--suggest", "--unknown", "--json");

            var suggestion = Assert.Single(JsonDocument.Parse(output).RootElement.EnumerateArray());

            Assert.Equal(JavaJa4, suggestion.GetProperty("ja4").GetString());
            Assert.Equal("Java", suggestion.GetProperty("name").GetString());
            Assert.Equal("25.0", suggestion.GetProperty("version").GetString());
            Assert.Equal(1, suggestion.GetProperty("exchanges").GetInt32());
            Assert.Equal(JavaUserAgent, suggestion.GetProperty("userAgent").GetString());
            Assert.False(suggestion.TryGetProperty("platform", out _));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Scan_Of_A_Capture_Without_Ja4_Says_How_To_Have_It(bool json)
        {
            var (exitCode, output, error) = json
                ? await TlsClientCommand.Run("scan", "_Files/Archives/pink-floyd.fxzy", "--json")
                : await TlsClientCommand.Run("scan", "_Files/Archives/pink-floyd.fxzy");

            Assert.Equal(0, exitCode);
            Assert.Equal(json ? "[]" : string.Empty, output.Trim());
            Assert.Contains("--collect-fingerprint", error);
        }

        [Fact]
        public async Task Scan_Of_A_Capture_That_Does_Not_Exist_Is_Rejected()
        {
            var (exitCode, output, error) = await TlsClientCommand.Run(
                "scan", Path.Combine(_capture.Directory, "missing.fxzy"));

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.Contains("missing.fxzy", error);
        }
    }

    public class TlsClientListenTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-tls-listen-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        /// <summary>
        ///     fluxzy tls-client listen, running on a port of its choice.
        /// </summary>
        private sealed class Listener : IAsyncDisposable
        {
            private readonly CancellationTokenSource _stopSource = new();
            private readonly OutputWriterNotifier _standardOutput = new(true);
            private readonly OutputWriterNotifier _standardError = new(true);
            private Task<int> _exit = null!;

            public IPEndPoint EndPoint { get; private set; } = null!;

            public string Output => _standardOutput.GetOutput();

            public string Error => _standardError.GetOutput();

            public static async Task<Listener> Start(params string[] args)
            {
                var result = new Listener();
                var console = new OutputConsole(result._standardOutput, result._standardError, "");

                var port = result._standardError.WaitForValue(
                    @"Listening on https://127\.0\.0\.1:(\d+)", CancellationToken.None, 20);

                result._exit = Task.Run(() => FluxzyStartup.Run(
                    new[] { "tls-client", "listen", "-l", "127.0.0.1:0" }.Concat(args).ToArray(), console,
                    result._stopSource.Token));

                result.EndPoint = new IPEndPoint(IPAddress.Loopback, int.Parse(await port));

                return result;
            }

            /// <summary>
            ///     The exit code of the command, which ends on its own with --count.
            /// </summary>
            public Task<int> WaitForExit()
            {
                return _exit.WaitAsync(TimeSpan.FromSeconds(20));
            }

            /// <summary>
            ///     A request of a client that sends the ClientHello of a capture. When it offers
            ///     HTTP/2, the request is sent over it, with the HTTP/2 fingerprint of Chromium
            ///     unless another one is given.
            /// </summary>
            public async Task<ShapedResponse> Get(
                string captureName, string? userAgent = null, H2Fingerprint? h2Fingerprint = null)
            {
                var response = await TlsShapedClient.GetDirect(
                    EndPoint, "localhost", "/", TlsClientCommand.ClientOf(captureName), userAgent, h2Fingerprint);

                Assert.True(response.StatusCode == 200, response.Body);

                return response;
            }

            /// <summary>
            ///     A client that sends its ClientHello and goes away, as one that does not
            ///     trust the certificate it gets.
            /// </summary>
            public Task SendClientHelloOnly(string captureName)
            {
                return SendClientHelloOnly(ClientHelloCapturesTests.ReadCapture(captureName));
            }

            public async Task SendClientHelloOnly(byte[] records)
            {
                using var client = new TcpClient();

                await client.ConnectAsync(EndPoint.Address, EndPoint.Port);
                await client.GetStream().WriteAsync(records);

                // The answer of the server starts to come
                await client.GetStream().ReadAsync(new byte[1]);
            }

            public async ValueTask DisposeAsync()
            {
                _stopSource.Cancel();

                await _exit;

                _stopSource.Dispose();
            }
        }

        private const string ChromiumH2 = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string FirefoxH2 = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string CurlH2 = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";

        /// <summary>
        ///     The time after which a connection that ended without a request is printed.
        /// </summary>
        private static Task UntilARequestlessClientIsPrinted()
        {
            return Task.Delay(TimeSpan.FromSeconds(1.5));
        }

        private static string Labels(string ja4, string? h2Fingerprint = null)
        {
            return string.Join(", ", TlsClientDatabase.BuiltIn.Find(ja4, h2Fingerprint).Select(e => e.Label));
        }

        [Fact]
        public async Task Listen_Prints_Each_Fingerprint_Once_And_Answers_With_It()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            // The client offers HTTP/2, which is picked: it is known on both of its fingerprints
            var known = Labels(chrome.Ja4, ChromiumH2);

            Assert.NotEqual(string.Empty, known);

            await using var listener = await Listener.Start("--count", "2");

            var first = await listener.Get("chrome", TlsClientCommand.ChromeUserAgent);

            await listener.Get("chrome", TlsClientCommand.EdgeUserAgent);
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(
                $"ja4: {chrome.Ja4}\nja3: {chrome.Ja3}\nja3 hash: {chrome.Ja3Hash}\nh2: {ChromiumH2}\n" +
                $"known as: {known}\n", first.Body);

            Assert.StartsWith("text/plain", first.Headers["Content-Type"]);

            Assert.Equal(new[] {
                $"{chrome.Ja4}  {ChromiumH2}  {known}  {TlsClientCommand.ChromeUserAgent}",
                $"{TlsClientCommand.Capture("node-tls").Ja4}  " +
                string.Join(", ", TlsClientDatabase.BuiltIn.Find(TlsClientCommand.Capture("node-tls").Ja4)
                                                   .Select(e => e.Label))
            }, TlsClientCommand.Lines(listener.Output));
        }

        [Fact]
        public async Task Listen_Answers_A_Client_Without_Http2_Over_Http11_And_Prints_No_Http2_Fingerprint()
        {
            var node = TlsClientCommand.Capture("node-tls");

            await using var listener = await Listener.Start("--count", "1");

            var response = await listener.Get("node-tls", "node");

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(
                $"ja4: {node.Ja4}\nja3: {node.Ja3}\nja3 hash: {node.Ja3Hash}\nknown as: {Labels(node.Ja4)}\n",
                response.Body);

            Assert.Equal($"{node.Ja4}  {Labels(node.Ja4)}  node\n", listener.Output);
        }

        [Fact]
        public async Task Listen_Does_Not_Name_A_Client_That_Has_The_Tls_Fingerprint_Of_Another_And_Not_Its_Http2_One()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            var notKnown = $"(unknown), the TLS fingerprint of {Labels(chrome.Ja4)} with another HTTP/2 fingerprint";

            await using var listener = await Listener.Start("--count", "1");

            var response = await listener.Get("chrome", "probe", H2Fingerprint.Parse(CurlH2));

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(
                $"ja4: {chrome.Ja4}\nja3: {chrome.Ja3}\nja3 hash: {chrome.Ja3Hash}\nh2: {CurlH2}\n" +
                $"known as: {notKnown}\n", response.Body);

            Assert.Equal($"{chrome.Ja4}  {CurlH2}  {notKnown}  probe\n", listener.Output);
        }

        [Fact]
        public async Task Listen_Prints_A_Client_Again_When_It_Shows_Its_Http2_Fingerprint()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            await using var listener = await Listener.Start("--count", "3");

            // It does not trust the certificate, then it does
            await listener.SendClientHelloOnly("chrome");
            await UntilARequestlessClientIsPrinted();
            await listener.Get("chrome");

            // Nothing new
            await listener.Get("chrome");
            await listener.SendClientHelloOnly("chrome");

            await listener.Get("chrome", null, H2Fingerprint.Parse(FirefoxH2));

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(new[] {
                $"{chrome.Ja4}  {Labels(chrome.Ja4)}",
                $"{chrome.Ja4}  {ChromiumH2}  {Labels(chrome.Ja4, ChromiumH2)}",
                $"{chrome.Ja4}  {FirefoxH2}  (unknown), the TLS fingerprint of {Labels(chrome.Ja4)} " +
                "with another HTTP/2 fingerprint"
            }, TlsClientCommand.Lines(listener.Output));
        }

        [Fact]
        public async Task Listen_Does_Not_Print_A_Connection_That_Resumes_A_Tls_Session()
        {
            var extensions = new[] {
                ClientHelloBytes.ServerName("localhost"),
                ClientHelloBytes.SupportedGroups(0x001d),
                ClientHelloBytes.SignatureAlgorithms(0x0403),
                ClientHelloBytes.SupportedVersions(0x0304),
                ClientHelloBytes.KeyShare(1, (0x001d, 32))
            };

            // pre_shared_key: one identity with its age, then one binder
            var preSharedKey = ClientHelloBytes.Extension(41, ClientHelloBytes.Concat(
                ClientHelloBytes.Vector16(ClientHelloBytes.Concat(
                    ClientHelloBytes.Vector16(new byte[32]), new byte[4])),
                ClientHelloBytes.Vector16(ClientHelloBytes.Vector8(new byte[32]))));

            var first = ClientHelloBytes.Record(ClientHelloBytes.Hello(extensions));
            var resumed = ClientHelloBytes.Record(ClientHelloBytes.Hello(extensions.Append(preSharedKey).ToArray()));

            var firstJa4 = ClientHelloCapturesTests.Fingerprint(first)!.Ja4;
            var resumedJa4 = ClientHelloCapturesTests.Fingerprint(resumed)!.Ja4;

            Assert.NotEqual(firstJa4, resumedJa4);

            await using var listener = await Listener.Start("--count", "2");

            await listener.SendClientHelloOnly(first);
            await listener.SendClientHelloOnly(resumed);
            await listener.SendClientHelloOnly(resumed);
            await UntilARequestlessClientIsPrinted();
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            var lines = TlsClientCommand.Lines(listener.Output);

            Assert.Equal(2, lines.Length);
            Assert.StartsWith(firstJa4, lines[0]);
            Assert.StartsWith(TlsClientCommand.Capture("node-tls").Ja4, lines[1]);

            // Said once
            Assert.Equal(2, listener.Error.Split($"{resumedJa4} is not printed").Length);
        }

        [Fact]
        public async Task Listen_Says_Once_That_A_Client_Without_Server_Name_Has_Another_Ja4()
        {
            var hello = ClientHelloBytes.Record(ClientHelloBytes.Hello(
                ClientHelloBytes.SupportedGroups(0x001d),
                ClientHelloBytes.SignatureAlgorithms(0x0403),
                ClientHelloBytes.SupportedVersions(0x0304),
                ClientHelloBytes.KeyShare(1, (0x001d, 32))));

            // Another JA4: the signature algorithms are part of it
            var other = ClientHelloBytes.Record(ClientHelloBytes.Hello(
                ClientHelloBytes.SupportedGroups(0x001d),
                ClientHelloBytes.SignatureAlgorithms(0x0403, 0x0804),
                ClientHelloBytes.SupportedVersions(0x0304),
                ClientHelloBytes.KeyShare(1, (0x001d, 32))));

            await using var listener = await Listener.Start("--count", "3");

            await listener.SendClientHelloOnly(hello);
            await listener.SendClientHelloOnly(other);
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());
            Assert.Equal(3, TlsClientCommand.Lines(listener.Output).Length);

            Assert.Equal(2, listener.Error.Split("sent no server name").Length);

            // The one of the two that was printed first
            Assert.Contains(
                new[] { hello, other }.Select(h => ClientHelloCapturesTests.Fingerprint(h)!.Ja4 + " comes from"),
                listener.Error.Contains);
        }

        [Fact]
        public async Task Listen_Does_Not_Print_A_Connection_Left_Unused_By_A_Client_That_Sends_A_Request()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            await using var listener = await Listener.Start("--count", "2");

            // A browser opens two connections and closes the one it does not use
            await listener.SendClientHelloOnly("chrome");
            await listener.Get("chrome");

            await UntilARequestlessClientIsPrinted();
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(new[] {
                $"{chrome.Ja4}  {ChromiumH2}  {Labels(chrome.Ja4, ChromiumH2)}",
                $"{TlsClientCommand.Capture("node-tls").Ja4}  {Labels(TlsClientCommand.Capture("node-tls").Ja4)}"
            }, TlsClientCommand.Lines(listener.Output));
        }

        [Fact]
        public async Task Listen_Prints_Once_A_Client_That_Sends_Another_Grease_Setting_On_Each_Connection()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            // What Chrome for Testing 131 and 139 do
            const string first = "1:65536;2:0;4:6291456;6:262144;6858:727942238|15663105|0|m,a,s,p";
            const string second = "1:65536;2:0;4:6291456;6:262144;10986:2267656117|15663105|0|m,a,s,p";

            await using var listener = await Listener.Start("--count", "2", "--json", "--name", "Checkout probe");

            var page = await listener.Get("chrome", null, H2Fingerprint.Parse(first));

            await listener.Get("chrome", null, H2Fingerprint.Parse(second));
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            var lines = TlsClientCommand.Lines(listener.Output);

            Assert.Equal(2, lines.Length);

            var client = JsonDocument.Parse(lines[0]).RootElement;

            // As it was sent, then as a line of a file holds it
            Assert.Equal(first, client.GetProperty("h2Fingerprint").GetString());

            Assert.Equal(
                $"{chrome.Ja4};Checkout probe;;;{ChromiumH2.Replace(';', ',')}",
                client.GetProperty("entry").GetString());

            Assert.Contains($"\nh2: {ChromiumH2}\n", page.Body);
            Assert.Contains($"\nknown as: {Labels(chrome.Ja4, ChromiumH2)}\n", page.Body);
        }

        [Fact]
        public async Task Listen_As_Json_Holds_What_The_Http2_Fingerprint_Text_Does_Not()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            await using var listener = await Listener.Start("--count", "2", "--json");

            // Firefox: a priority of weight 42 in HEADERS and a first request on stream 3
            await listener.Get("chrome", null, H2Fingerprint.Parse(FirefoxH2, new H2StreamPriority(42), 3));
            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            var lines = TlsClientCommand.Lines(listener.Output);
            var client = JsonDocument.Parse(lines[0]).RootElement;

            Assert.Equal(FirefoxH2, client.GetProperty("h2Fingerprint").GetString());
            Assert.Equal(3, client.GetProperty("h2FirstStreamId").GetInt32());
            Assert.Equal(42, client.GetProperty("h2HeadersPriority").GetProperty("weight").GetInt32());
            Assert.Equal(0, client.GetProperty("h2HeadersPriority").GetProperty("streamDependency").GetInt32());
            Assert.False(client.GetProperty("h2HeadersPriority").GetProperty("exclusive").GetBoolean());

            // The JA4 is the one of Chrome, the HTTP/2 fingerprint is not
            Assert.Equal(0, client.GetProperty("clients").GetArrayLength());
            Assert.Equal("Chrome", client.GetProperty("tlsOnlyClients")[0].GetProperty("name").GetString());

            // A client that did not speak HTTP/2
            var node = JsonDocument.Parse(lines[1]).RootElement;

            Assert.False(node.TryGetProperty("h2Fingerprint", out _));
            Assert.False(node.TryGetProperty("h2HeadersPriority", out _));
            Assert.False(node.TryGetProperty("h2FirstStreamId", out _));
            Assert.False(node.TryGetProperty("tlsOnlyClients", out _));
            Assert.Equal("Node.js", node.GetProperty("clients")[0].GetProperty("name").GetString());
        }

        [Fact]
        public async Task Listen_Answers_The_Http2_Client_Of_Dotnet()
        {
            await using var listener = await Listener.Start("--count", "1", "--json");

            // Without resumption: this process holds sessions opened with other servers named
            // localhost, and a connection that offers to resume one is not printed
            using var handler = new SocketsHttpHandler {
                SslOptions = {
                    RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    AllowTlsResume = false
                }
            };

            using var httpClient = new HttpClient(handler) {
                DefaultRequestVersion = HttpVersion.Version20,
                DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
            };

            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("probe/1.0");

            using var response = await httpClient.GetAsync($"https://localhost:{listener.EndPoint.Port}/");

            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(0, await listener.WaitForExit());

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpVersion.Version20, response.Version);
            Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
            Assert.Equal(body.Length, response.Content.Headers.ContentLength);

            var client = JsonDocument.Parse(Assert.Single(TlsClientCommand.Lines(listener.Output))).RootElement;
            var h2Fingerprint = client.GetProperty("h2Fingerprint").GetString();

            Assert.True(H2Fingerprint.TryParse(h2Fingerprint, out _), h2Fingerprint);
            Assert.Equal("probe/1.0", client.GetProperty("userAgent").GetString());
            Assert.Contains($"\nh2: {h2Fingerprint}\n", body);
        }

        [Fact]
        public async Task Listen_Prints_A_Client_That_Picks_Http2_And_Does_Not_Speak_It_Without_Http2_Fingerprint()
        {
            await using var listener = await Listener.Start("--count", "1", "--json");

            using (var client = new TcpClient()) {
                await client.ConnectAsync(listener.EndPoint.Address, listener.EndPoint.Port);

                await using var stream = new SslStream(client.GetStream());

                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                    TargetHost = "localhost",
                    ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 },
                    RemoteCertificateValidationCallback = (_, _, _, _) => true,
                    AllowTlsResume = false
                });

                Assert.Equal(SslApplicationProtocol.Http2, stream.NegotiatedApplicationProtocol);

                await stream.WriteAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray());
                await stream.FlushAsync();

                Assert.Equal(0, await listener.WaitForExit());
            }

            var printed = JsonDocument.Parse(Assert.Single(TlsClientCommand.Lines(listener.Output))).RootElement;

            Assert.Equal("h2", printed.GetProperty("alpn")[0].GetString());
            Assert.False(printed.TryGetProperty("h2Fingerprint", out _));
            Assert.False(printed.TryGetProperty("userAgent", out _));
        }

        [Fact]
        public async Task Listen_Answers_A_Client_That_Goes_On_Sending_After_Its_Request()
        {
            await using var listener = await Listener.Start("--count", "1");

            using var client = new TcpClient();

            await client.ConnectAsync(listener.EndPoint.Address, listener.EndPoint.Port);

            await using var stream = new SslStream(client.GetStream());

            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost = "localhost",
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 },
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                AllowTlsResume = false
            });

            static byte[] Frame(H2FrameType type, HeaderFlags flags, int streamIdentifier, params byte[] body)
            {
                var frame = new byte[9 + body.Length];

                new H2Frame(body.Length, type, flags, streamIdentifier).Write(frame);
                body.CopyTo(frame, 9);

                return frame;
            }

            // :method GET, :scheme https, :authority h and :path /, as entries of the static table
            // of HPACK and one literal. Then frames that the listener has no reason to read: a
            // connection closed with them unread is reset, and the answer is lost with it.
            var sent = H2ShapedClient.BuildFirstFlight(H2Fingerprint.Parse(CurlH2))
                                     .Concat(Frame(H2FrameType.Headers, HeaderFlags.EndHeaders | HeaderFlags.EndStream, 1,
                                         0x82, 0x87, 0x01, 0x01, (byte) 'h', 0x84))
                                     .Concat(Enumerable.Repeat(Frame(H2FrameType.Ping, HeaderFlags.None, 0, new byte[8]), 64)
                                                       .SelectMany(f => f))
                                     .ToArray();

            await stream.WriteAsync(sent);
            await stream.FlushAsync();

            // The answer is written and the connection would be closed by now
            await Task.Delay(500);

            using var received = new MemoryStream();

            await stream.CopyToAsync(received).WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Contains($"\nh2: {CurlH2}\n", Encoding.UTF8.GetString(received.ToArray()));
            Assert.Equal(0, await listener.WaitForExit());
        }

        [Theory]
        [InlineData("chrome")]
        [InlineData("java-jsse")]
        [InlineData("curl-tls12-http11")]
        public async Task Listen_Prints_A_Client_That_Gives_Up_In_The_Handshake(string name)
        {
            var file = Path.Combine(_directory.FullName, "none.txt");

            await File.WriteAllTextAsync(file, "# nobody\n");

            await using var listener = await Listener.Start(
                "--count", "1", "--tls-client-db", file, "--no-builtin-tls-clients");

            await listener.SendClientHelloOnly(name);

            Assert.Equal(0, await listener.WaitForExit());
            Assert.Equal($"{TlsClientCommand.Capture(name).Ja4}  (unknown)\n", listener.Output);
        }

        [Fact]
        public async Task Listen_Ignores_What_Is_Not_A_Tls_Client()
        {
            await using var listener = await Listener.Start("--count", "1");

            using (var client = new TcpClient()) {
                await client.ConnectAsync(listener.EndPoint.Address, listener.EndPoint.Port);

                await client.GetStream().WriteAsync("GET / HTTP/1.1\r\nHost: localhost\r\n\r\n"u8.ToArray());

                // The connection is closed without an answer
                Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1]));
            }

            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());
            Assert.StartsWith(TlsClientCommand.Capture("node-tls").Ja4, Assert.Single(TlsClientCommand.Lines(listener.Output)));
        }

        [Fact]
        public async Task Listen_As_Json()
        {
            var chrome = TlsClientCommand.Capture("chrome");

            await using var listener = await Listener.Start("--count", "1", "--json");

            await listener.Get("chrome", TlsClientCommand.ChromeUserAgent);

            Assert.Equal(0, await listener.WaitForExit());

            var client = JsonDocument.Parse(Assert.Single(TlsClientCommand.Lines(listener.Output))).RootElement;

            Assert.Equal(chrome.Ja4, client.GetProperty("ja4").GetString());
            Assert.Equal(chrome.Ja3, client.GetProperty("ja3").GetString());
            Assert.Equal(chrome.Ja3Hash, client.GetProperty("ja3Hash").GetString());
            Assert.Equal("localhost", client.GetProperty("serverName").GetString());
            Assert.Equal(TlsClientCommand.ChromeUserAgent, client.GetProperty("userAgent").GetString());
            Assert.Equal("h2", client.GetProperty("alpn")[0].GetString());
            Assert.Equal("Chrome", client.GetProperty("clients")[0].GetProperty("name").GetString());
            Assert.False(client.TryGetProperty("entry", out _));

            // What the test client sends over HTTP/2: the first frames of Chromium
            Assert.Equal(ChromiumH2, client.GetProperty("h2Fingerprint").GetString());
            Assert.Equal(1, client.GetProperty("h2FirstStreamId").GetInt32());
            Assert.Equal(256, client.GetProperty("h2HeadersPriority").GetProperty("weight").GetInt32());
            Assert.True(client.GetProperty("h2HeadersPriority").GetProperty("exclusive").GetBoolean());
            Assert.Equal(0, client.GetProperty("tlsOnlyClients").GetArrayLength());
        }

        [Fact]
        public async Task Listen_With_A_Name_Prints_And_Appends_The_Entry_Of_Each_Client()
        {
            var file = Path.Combine(_directory.FullName, "sub", "clients.txt");
            var nodeLine = $"{TlsClientCommand.Capture("node-tls").Ja4};Checkout probe;Linux;3";
            var javaLine = $"{TlsClientCommand.Capture("java-jsse").Ja4};Checkout probe;Linux;3";

            var args = new[] {
                "--name", "Checkout probe", "--platform", "Linux", "--client-version", "3", "--append", file
            };

            await using (var listener = await Listener.Start(args.Concat(new[] { "--count", "1" }).ToArray())) {
                await listener.Get("node-tls");

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Equal(nodeLine + "\n", listener.Output);
                Assert.Contains("Added to clients.txt", listener.Error);

                // Node.js is a client of the database of fluxzy
                Assert.Contains("is also the fingerprint of Node.js", listener.Error);
            }

            Assert.Equal(nodeLine + "\n", await File.ReadAllTextAsync(file));

            // An editor left the file without its last line break
            await File.WriteAllTextAsync(file, "# probes\n" + nodeLine);

            await using (var listener = await Listener.Start(args.Concat(new[] { "--count", "2" }).ToArray())) {
                await listener.Get("node-tls");
                await listener.Get("java-jsse");

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Equal(new[] { nodeLine, javaLine }, TlsClientCommand.Lines(listener.Output));
                Assert.Contains($"clients.txt already has {nodeLine}", listener.Error);
            }

            Assert.Equal($"# probes\n{nodeLine}\n{javaLine}\n", await File.ReadAllTextAsync(file));

            Assert.Equal(
                new[] { "Checkout probe Linux 3", "Checkout probe Linux 3" },
                TlsClientDatabase.Load(file).Entries.Select(e => e.Label));
        }

        [Fact]
        public async Task Listen_With_A_Name_Does_Not_Add_A_Client_The_File_Has_With_Its_Http2_Fingerprint()
        {
            var file = Path.Combine(_directory.FullName, "clients.txt");

            var line = $"{TlsClientCommand.Capture("chrome").Ja4};Checkout probe;Linux;3;" +
                       "1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p";

            await File.WriteAllTextAsync(file, line + "\n");

            await using (var listener = await Listener.Start(
                             "--name", "Checkout probe", "--platform", "Linux", "--client-version", "3",
                             "--append", file, "--tls-client-db", file, "--no-builtin-tls-clients",
                             "--count", "1")) {
                await listener.Get("chrome");

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Contains("clients.txt already has", listener.Error);

                // The entry of the file is the client that was named, not another one
                Assert.DoesNotContain("is also the fingerprint of", listener.Error);
            }

            Assert.Equal(line + "\n", await File.ReadAllTextAsync(file));
        }

        [Fact]
        public async Task Listen_With_A_Name_Completes_The_Line_Of_A_Client_With_Its_Http2_Fingerprint()
        {
            var file = Path.Combine(_directory.FullName, "clients.txt");
            var chrome = TlsClientCommand.Capture("chrome").Ja4;
            var node = TlsClientCommand.Capture("node-tls").Ja4;

            var withoutH2 = $"{chrome};Checkout probe;Linux;3";
            var withH2 = $"{withoutH2};{ChromiumH2.Replace(';', ',')}";

            var args = new[] {
                "--name", "Checkout probe", "--platform", "Linux", "--client-version", "3", "--append", file
            };

            // A file written by a client that did not get as far as its request, with what an editor left
            await File.WriteAllTextAsync(file, $"# probes\r\n{node};Other probe\r\n{withoutH2}\r\n\r\n# end");

            await using (var listener = await Listener.Start(args.Concat(new[] { "--count", "1" }).ToArray())) {
                await listener.Get("chrome");

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Equal(withH2 + "\n", listener.Output);
                Assert.Contains("Completed in clients.txt", listener.Error);
            }

            Assert.Equal(
                $"# probes\r\n{node};Other probe\r\n{withH2}\r\n\r\n# end", await File.ReadAllTextAsync(file));

            // The file says more than a connection given up in the handshake, and as much as a whole one
            await using (var listener = await Listener.Start(args.Concat(new[] { "--count", "2" }).ToArray())) {
                await listener.SendClientHelloOnly("chrome");
                await UntilARequestlessClientIsPrinted();
                await listener.Get("chrome");

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Equal(new[] { withoutH2, withH2 }, TlsClientCommand.Lines(listener.Output));

                Assert.Equal(
                    2, listener.Error.Split($"clients.txt already has {withH2}").Length - 1);
            }

            Assert.Equal(
                $"# probes\r\n{node};Other probe\r\n{withH2}\r\n\r\n# end", await File.ReadAllTextAsync(file));

            // Seen with another HTTP/2 fingerprint: another line
            await using (var listener = await Listener.Start(args.Concat(new[] { "--count", "1" }).ToArray())) {
                await listener.Get("chrome", null, H2Fingerprint.Parse(CurlH2));

                Assert.Equal(0, await listener.WaitForExit());
                Assert.Contains("Added to clients.txt", listener.Error);
            }

            Assert.Equal(
                $"# probes\r\n{node};Other probe\r\n{withH2}\r\n\r\n# end\n{withoutH2};{CurlH2.Replace(';', ',')}\n",
                await File.ReadAllTextAsync(file));
        }

        [Fact]
        public async Task Listen_With_A_Name_As_Json_Holds_The_Entry()
        {
            await using var listener = await Listener.Start("--count", "1", "--json", "--name", "Checkout probe");

            await listener.Get("node-tls");

            Assert.Equal(0, await listener.WaitForExit());

            var client = JsonDocument.Parse(Assert.Single(TlsClientCommand.Lines(listener.Output))).RootElement;

            Assert.Equal(
                $"{TlsClientCommand.Capture("node-tls").Ja4};Checkout probe", client.GetProperty("entry").GetString());
        }

        [Fact]
        public async Task Listen_Ends_With_Timeout()
        {
            await using var listener = await Listener.Start("--timeout", "1");

            Assert.Equal(0, await listener.WaitForExit());
            Assert.Equal(string.Empty, listener.Output);
        }

        [Theory]
        [InlineData("--platform", "Linux")]
        [InlineData("--client-version", "3")]
        [InlineData("--append", "clients.txt")]
        [InlineData("--name", "a;b")]
        [InlineData("--name", "probe", "--platform", "line\nbreak")]
        [InlineData("--count", "0")]
        public async Task Listen_Rejects_Options_It_Cannot_Honour(params string[] args)
        {
            var (exitCode, output, error) = await TlsClientCommand.Run(
                new[] { "listen", "-l", "127.0.0.1:0" }.Concat(args).ToArray());

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.NotEqual(string.Empty, error);
            Assert.DoesNotContain("Listening", error);
        }

        [Fact]
        public async Task Listen_Rejects_A_File_To_Append_To_That_Is_Not_Valid()
        {
            var file = Path.Combine(_directory.FullName, "clients.txt");

            await File.WriteAllTextAsync(file, "not an entry\n");

            var (exitCode, _, error) = await TlsClientCommand.Run(
                "listen", "-l", "127.0.0.1:0", "--name", "probe", "--append", file);

            Assert.Equal(1, exitCode);
            Assert.Contains("Line 1", error);
            Assert.Equal("not an entry\n", await File.ReadAllTextAsync(file));
        }
    }
}
