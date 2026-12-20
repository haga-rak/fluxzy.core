// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     What a remote sees of the HTTP/2 connection fluxzy opens to it: the frames sent before
    ///     the first request and the shape of that request. The remote is a local server that
    ///     records them.
    /// </summary>
    public class UpstreamH2FingerprintTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        [Fact]
        public async Task Without_A_Rule_The_Remote_Sees_The_Default_Fingerprint()
        {
            await using var setup = await Setup.Start(_ => { });

            await setup.Get("/");

            var connection = Assert.Single(setup.Recorder.Connections);

            Assert.Equal(H2Fingerprint.Default, connection.Fingerprint);
            Assert.Equal("1:65536;2:0;4:6291456;6:262144|6225921|0|m,s,p,a", connection.Fingerprint!.AkamaiText);
            Assert.Null(connection.Fingerprint.HeadersPriority);
            Assert.Equal(new[] { 1 }, connection.RequestStreams);
        }

        [Theory]
        [InlineData("Chrome_Windows_131", Chromium)]
        [InlineData("Chrome_Windows_139", Chromium)]
        [InlineData("Edge_Windows_131", Chromium)]
        [InlineData("Firefox_Windows_142", Firefox)]
        public async Task An_Impersonated_Exchange_Shows_The_Fingerprint_Of_Its_Profile(string profile, string expected)
        {
            await using var setup = await Setup.Start(setting => setting
                .AddAlterationRules(new ImpersonateAction(profile), AnyFilter.Default));

            await setup.Get("/");

            var connection = Assert.Single(setup.Recorder.Connections);

            var profileFingerprint = ImpersonateConfigurationManager.Instance.LoadConfiguration(profile)!
                                                                    .H2Settings.ToH2Fingerprint();

            Assert.Equal(expected, connection.Fingerprint!.AkamaiText);
            Assert.Equal(profileFingerprint, connection.Fingerprint);
            Assert.NotNull(connection.Fingerprint.HeadersPriority);
        }

        [Fact]
        public async Task The_Requests_Of_A_Connection_Follow_Each_Other_From_The_First_Stream()
        {
            await using var setup = await Setup.Start(setting => setting
                .AddAlterationRules(new ImpersonateAction("Firefox_Windows_142"), AnyFilter.Default));

            for (var i = 0; i < 3; i++) {
                await setup.Get($"/{i}");
            }

            var connection = Assert.Single(setup.Recorder.Connections);

            Assert.Equal(new[] { 3, 5, 7 }, connection.RequestStreams);
        }

        [Fact]
        public async Task Exchanges_With_Different_Fingerprints_Do_Not_Share_A_Connection()
        {
            await using var setup = await Setup.Start(setting => setting
                .AddAlterationRules(new ImpersonateAction("Chrome_Windows_131"), new PathFilter("/chrome")));

            await setup.Get("/plain");
            await setup.Get("/chrome");
            await setup.Get("/plain");
            await setup.Get("/chrome");

            var connections = setup.Recorder.Connections;

            Assert.Equal(2, connections.Count);
            Assert.Equal(H2Fingerprint.Default, connections[0].Fingerprint);
            Assert.Equal(Chromium, connections[1].Fingerprint!.AkamaiText);
            Assert.All(connections, connection => Assert.Equal(new[] { 1, 3 }, connection.RequestStreams));
        }

        [Fact]
        public async Task A_Profile_File_Can_Announce_Settings_In_Any_Order_And_Unknown_Ones()
        {
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration("Chrome_Windows_131")!;

            var custom = new ImpersonateConfiguration(
                configuration.NetworkSettings,
                new ImpersonateH2Setting(new() {
                    new(Fluxzy.Clients.H2.Frames.SettingIdentifier.SettingsMaxConcurrentStreams, 100),
                    new(Fluxzy.Clients.H2.Frames.SettingIdentifier.SettingsInitialWindowSize, 65536),
                    new(Fluxzy.Clients.H2.Frames.SettingIdentifier.SettingsEnablePush, 0),
                    new((Fluxzy.Clients.H2.Frames.SettingIdentifier) 9, 1)
                }, true) {
                    InitialWindowSize = 1048576000,
                    PseudoHeaderOrder = "m,s,a,p"
                },
                configuration.Headers);

            var file = Path.Combine(Path.GetTempPath(), $"fluxzy-h2-profile-{Guid.NewGuid():N}.json");

            await File.WriteAllTextAsync(
                file, JsonSerializer.Serialize(custom, ImpersonateConfigurationManager.JsonSerializerOptions));

            try {
                await using var setup = await Setup.Start(setting => setting
                    .AddAlterationRules(new ImpersonateAction(file), AnyFilter.Default));

                await setup.Get("/");

                var connection = Assert.Single(setup.Recorder.Connections);

                Assert.Equal("3:100;4:65536;2:0;9:1|1048510465|0|m,s,a,p", connection.Fingerprint!.AkamaiText);
                Assert.Null(connection.Fingerprint.HeadersPriority);

                Assert.Equal(
                    new[] { ":method", ":scheme", ":authority", ":path" },
                    connection.FirstRequestHeaderNames.Take(4));
            }
            finally {
                File.Delete(file);
            }
        }

        private sealed class Setup : IAsyncDisposable
        {
            private readonly Proxy _proxy;
            private readonly HttpClient _client;

            private Setup(H2FirstFlightRecorder recorder, Proxy proxy, HttpClient client)
            {
                Recorder = recorder;
                _proxy = proxy;
                _client = client;
            }

            public H2FirstFlightRecorder Recorder { get; }

            public static Task<Setup> Start(Action<FluxzySetting> configure)
            {
                var recorder = H2FirstFlightRecorder.Start();
                var setting = FluxzySetting.CreateLocalRandomPort();

                setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
                configure(setting);

                var proxy = new Proxy(setting);
                var client = Socks5ClientFactory.Create(proxy.Run().First());

                client.BaseAddress = new Uri(recorder.BaseUrl);

                return Task.FromResult(new Setup(recorder, proxy, client));
            }

            public async Task Get(string path)
            {
                using var response = await _client.GetAsync(path);

                Recorder.ThrowIfFaulted();
                response.EnsureSuccessStatusCode();
            }

            public async ValueTask DisposeAsync()
            {
                _client.Dispose();

                await _proxy.DisposeAsync();
                await Recorder.DisposeAsync();
            }
        }
    }
}
