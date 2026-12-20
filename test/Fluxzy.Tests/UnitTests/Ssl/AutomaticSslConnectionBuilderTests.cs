// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Ssl
{
    public class AutomaticSslConnectionBuilderTests
    {
        private const string Ja3 = "771,4865-4866-4867-49195,0-23-65281-10-11-35-16-5-13-51-45-43,29-23-24,0";

        private static SslConnectionBuilderOptions Options(AdvancedTlsSettings? tlsSettings)
        {
            return new SslConnectionBuilderOptions(
                "example.com", SslProtocols.None, new List<SslApplicationProtocol>(),
                null, false, null, false, tlsSettings);
        }

        private static async Task<string> EngineChosenFor(AdvancedTlsSettings? tlsSettings)
        {
            var defaultEngine = new RecordingEngine("default");
            var fingerprintEngine = new RecordingEngine("fingerprint");
            var builder = new AutomaticSslConnectionBuilder(defaultEngine, fingerprintEngine);
            var options = Options(tlsSettings);

            await Assert.ThrowsAsync<EngineCalledException>(() =>
                builder.AuthenticateAsClient(Stream.Null, options, _ => { }, CancellationToken.None));

            Assert.Equal(1, defaultEngine.Calls + fingerprintEngine.Calls);

            var chosen = defaultEngine.Calls == 1 ? defaultEngine : fingerprintEngine;

            Assert.Same(options, chosen.LastOptions);

            return chosen.Name;
        }

        [Fact]
        public async Task No_Tls_Setting_Goes_To_The_Default_Engine()
        {
            Assert.Equal("default", await EngineChosenFor(null));
            Assert.Equal("default", await EngineChosenFor(new AdvancedTlsSettings()));
        }

        [Fact]
        public async Task A_Fingerprint_Goes_To_The_Fingerprint_Engine()
        {
            var tlsSettings = new AdvancedTlsSettings {
                TlsFingerPrint = TlsFingerPrint.ParseFromJa3(Ja3)
            };

            Assert.Equal("fingerprint", await EngineChosenFor(tlsSettings));
        }

        [Fact]
        public async Task A_Mirror_Goes_To_The_Fingerprint_Engine()
        {
            var client = ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture("chrome"))!;

            foreach (var policy in new[] { FingerprintMirrorPolicy.BestEffort, FingerprintMirrorPolicy.Exact }) {
                var tlsSettings = new AdvancedTlsSettings {
                    ClientHelloMirror = ClientHelloMirror.For(client, policy)
                };

                Assert.Equal("fingerprint", await EngineChosenFor(tlsSettings));
            }
        }

        [Fact]
        public async Task A_Mirror_With_Nothing_To_Send_Stays_On_The_Default_Engine()
        {
            var tlsSettings = new AdvancedTlsSettings {
                ClientHelloMirror = ClientHelloMirror.NoClientHello
            };

            Assert.Equal("default", await EngineChosenFor(tlsSettings));
        }

        [Fact]
        public async Task Settings_That_Do_Not_Shape_The_ClientHello_Stay_On_The_Default_Engine()
        {
            var tlsSettings = new AdvancedTlsSettings {
                H2StreamSetting = new H2StreamSetting(),
                ExportCertificateInSslInfo = true
            };

            Assert.Equal("default", await EngineChosenFor(tlsSettings));
        }

        [Fact]
        public void BouncyCastle_Asked_For_Every_Connection_Is_Not_Wrapped()
        {
            Assert.IsType<BouncyCastleConnectionBuilder>(AutomaticSslConnectionBuilder.Create(true));
            Assert.IsType<AutomaticSslConnectionBuilder>(AutomaticSslConnectionBuilder.Create(false));
        }

        private sealed class EngineCalledException : Exception
        {
        }

        private sealed class RecordingEngine : ISslConnectionBuilder
        {
            public RecordingEngine(string name)
            {
                Name = name;
            }

            public string Name { get; }

            public int Calls { get; private set; }

            public SslConnectionBuilderOptions? LastOptions { get; private set; }

            public Task<SslConnection> AuthenticateAsClient(
                Stream innerStream, SslConnectionBuilderOptions sslOptions, Action<string> onKeyReceived,
                CancellationToken token)
            {
                Calls++;
                LastOptions = sslOptions;

                return Task.FromException<SslConnection>(new EngineCalledException());
            }
        }
    }
}
