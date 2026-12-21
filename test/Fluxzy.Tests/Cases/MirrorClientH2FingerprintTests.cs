// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests._Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The HTTP/2 fingerprint a remote sees when the fingerprint of the client is mirrored.
    ///     The client sends a chosen first flight to a proxy that is not asked to serve HTTP/2,
    ///     and the remote is a local server that records the first flight it receives.
    /// </summary>
    public class MirrorClientH2FingerprintTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string Curl = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";
        private const string PushEnabled = "1:4096;2:1;4:65535|0|0|m,s,p,a";
        private const string PushNotAnnounced = "4:16777216|16711681|0|m,p,a,s";

        public static IEnumerable<object?[]> Fingerprints()
        {
            return H2ShapedClientTests.Fingerprints();
        }

        private static H2Fingerprint Create(string text, int? weight, bool exclusive, int firstStream)
        {
            return H2Fingerprint.Parse(
                text, weight.HasValue ? new H2StreamPriority(weight.Value, 0, exclusive) : null, firstStream);
        }

        private static readonly H2Fingerprint ChromiumFingerprint = Create(Chromium, 256, true, 1);
        private static readonly H2Fingerprint FirefoxFingerprint = Create(Firefox, 42, false, 3);

        /// <summary>
        ///     With the exact policy, the remote sees the first flight of the client whatever it
        ///     holds: settings fluxzy does not know, PRIORITY frames, a priority in HEADERS, a
        ///     first stream other than 1.
        /// </summary>
        [Theory]
        [MemberData(nameof(Fingerprints))]
        public async Task Exact_The_Remote_Sees_The_First_Flight_Of_The_Client(
            string text, int? weight, bool exclusive, int firstStream)
        {
            var fingerprint = Create(text, weight, exclusive, firstStream);

            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, FingerprintMirrorPolicy.Exact, MirrorEveryClient());
            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", recorder.Port, fingerprint);

            var response = await client.Get("/");

            recorder.ThrowIfFaulted();

            var connection = Assert.Single(recorder.Connections);

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(fingerprint, connection.Fingerprint);
            Assert.Equal(text, connection.Fingerprint!.AkamaiText);
            Assert.Equal(new[] { firstStream }, connection.RequestStreams);
        }

        /// <summary>
        ///     By default, the same, except that push stays disabled.
        /// </summary>
        [Theory]
        [MemberData(nameof(Fingerprints))]
        public async Task Best_Effort_The_Remote_Sees_What_The_Mirror_Announces(
            string text, int? weight, bool exclusive, int firstStream)
        {
            var fingerprint = Create(text, weight, exclusive, firstStream);
            var expected = fingerprint.GetMirror(FingerprintMirrorPolicy.BestEffort).Sent;

            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());
            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", recorder.Port, fingerprint);

            Assert.Equal(200, (await client.Get("/")).StatusCode);

            recorder.ThrowIfFaulted();

            Assert.Equal(expected, Assert.Single(recorder.Connections).Fingerprint);
        }

        [Theory]
        [InlineData(Chromium, 256, true, 1)]
        [InlineData(Firefox, 42, false, 3)]
        [InlineData(Curl, null, false, 1)]
        public async Task Best_Effort_A_Browser_Or_Curl_Is_Seen_As_It_Is(
            string text, int? weight, bool exclusive, int firstStream)
        {
            var fingerprint = Create(text, weight, exclusive, firstStream);

            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());
            await using var client = await H2ShapedClient.Connect(endPoint, "localhost", recorder.Port, fingerprint);

            Assert.Equal(200, (await client.Get("/")).StatusCode);

            var seen = Assert.Single(recorder.Connections).Fingerprint!;

            Assert.Equal(text, seen.AkamaiText);
            Assert.Equal(fingerprint.HeadersPriority, seen.HeadersPriority);
            Assert.Equal(firstStream, seen.FirstStreamIdentifier);
        }

        [Theory]
        [InlineData(PushEnabled, null, "1:4096;2:0;4:65535|0|0|m,s,p,a")]
        [InlineData(PushEnabled, FingerprintMirrorPolicy.Exact, PushEnabled)]
        [InlineData(PushNotAnnounced, null, "2:0;4:16777216|16711681|0|m,p,a,s")]
        [InlineData(PushNotAnnounced, FingerprintMirrorPolicy.Exact, PushNotAnnounced)]
        public async Task The_Policy_Decides_What_Is_Announced_About_Push(
            string client, FingerprintMirrorPolicy? policy, string seen)
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, policy, MirrorEveryClient());

            await using var shaped = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, H2Fingerprint.Parse(client));

            Assert.Equal(200, (await shaped.Get("/")).StatusCode);
            Assert.Equal(seen, Assert.Single(recorder.Connections).Fingerprint!.AkamaiText);
        }

        [Fact]
        public async Task The_Headers_Of_The_Client_Follow_Its_Pseudo_Headers()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, FirefoxFingerprint);

            await client.Get("/", new KeyValuePair<string, string>[] {
                new("user-agent", "Mozilla/5.0 Firefox/142.0"),
                new("accept", "text/html"),
                new("accept-language", "en-US,en;q=0.5"),
                new("accept-encoding", "gzip, deflate, br, zstd"),
                new("upgrade-insecure-requests", "1"),
                new("sec-fetch-dest", "document"),
                new("priority", "u=0, i"),
                new("te", "trailers")
            });

            Assert.Equal(
                new[] {
                    ":method", ":path", ":authority", ":scheme", "user-agent", "accept", "accept-language",
                    "accept-encoding", "upgrade-insecure-requests", "sec-fetch-dest", "priority", "te"
                },
                Assert.Single(recorder.Connections).FirstRequestHeaderNames);
        }

        /// <summary>
        ///     A browser sends one cookie field per cookie, before its last headers. The remote
        ///     gets them at the same place.
        /// </summary>
        [Fact]
        public async Task The_Cookies_Of_The_Client_Stay_Where_It_Put_Them()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, ChromiumFingerprint);

            await client.Get("/", new KeyValuePair<string, string>[] {
                new("sec-ch-ua", "\"Chromium\";v=\"158\""),
                new("user-agent", "Mozilla/5.0 Chrome/158.0.0.0"),
                new("accept", "text/html"),
                new("accept-encoding", "gzip, deflate, br, zstd"),
                new("accept-language", "en-US,en;q=0.9"),
                new("cookie", "session=1"),
                new("cookie", "theme=dark"),
                new("priority", "u=0, i")
            });

            Assert.Equal(
                new[] {
                    ":method", ":authority", ":scheme", ":path", "sec-ch-ua", "user-agent", "accept",
                    "accept-encoding", "accept-language", "cookie", "cookie", "priority"
                },
                Assert.Single(recorder.Connections).FirstRequestHeaderNames);
        }

        [Fact]
        public async Task The_Requests_Of_The_Client_Go_On_From_Its_First_Stream()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, FirefoxFingerprint);

            for (var i = 0; i < 3; i++) {
                Assert.Equal(200, (await client.Get($"/{i}")).StatusCode);
            }

            Assert.Equal(new[] { 3, 5, 7 }, Assert.Single(recorder.Connections).RequestStreams);
        }

        /// <summary>
        ///     The fingerprint is part of what identifies a connection to the remote: two
        ///     clients that send the same share one, two that differ do not.
        ///     The TLS fingerprint is part of it as well, so both clients send the ClientHello
        ///     of fluxzy: the engine of the operating system does not send the same one when it
        ///     resumes a session.
        /// </summary>
        [Fact]
        public async Task Clients_With_The_Same_Fingerprint_Share_A_Connection_To_The_Remote()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            await using (var first = await H2ShapedClient.Connect(
                             endPoint, "localhost", recorder.Port, ChromiumFingerprint, new AdvancedTlsSettings())) {
                await first.Get("/");
            }

            await using (var second = await H2ShapedClient.Connect(
                             endPoint, "localhost", recorder.Port, ChromiumFingerprint, new AdvancedTlsSettings())) {
                await second.Get("/");
            }

            var connection = Assert.Single(recorder.Connections);

            Assert.Equal(ChromiumFingerprint, connection.Fingerprint);
            Assert.Equal(new[] { 1, 3 }, connection.RequestStreams);
        }

        [Fact]
        public async Task Clients_With_Different_Fingerprints_Do_Not_Share_A_Connection_To_The_Remote()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            await using var chromium = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, ChromiumFingerprint);

            await using var firefox = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, FirefoxFingerprint);

            await chromium.Get("/");
            await firefox.Get("/");
            await chromium.Get("/");
            await firefox.Get("/");

            var connections = recorder.Connections;

            Assert.Equal(2, connections.Count);
            Assert.Equal(new[] { Chromium, Firefox }, connections.Select(c => c.Fingerprint!.AkamaiText));
            Assert.Equal(new[] { 1, 3 }, connections[0].RequestStreams);
            Assert.Equal(new[] { 3, 5 }, connections[1].RequestStreams);
        }

        /// <summary>
        ///     The filter of the rule selects what is mirrored. The other exchanges of the same
        ///     client open the connection to the remote as fluxzy does.
        /// </summary>
        [Fact]
        public async Task The_Filter_Of_The_Rule_Selects_The_Exchanges_That_Are_Mirrored()
        {
            await using var recorder = H2FirstFlightRecorder.Start();

            await using var proxy = StartProxy(out var endPoint, null,
                new Rule(new MirrorClientFingerprintAction(), new PathFilter("/mirrored")));

            await using var client = await H2ShapedClient.Connect(
                endPoint, "localhost", recorder.Port, FirefoxFingerprint);

            await client.Get("/plain");
            await client.Get("/mirrored");

            var connections = recorder.Connections;

            Assert.Equal(2, connections.Count);
            Assert.Equal(H2Fingerprint.Default, connections[0].Fingerprint);
            Assert.Equal(FirefoxFingerprint, connections[1].Fingerprint);
        }

        /// <summary>
        ///     A client that speaks HTTP/1.1 has no HTTP/2 fingerprint. Its ClientHello, which
        ///     is mirrored, offers HTTP/1.1 only, so the remote is spoken to over HTTP/1.1.
        /// </summary>
        [Fact]
        public async Task A_Client_That_Speaks_Http11_Is_Carried_Over_Http11_To_The_Remote()
        {
            await using var host = await InProcessHost.Create(app =>
            {
                app.MapGet("/protocol", (HttpContext ctx) => Results.Ok(ctx.Request.Protocol));
            }, suppressLogging: true);

            await using var proxy = StartProxy(out var endPoint, null, MirrorEveryClient());

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version11);
            using var response = await client.GetAsync($"{host.BaseUrl}/protocol");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(HttpVersion.Version11, response.Version);
            Assert.Contains("HTTP/1.1", await response.Content.ReadAsStringAsync());
        }

        /// <summary>
        ///     A real HTTP/2 client stack, not a shaped one: it is offered HTTP/2 because of the
        ///     rule, and the remote sees what it sent.
        /// </summary>
        [Fact]
        public async Task The_Http_Client_Of_Dotnet_Is_Mirrored()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(out var endPoint, FingerprintMirrorPolicy.Exact, MirrorEveryClient());

            using var client = Socks5ClientFactory.Create(endPoint, httpVersion: HttpVersion.Version20);

            for (var i = 0; i < 2; i++) {
                using var response = await client.GetAsync($"{recorder.BaseUrl}/");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(HttpVersion.Version20, response.Version);
            }

            var seen = Assert.Single(recorder.Connections);

            Assert.NotEqual(H2Fingerprint.Default, seen.Fingerprint);
            Assert.NotEmpty(seen.Fingerprint!.Settings);
            Assert.Equal(new[] { 1, 3 }, seen.RequestStreams);
        }

        private static Rule[] MirrorEveryClient()
        {
            return new[] { new Rule(new MirrorClientFingerprintAction(), AnyFilter.Default) };
        }

        private static Proxy StartProxy(out IPEndPoint endPoint, FingerprintMirrorPolicy? policy, params Rule[] rules)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            if (policy.HasValue)
                setting.SetFingerprintMirrorPolicy(policy.Value);

            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(rules);

            var proxy = new Proxy(setting);

            endPoint = proxy.Run().First();

            return proxy;
        }
    }
}
