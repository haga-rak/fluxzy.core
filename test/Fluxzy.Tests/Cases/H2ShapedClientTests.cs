// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Text;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cases
{
    /// <summary>
    ///     The two halves of the HTTP/2 fingerprint tooling against each other, then the client
    ///     against fluxzy: a client that sends a chosen first flight, and a server that records
    ///     the first flight it receives.
    /// </summary>
    public class H2ShapedClientTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string Curl = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";

        private const string FirefoxWithPriorityFrames =
            "1:65536;4:131072;5:16384|12517377|3:0:0:201,5:0:0:101,7:0:0:1,9:0:7:1,11:0:3:1,13:0:0:241|m,p,a,s";

        private const string UnknownSettingAndNoWindowUpdate = "4:1048576;9:1;60042:678860191|0|0|a,m,p,s";

        /// <summary>
        ///     The text, then what it does not hold: the priority of HEADERS (weight, exclusive)
        ///     and the first stream.
        /// </summary>
        public static IEnumerable<object?[]> Fingerprints()
        {
            yield return new object?[] { Chromium, 256, true, 1 };
            yield return new object?[] { Firefox, 42, false, 3 };
            yield return new object?[] { Curl, null, false, 1 };
            yield return new object?[] { FirefoxWithPriorityFrames, 42, false, 15 };
            yield return new object?[] { UnknownSettingAndNoWindowUpdate, 1, false, 1 };
        }

        private static H2Fingerprint Create(string text, int? weight, bool exclusive, int firstStream)
        {
            return H2Fingerprint.Parse(
                text, weight.HasValue ? new H2StreamPriority(weight.Value, 0, exclusive) : null, firstStream);
        }

        [Fact]
        public void The_First_Flight_Is_The_Preface_Then_The_Frames_Of_The_Fingerprint()
        {
            var fingerprint = H2Fingerprint.Parse("1:65536;9:7|15663105|3:0:0:201,5:1:3:1|m,a,s,p");

            var expected = Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n").Concat(new byte[] {
                // SETTINGS, 12 bytes, stream 0
                0, 0, 12, 0x4, 0, 0, 0, 0, 0,
                0, 1, 0, 1, 0, 0,
                0, 9, 0, 0, 0, 7,

                // WINDOW_UPDATE, 4 bytes, stream 0: 15663105 is 0x00EF0001
                0, 0, 4, 0x8, 0, 0, 0, 0, 0,
                0x00, 0xEF, 0x00, 0x01,

                // PRIORITY, stream 3: depends on 0, weight 201
                0, 0, 5, 0x2, 0, 0, 0, 0, 3,
                0, 0, 0, 0, 200,

                // PRIORITY, stream 5: depends on 3 exclusively, weight 1
                0, 0, 5, 0x2, 0, 0, 0, 0, 5,
                0x80, 0, 0, 3, 0
            }).ToArray();

            Assert.Equal(expected, H2ShapedClient.BuildFirstFlight(fingerprint));
        }

        [Fact]
        public void A_Fingerprint_Without_Window_Update_Sends_None()
        {
            var flight = H2ShapedClient.BuildFirstFlight(H2Fingerprint.Parse("3:100|0|0|m,s,a,p"));

            // The preface, then a single frame of 6 bytes.
            Assert.Equal(24 + 9 + 6, flight.Length);
        }

        [Theory]
        [MemberData(nameof(Fingerprints))]
        public async Task The_Recorder_Reads_The_Fingerprint_The_Client_Sent(
            string text, int? weight, bool exclusive, int firstStream)
        {
            var fingerprint = Create(text, weight, exclusive, firstStream);

            await using var recorder = H2FirstFlightRecorder.Start();

            await using var client = await H2ShapedClient.ConnectDirect(
                new IPEndPoint(IPAddress.Loopback, recorder.Port), "localhost", fingerprint);

            var response = await client.Get("/");

            recorder.ThrowIfFaulted();

            var connection = Assert.Single(recorder.Connections);

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(firstStream, response.StreamIdentifier);
            Assert.Equal(fingerprint, connection.Fingerprint);
            Assert.Equal(text, connection.Fingerprint!.AkamaiText);
        }

        [Fact]
        public async Task The_Requests_Follow_Each_Other_From_The_First_Stream()
        {
            await using var recorder = H2FirstFlightRecorder.Start();

            await using var client = await H2ShapedClient.ConnectDirect(
                new IPEndPoint(IPAddress.Loopback, recorder.Port), "localhost",
                Create(Firefox, 42, false, 3));

            for (var i = 0; i < 3; i++) {
                Assert.Equal(200, (await client.Get($"/{i}")).StatusCode);
            }

            Assert.Equal(new[] { 3, 5, 7 }, Assert.Single(recorder.Connections).RequestStreams);
        }

        [Fact]
        public async Task The_Headers_Are_Sent_In_The_Order_Given()
        {
            await using var recorder = H2FirstFlightRecorder.Start();

            await using var client = await H2ShapedClient.ConnectDirect(
                new IPEndPoint(IPAddress.Loopback, recorder.Port), "localhost",
                Create(Chromium, 256, true, 1));

            await client.Get("/", new KeyValuePair<string, string>[] {
                new("sec-ch-ua", "\"Chromium\";v=\"158\""),
                new("user-agent", new string('u', 300)),
                new("accept", "*/*")
            });

            Assert.Equal(
                new[] { ":method", ":authority", ":scheme", ":path", "sec-ch-ua", "user-agent", "accept" },
                Assert.Single(recorder.Connections).FirstRequestHeaderNames);
        }

        /// <summary>
        ///     fluxzy, serving HTTP/2, answers a client whatever its first flight: settings it
        ///     does not know, PRIORITY frames, a priority in HEADERS, a first stream other than 1.
        /// </summary>
        [Theory]
        [MemberData(nameof(Fingerprints))]
        public async Task Fluxzy_Serves_A_Client_Whatever_Its_First_Flight(
            string text, int? weight, bool exclusive, int firstStream)
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(serveH2: true, out var proxyEndPoint);

            await using var client = await H2ShapedClient.Connect(
                proxyEndPoint, "localhost", host.Port, Create(text, weight, exclusive, firstStream));

            var first = await client.Get("/hello");
            var second = await client.Get("/hello");

            Assert.Equal(200, first.StatusCode);
            Assert.Contains("Hello from Kestrel!", first.BodyText);
            Assert.Equal(firstStream, first.StreamIdentifier);

            Assert.Equal(200, second.StatusCode);
            Assert.Contains("Hello from Kestrel!", second.BodyText);
            Assert.Equal(firstStream + 2, second.StreamIdentifier);
        }

        [Fact]
        public async Task The_Headers_Of_The_Client_Reach_The_Remote_Through_Fluxzy()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(serveH2: true, out var proxyEndPoint);

            await using var client = await H2ShapedClient.Connect(
                proxyEndPoint, "localhost", host.Port, Create(Firefox, 42, false, 3));

            var response = await client.Get("/echo", new KeyValuePair<string, string>[] {
                new("user-agent", "shaped-client"),
                new("x-shaped", "1")
            });

            Assert.Equal(200, response.StatusCode);
            Assert.Contains("shaped-client", response.BodyText);
            Assert.Contains("x-shaped", response.BodyText, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     Nothing passes the HTTP/2 fingerprint of the client on: the remote sees the one
        ///     of fluxzy.
        /// </summary>
        [Fact]
        public async Task Without_A_Rule_The_Remote_Sees_The_Fingerprint_Of_Fluxzy_Not_The_One_Of_The_Client()
        {
            await using var recorder = H2FirstFlightRecorder.Start();
            await using var proxy = StartProxy(serveH2: true, out var proxyEndPoint);

            await using var client = await H2ShapedClient.Connect(
                proxyEndPoint, "localhost", recorder.Port, Create(Chromium, 256, true, 1));

            var response = await client.Get("/");

            recorder.ThrowIfFaulted();

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(H2Fingerprint.Default, Assert.Single(recorder.Connections).Fingerprint);
        }

        [Fact]
        public async Task A_Proxy_That_Does_Not_Serve_H2_Is_Reported()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(serveH2: false, out var proxyEndPoint);

            var exception = await Assert.ThrowsAsync<H2NotNegotiatedException>(() => H2ShapedClient.Connect(
                proxyEndPoint, "localhost", host.Port, Create(Chromium, 256, true, 1)));

            Assert.Equal(SslApplicationProtocol.Http11, exception.Negotiated);
        }

        /// <summary>
        ///     The ClientHello and the HTTP/2 first flight can both be chosen on one connection.
        /// </summary>
        [Fact]
        public async Task The_Tls_Engine_Of_The_Shaped_Tls_Client_Can_Carry_The_First_Flight()
        {
            await using var host = await InProcessHost.Create(suppressLogging: true);
            await using var proxy = StartProxy(serveH2: true, out var proxyEndPoint);

            await using var client = await H2ShapedClient.Connect(
                proxyEndPoint, "localhost", host.Port, Create(Chromium, 256, true, 1), new AdvancedTlsSettings());

            var response = await client.Get("/hello");

            Assert.Equal(200, response.StatusCode);
            Assert.Contains("Hello from Kestrel!", response.BodyText);
        }

        private static Proxy StartProxy(bool serveH2, out IPEndPoint endPoint)
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetServeH2(serveH2);
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

            var proxy = new Proxy(setting);

            endPoint = proxy.Run().First();

            return proxy;
        }
    }
}
