// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Readers;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     A proxy that archives in a directory, in front of a local server.
    /// </summary>
    internal sealed class ClientH2FingerprintCapture : IAsyncDisposable
    {
        private readonly InProcessHost _host;
        private readonly string _directory;
        private Proxy? _proxy;

        private ClientH2FingerprintCapture(InProcessHost host, Proxy proxy, IPEndPoint proxyEndPoint, string directory)
        {
            _host = host;
            _proxy = proxy;
            _directory = directory;
            ProxyEndPoint = proxyEndPoint;
        }

        public IPEndPoint ProxyEndPoint { get; }

        public int HostPort => _host.Port;

        public string Directory => _directory;

        public static async Task<ClientH2FingerprintCapture> Start(bool serveH2, bool collectEveryFingerprint, params Rule[] rules)
        {
            var host = await InProcessHost.Create(suppressLogging: true);
            var directory = Path.Combine(Path.GetTempPath(), "fluxzy-tests", Guid.NewGuid().ToString("N"));
            var setting = FluxzySetting.CreateLocalRandomPort();

            setting.SetServeH2(serveH2);
            setting.SetCollectTlsClientFingerprint(collectEveryFingerprint);
            setting.SetArchivingPolicy(ArchivingPolicy.CreateFromDirectory(directory));
            setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);
            setting.AddAlterationRules(rules);

            var proxy = new Proxy(setting);

            return new ClientH2FingerprintCapture(host, proxy, proxy.Run().First(), directory);
        }

        /// <summary>
        ///     The directory of a capture, stopped, of one exchange that a client with the given
        ///     HTTP/2 fingerprint sent to a proxy that collects it.
        /// </summary>
        public static async Task<ClientH2FingerprintCapture> CreateWith(H2Fingerprint fingerprint)
        {
            var capture = await Start(true, true);

            await using (var client = await H2ShapedClient.Connect(
                             capture.ProxyEndPoint, "localhost", capture.HostPort, fingerprint)) {
                var response = await client.Get("/hello");

                if (response.StatusCode != 200)
                    throw new InvalidOperationException($"The exchange failed: {response.BodyText}");
            }

            await capture.Stop();

            return capture;
        }

        /// <summary>
        ///     Stops the proxy, which completes the archive, and reads the exchanges that
        ///     are not the tunnels.
        /// </summary>
        public async Task<IReadOnlyList<ExchangeInfo>> Stop()
        {
            if (_proxy != null) {
                await _proxy.DisposeAsync();
                _proxy = null;
            }

            return new DirectoryArchiveReader(_directory)
                   .ReadAllExchanges()
                   .Where(e => e.Method != "CONNECT")
                   .OrderBy(e => e.Id)
                   .ToList();
        }

        public async ValueTask DisposeAsync()
        {
            if (_proxy != null)
                await _proxy.DisposeAsync();

            await _host.DisposeAsync();

            try {
                System.IO.Directory.Delete(_directory, true);
            }
            catch (IOException) {
                // A leftover in the temporary directory does not fail a test.
            }
        }
    }
}
