// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.BouncyCastle;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core.ClientHello;
using Fluxzy.Readers;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests.UnitTests.ClientHello;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     A dump directory made by a proxy that has been stopped since.
    /// </summary>
    internal sealed class ClientJa4Capture : IDisposable
    {
        private ClientJa4Capture(string directory)
        {
            Directory = directory;
        }

        public string Directory { get; }

        public IReadOnlyList<ExchangeInfo> ReadExchanges()
        {
            return new DirectoryArchiveReader(Directory).ReadAllExchanges().OrderBy(e => e.Id).ToList();
        }

        /// <summary>
        ///     The fingerprint of a captured client.
        /// </summary>
        public static TlsClientHelloFingerprint Fingerprint(string captureName)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(captureName))!;
        }

        /// <summary>
        ///     Adds a rule that reads the fingerprint, which makes the proxy collect it.
        /// </summary>
        public static void ReadByARule(FluxzySetting setting)
        {
            setting.AddAlterationRules(
                new AddResponseHeaderAction("x-client-ja4", "${user.ja4}"),
                new TlsClientFingerprintFilter("(?<ja4>.+)", StringSelectorOperation.Regex));
        }

        /// <summary>
        ///     Archives what <paramref name="act" /> sends through the proxy.
        /// </summary>
        public static async Task<ClientJa4Capture> Create(
            Action<FluxzySetting> configure, Func<UpstreamHelloSetup, Task> act)
        {
            var directory = Path.Combine(Path.GetTempPath(), "fluxzy-tests", Guid.NewGuid().ToString("N"));

            await using (var setup = await UpstreamHelloSetup.Start(HttpProtocols.Http1AndHttp2, setting => {
                             setting.SetArchivingPolicy(ArchivingPolicy.CreateFromDirectory(directory));
                             configure(setting);
                         })) {
                await act(setup);
            }

            // The proxy is disposed: the archive is complete.
            return new ClientJa4Capture(directory);
        }

        /// <summary>
        ///     Archives one exchange, made by a client that presents the ClientHello of a
        ///     captured client.
        /// </summary>
        public static Task<ClientJa4Capture> Create(string captureName, Action<FluxzySetting> configure)
        {
            return Create(configure, async setup => {
                var response = await TlsShapedClient.Get(
                    setup.ProxyEndPoint, "localhost", setup.HostPort, "/",
                    new AdvancedTlsSettings {
                        ClientHelloMirror = ClientHelloMirror.Create(
                            Fingerprint(captureName), BouncyCastleCapabilities.Instance, true)
                    });

                if (response.StatusCode != 200)
                    throw new InvalidOperationException($"The exchange failed: {response.Body}");
            });
        }

        public void Dispose()
        {
            try {
                System.IO.Directory.Delete(Directory, true);
            }
            catch (IOException) {
                // A leftover in the temporary directory does not fail a test.
            }
        }
    }
}
