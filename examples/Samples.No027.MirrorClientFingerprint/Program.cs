// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Fluxzy;
using Fluxzy.Rules.Actions;

namespace Samples.No027.MirrorClientFingerprint
{
    internal class Program
    {
        /// <summary>
        /// A server that looks at the TLS fingerprint (JA3, JA4) or at the HTTP/2 fingerprint of its
        /// clients sees the proxy, not the client behind it. MirrorClientFingerprintAction makes fluxzy
        /// open the connection to the remote with the ClientHello and the HTTP/2 preamble the client
        /// sent, so the remote sees the client.
        ///
        /// This sample sends the same request with curl to a service that answers with the fingerprints
        /// it received: through a proxy that does not mirror, then through a mirroring one with each of
        /// the two policies. It prints what the remote saw next to what fluxzy read from the client.
        ///
        /// Run it with --listen to keep a mirroring proxy up and try it with your own client:
        ///     curl -k -x http://127.0.0.1:44344 https://tls.peet.ws/api/all
        /// </summary>
        static async Task Main(string[] args)
        {
            var plain = await Measure(mirror: null);
            var bestEffort = await Measure(FingerprintMirrorPolicy.BestEffort);
            var exact = await Measure(FingerprintMirrorPolicy.Exact);

            Console.WriteLine("TLS fingerprint (JA4)");
            Console.WriteLine($"  sent by the client                      : {plain.ClientJa4}");
            Console.WriteLine($"  seen by the remote, no mirror           : {plain.RemoteJa4}");
            Console.WriteLine($"  seen by the remote, mirror (BestEffort) : {bestEffort.RemoteJa4}");
            Console.WriteLine($"  seen by the remote, mirror (Exact)      : {exact.RemoteJa4}");
            Console.WriteLine();
            Console.WriteLine("HTTP/2 fingerprint (SETTINGS|WINDOW_UPDATE|PRIORITY|pseudo-header order)");
            Console.WriteLine($"  sent by the client                      : {exact.ClientH2}");
            Console.WriteLine($"  seen by the remote, no mirror           : {plain.RemoteH2}");
            Console.WriteLine($"  seen by the remote, mirror (BestEffort) : {bestEffort.RemoteH2}");
            Console.WriteLine($"  seen by the remote, mirror (Exact)      : {exact.RemoteH2}");

            if (args.Contains("--listen")) {
                await using var proxy = new Proxy(CreateSetting(FingerprintMirrorPolicy.BestEffort, 44344));
                var endPoint = proxy.Run().First();

                Console.WriteLine();
                Console.WriteLine($"Mirroring proxy listening on {endPoint}, press enter to stop");
                Console.ReadLine();
            }
        }

        /// <summary>
        /// The settings of a proxy that mirrors with the given policy, or does not mirror when null.
        /// </summary>
        static FluxzySetting CreateSetting(FingerprintMirrorPolicy? mirror, int port = 0)
        {
            var setting = FluxzySetting
                          .CreateDefault(IPAddress.Loopback, port)

                          // Keeps the fingerprints of the client on each captured exchange
                          // (ClientJa4, ClientH2Fingerprint), with or without the mirror.
                          .SetCollectTlsClientFingerprint(true);

            if (mirror == null) {
                return setting;
            }

            // The action takes no parameter: the filter of the rule selects what is mirrored.
            // Here every exchange is. To mirror only some clients or some hosts, replace WhenAny()
            // with, for instance, When(new TlsClientNameFilter("Chrome")) or WhenHostMatch("example.com").
            //
            // No need to select the BouncyCastle engine or to call SetServeH2: a mirrored
            // connection goes through BouncyCastle by itself, and HTTP/2 is offered to clients
            // as long as a rule holds this action.
            setting.ConfigureRule()
                   .WhenAny().Do(new MirrorClientFingerprintAction());

            // What to do with what the client offers and fluxzy cannot negotiate (a cipher suite, a
            // group, an extension...). BestEffort, the default, leaves it out: a handshake never fails
            // because of the mirror, but the remote may see a JA4 that is neither the one of the client
            // nor the one of fluxzy. Exact offers it as the client did: the remote sees the JA4 of the
            // client, and the exchange is answered with a 528 if the server builds on what fluxzy
            // cannot negotiate.
            setting.SetFingerprintMirrorPolicy(mirror.Value);

            return setting;
        }

        static async Task<Measurement> Measure(FingerprintMirrorPolicy? mirror)
        {
            string? clientJa4 = null;
            string? clientH2 = null;
            string remoteJa4, remoteH2;

            await using (var proxy = new Proxy(CreateSetting(mirror))) {
                // What fluxzy read from the client
                proxy.Writer.ExchangeUpdated += (_, e) => {
                    clientJa4 = e.Original.ClientJa4 ?? clientJa4;
                    clientH2 = e.Original.ClientH2Fingerprint ?? clientH2;
                };

                var endPoint = proxy.Run().First();

                // What the remote saw
                var body = await Curl(
                    "--silent", "--insecure", "--proxy", $"http://127.0.0.1:{endPoint.Port}",
                    "https://tls.peet.ws/api/all");

                using var json = JsonDocument.Parse(body);

                remoteJa4 = json.RootElement.GetProperty("tls").GetProperty("ja4").GetString()!;

                remoteH2 = json.RootElement.TryGetProperty("http2", out var http2)
                    ? http2.GetProperty("akamai_fingerprint").GetString()!
                    : "(HTTP/1.1)";
            }

            return new Measurement(clientJa4, clientH2 ?? "(HTTP/1.1)", remoteJa4, remoteH2);
        }

        /// <summary>
        /// The client is curl and not HttpClient, because HttpClient runs on the same TLS stack as
        /// fluxzy: the remote would see about the same fingerprint with and without the mirror.
        /// --insecure keeps the sample running on a machine that does not trust the root CA of fluxzy.
        /// </summary>
        static async Task<string> Curl(params string[] arguments)
        {
            var startInfo = new ProcessStartInfo("curl") { RedirectStandardOutput = true };

            foreach (var argument in arguments) {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)!;

            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();

            if (process.ExitCode != 0) {
                throw new InvalidOperationException($"curl exited with code {process.ExitCode}");
            }

            return output;
        }

        record Measurement(string? ClientJa4, string ClientH2, string RemoteJa4, string RemoteH2);
    }
}
