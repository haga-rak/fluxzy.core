// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Security;
using System.Security.Authentication;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl.Mirror;
using Org.BouncyCastle.Tls;
using Org.BouncyCastle.Tls.Crypto;

#pragma warning disable SYSLIB0039

namespace Fluxzy.Clients.Ssl.BouncyCastle
{
    internal class FluxzyClientProtocol : TlsClientProtocol
    {
        private readonly FingerPrintTlsExtensionsEnforcer _extensionEnforcer;
        private readonly NssLogWriter _logWriter;
        private readonly ClientHelloMirrorSession? _mirrorSession;
        private TlsSecret? _localSecret;

        public FluxzyClientProtocol(
            Stream stream, FingerPrintTlsExtensionsEnforcer _extensionEnforcer, NssLogWriter logWriter,
            ClientHelloMirrorSession? mirrorSession = null)
            : base(stream)
        {
            this._extensionEnforcer = _extensionEnforcer;
            _logWriter = logWriter;
            _mirrorSession = mirrorSession;
        }

        public ProtocolName? ApplicationProtocol => PlainSecurityParameters.ApplicationProtocol;

        public ProtocolVersion ProtocolVersion => SessionParameters.NegotiatedVersion;

        public SessionParameters SessionParameters => Context.Session.ExportSessionParameters();

        public SecurityParameters PlainSecurityParameters => Context.SecurityParameters;

        public SslApplicationProtocol GetApplicationProtocol()
        {
            if (ApplicationProtocol == null)
                return SslApplicationProtocol.Http11;

            var str = ApplicationProtocol.GetUtf8Decoding();

            if (str == "http/1.1")
                return SslApplicationProtocol.Http11;

            if (str.Equals("h2"))
                return SslApplicationProtocol.Http2;

            return SslApplicationProtocol.Http11;
        }
        
        public SslProtocols GetSChannelProtocol()
        {
            var version = ProtocolVersion;

            if (version.IsEqualOrEarlierVersionOf(ProtocolVersion.SSLv3))
#pragma warning disable CS0618
                return SslProtocols.Ssl3;
#pragma warning restore CS0618

            if (version.IsEqualOrEarlierVersionOf(ProtocolVersion.TLSv10))
                return SslProtocols.Tls;

            if (version.IsEqualOrEarlierVersionOf(ProtocolVersion.TLSv11))
                return SslProtocols.Tls11;

            if (version.IsEqualOrEarlierVersionOf(ProtocolVersion.TLSv12))
                return SslProtocols.Tls12;

#if NETCOREAPP
            if (version.IsEqualOrEarlierVersionOf(ProtocolVersion.TLSv13))
                return SslProtocols.Tls13;
#endif

            throw new ArgumentOutOfRangeException("Unknown TLS protocol");
        }

        protected override void SendClientHelloMessage()
        {
            if (!TryWriteMirroredClientHello(out var message)) {
                base.SendClientHelloMessage();

                return;
            }

            message.PrepareClientHello(m_handshakeHash, 0);
            message.SendClientHello(this, m_handshakeHash, 0);
        }

        protected override ValueTask SendClientHelloMessageAsync()
        {
            if (!TryWriteMirroredClientHello(out var message))
                return base.SendClientHelloMessageAsync();

            message.PrepareClientHello(m_handshakeHash, 0);

            return message.SendClientHelloAsync(this, m_handshakeHash, 0);
        }

        /// <summary>
        ///     Writes the ClientHello the engine prepared, with the cipher suites and the
        ///     extensions laid out as the mirrored client does. The engine would otherwise write
        ///     the extensions in an order of its own.
        ///     Also runs for the second ClientHello, after a HelloRetryRequest.
        /// </summary>
        private bool TryWriteMirroredClientHello([NotNullWhen(true)] out HandshakeMessageOutput? message)
        {
            message = null;

            // Binders (pre_shared_key) are computed over the bytes the engine writes: a
            // connection that resumes a session is left to the engine. A mirror never resumes.
            if (_mirrorSession == null || m_clientHello.BindersSize != 0 || m_clientBinders != null)
                return false;

            message = new HandshakeMessageOutput(HandshakeType.client_hello);

            TlsUtilities.WriteVersion(m_clientHello.Version, message);
            message.Write(m_clientHello.Random, 0, m_clientHello.Random.Length);
            TlsUtilities.WriteOpaque8(m_clientHello.SessionID, message);
            TlsUtilities.WriteUint16ArrayWithUint16Length(_mirrorSession.CipherSuites, message);
            TlsUtilities.WriteOpaque8(_mirrorSession.Mirror.CompressionMethods, message);

            _mirrorSession.WriteExtensions(message, m_clientHello.Extensions, (int) message.Length);

            return true;
        }

        protected override void CompleteHandshake()
        {
            base.CompleteHandshake();

            // Write key for TLS 1.2 and lower 

            if (ProtocolVersion.IsEqualOrEarlierVersionOf(ProtocolVersion.TLSv12) &&
                Context.Crypto is FluxzyCrypto crypto && crypto.MasterSecret != null) {
                _logWriter.Write(NssLogWriter.CLIENT_RANDOM, PlainSecurityParameters.ClientRandom,
                    crypto.MasterSecret);
            }
        }
        
        protected override async ValueTask Send13FinishedMessageAsync()
        {
            var extensions = _extensionEnforcer.GetAdditionalExtensions(m_serverExtensions);

            foreach (var (type, data) in extensions)
            {
                await HandshakeMessageOutput.SendAsync(this, type, data);
            }

            await base.Send13FinishedMessageAsync();
        }

        protected override void Handle13HandshakeMessage(short type, HandshakeMessageInput buf)
        {
            base.Handle13HandshakeMessage(type, buf);

            // Here we shall extract the application keys    

            var alreadyUsed = PlainSecurityParameters.TrafficSecretClient == _localSecret;

            if (!alreadyUsed) {
                _logWriter.Write(NssLogWriter.CLIENT_TRAFFIC_SECRET_0, PlainSecurityParameters.ClientRandom,
                    PlainSecurityParameters.TrafficSecretClient.ExtractKeySilently());

                _logWriter.Write(NssLogWriter.SERVER_TRAFFIC_SECRET_0, PlainSecurityParameters.ClientRandom,
                    PlainSecurityParameters.TrafficSecretServer.ExtractKeySilently());

                if (PlainSecurityParameters.ExporterMasterSecret != null) {
                    _logWriter.Write(NssLogWriter.EXPORTER_SECRET, PlainSecurityParameters.ClientRandom,
                        PlainSecurityParameters.ExporterMasterSecret.ExtractKeySilently());
                }
            }
        }

        protected override async Task Handle13HandshakeMessageAsync(short type, HandshakeMessageInput buf)
        {
            await base.Handle13HandshakeMessageAsync(type, buf).ConfigureAwait(false);

            // Here we shall extract the application keys    

            var alreadyUsed = PlainSecurityParameters.TrafficSecretClient == _localSecret;

            if (!alreadyUsed) {
                _logWriter.Write(NssLogWriter.CLIENT_TRAFFIC_SECRET_0, PlainSecurityParameters.ClientRandom,
                    PlainSecurityParameters.TrafficSecretClient.ExtractKeySilently());

                _logWriter.Write(NssLogWriter.SERVER_TRAFFIC_SECRET_0, PlainSecurityParameters.ClientRandom,
                    PlainSecurityParameters.TrafficSecretServer.ExtractKeySilently());

                if (PlainSecurityParameters.ExporterMasterSecret != null) {
                    _logWriter.Write(NssLogWriter.EXPORTER_SECRET, PlainSecurityParameters.ClientRandom,
                        PlainSecurityParameters.ExporterMasterSecret.ExtractKeySilently());
                }
            }
        }

        protected override void Process13ServerHelloCoda(ServerHello serverHello, bool afterHelloRetryRequest)
        {
            base.Process13ServerHelloCoda(serverHello, afterHelloRetryRequest);

            // Here we shall extract the handshake keys    

            _localSecret = PlainSecurityParameters.TrafficSecretClient;

            _logWriter.Write(NssLogWriter.CLIENT_HANDSHAKE_TRAFFIC_SECRET, PlainSecurityParameters.ClientRandom,
                PlainSecurityParameters.TrafficSecretClient.ExtractKeySilently());

            _logWriter.Write(NssLogWriter.SERVER_HANDSHAKE_TRAFFIC_SECRET, PlainSecurityParameters.ClientRandom,
                PlainSecurityParameters.TrafficSecretServer.ExtractKeySilently());
        }
    }
}
