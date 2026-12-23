// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Misc.Streams;
using Fluxzy.Readers;
using Fluxzy.Tests._Fixtures;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class ReplayCommandTests : IAsyncLifetime
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-replay-");

        private string _original = null!;

        private static readonly string GetUrl = $"{TestConstants.Http11Host}/ip";
        private static readonly string PostUrl = $"{TestConstants.Http2Host}/global-health-check";
        private static readonly string MissingUrl = $"{TestConstants.PlainHttp11}/not-there";

        /// <summary>
        /// A capture of three requests: a GET, a POST with body and custom header, and a 404
        /// </summary>
        public async Task InitializeAsync()
        {
            _original = Path.Combine(_directory.FullName, "original");

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetOutDirectory(_original);

            await using var proxy = new Proxy(setting);

            var endPoint = proxy.Run().First();

            using var client = new HttpClient(new HttpClientHandler {
                Proxy = new WebProxy($"http://127.0.0.1:{endPoint.Port}"),
                ServerCertificateCustomValidationCallback = (_, _, _, _) => true
            });

            using (var response = await client.GetAsync(GetUrl)) {
                await response.Content.ReadAsByteArrayAsync();
            }

            using var post = new HttpRequestMessage(HttpMethod.Post, PostUrl) {
                Content = new StringContent("a=1&b=two", Encoding.UTF8, "application/x-www-form-urlencoded")
            };

            post.Headers.Add("x-custom", "yes");

            using (var response = await client.SendAsync(post)) {
                await response.Content.ReadAsByteArrayAsync();
            }

            using (var response = await client.GetAsync(MissingUrl)) {
                await response.Content.ReadAsByteArrayAsync();
            }
        }

        public Task DisposeAsync()
        {
            _directory.Delete(true);

            return Task.CompletedTask;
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
        public async Task Replayed_Capture_Holds_The_Same_Requests()
        {
            var replayed = Path.Combine(_directory.FullName, "replayed.fxzy");

            var (exitCode, standardOutput, standardError) = await Invoke("replay", _original, "-o", replayed);

            Assert.True(exitCode == 0, standardError);
            Assert.Contains($"GET {GetUrl} -> 200", standardOutput);
            Assert.Contains($"POST {PostUrl} -> 200", standardOutput);
            Assert.Contains($"GET {MissingUrl} -> 404", standardOutput);

            using var archiveReader = new FluxzyArchiveReader(replayed);

            var exchanges = archiveReader.ReadAllExchanges().ToList();
            var post = exchanges.Single(e => e.Method == "POST");

            Assert.Equal(3, exchanges.Count);
            Assert.Equal(PostUrl, post.FullUrl);
            Assert.Equal("a=1&b=two", archiveReader.GetRequestBody(post.Id)!.ReadToEndGreedy());

            Assert.Contains(post.GetRequestHeaders(),
                h => h.Name.ToString().Equals("x-custom", StringComparison.OrdinalIgnoreCase)
                     && h.Value.ToString() == "yes");

            // Same requests, same answers: the two captures compare equal
            var (diffExitCode, diffOutput, _) = await Invoke("diff", _original, replayed, "--exit-code",
                "--ignore-body");

            Assert.True(diffExitCode == 0, diffOutput);
        }

        [Fact]
        public async Task A_Tunnel_That_Was_Not_Decrypted_Is_Skipped()
        {
            var captured = Path.Combine(_directory.FullName, "with-tunnel");
            var replayed = Path.Combine(_directory.FullName, "with-tunnel-replayed");

            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetOutDirectory(captured);
            setting.SetSkipGlobalSslDecryption(true);

            await using (var proxy = new Proxy(setting)) {
                var endPoint = proxy.Run().First();

                using var client = new HttpClient(new HttpClientHandler {
                    Proxy = new WebProxy($"http://127.0.0.1:{endPoint.Port}")
                });

                using (var response = await client.GetAsync(GetUrl)) {
                    await response.Content.ReadAsByteArrayAsync();
                }

                using (var response = await client.GetAsync(MissingUrl)) {
                    await response.Content.ReadAsByteArrayAsync();
                }
            }

            var target = $"{TestConstants.TestDomainHost}:443";

            using (var capturedReader = new DirectoryArchiveReader(captured)) {
                var tunnel = capturedReader.ReadAllExchanges().Single(e => e.Method == "CONNECT");

                // The target of a tunnel is an authority, there is no URL to make with it
                Assert.Equal(target, tunnel.FullUrl);
            }

            var (exitCode, standardOutput, standardError) = await Invoke("replay", captured, "-d", replayed);

            Assert.True(exitCode == 0, standardError);
            Assert.Contains($"skipped, tunnel: {target}", standardOutput);
            Assert.Contains($"GET {MissingUrl} -> 404", standardOutput);

            using var archiveReader = new DirectoryArchiveReader(replayed);

            Assert.Equal(MissingUrl, archiveReader.ReadAllExchanges().Single().FullUrl);
        }

        [Fact]
        public async Task Only_The_Asked_Exchanges_Are_Replayed()
        {
            var replayed = Path.Combine(_directory.FullName, "replayed");

            using (var originalReader = new DirectoryArchiveReader(_original)) {
                var id = originalReader.ReadAllExchanges().Single(e => e.FullUrl == MissingUrl).Id;

                var (exitCode, standardOutput, _) = await Invoke("replay", _original, "-d", replayed,
                    "--id", id.ToString());

                Assert.Equal(0, exitCode);
                Assert.Equal($"{id} GET {MissingUrl} -> 404", standardOutput.Trim());
            }

            using var archiveReader = new DirectoryArchiveReader(replayed);

            Assert.Equal(MissingUrl, archiveReader.ReadAllExchanges().Single().FullUrl);
        }

        [Fact]
        public async Task A_Rule_File_Applies_To_The_Replay()
        {
            var replayed = Path.Combine(_directory.FullName, "replayed");
            var ruleFile = Path.Combine(_directory.FullName, "rule.yaml");

            await File.WriteAllTextAsync(ruleFile, """
                                                   rules:
                                                   - filter:
                                                       typeKind: AnyFilter
                                                     actions:
                                                     - typeKind: AddRequestHeaderAction
                                                       headerName: x-replayed
                                                       headerValue: yes
                                                   """);

            var (exitCode, _, standardError) = await Invoke("replay", _original, "-d", replayed, "-r", ruleFile);

            Assert.True(exitCode == 0, standardError);

            using var archiveReader = new DirectoryArchiveReader(replayed);

            Assert.All(archiveReader.ReadAllExchanges(), e => Assert.Contains(e.GetRequestHeaders(),
                h => h.Name.ToString().Equals("x-replayed", StringComparison.OrdinalIgnoreCase)));
        }

        [Fact]
        public async Task Unknown_Id_Fails()
        {
            var (exitCode, _, _) = await Invoke("replay", _original, "-d",
                Path.Combine(_directory.FullName, "replayed"), "--id", "424242");

            Assert.Equal(1, exitCode);
        }

        [Fact]
        public async Task Missing_Output_Fails()
        {
            var (exitCode, _, _) = await Invoke("replay", _original);

            Assert.Equal(1, exitCode);
        }
    }
}
