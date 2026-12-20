// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Clients.Ssl.Mirror;

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     A TLS engine that negotiates everything except what a test takes away from it, and
    ///     knows the extensions a test tells it about.
    /// </summary>
    internal sealed class FakeTlsEngine : ITlsEngineCapabilities
    {
        public HashSet<ushort> MissingVersions { get; } = new();

        public HashSet<ushort> MissingCipherSuites { get; } = new();

        public HashSet<ushort> MissingGroups { get; } = new();

        public HashSet<ushort> MissingSignatureSchemes { get; } = new();

        public Dictionary<ushort, TlsExtensionSupport> Extensions { get; } = new();

        /// <summary>
        ///     What the engine says of an extension that is not in <see cref="Extensions" />.
        /// </summary>
        public TlsExtensionSupport DefaultExtensionSupport { get; set; } = TlsExtensionSupport.Supported;

        public ushort[] CertificateCompressionAlgorithms { get; set; } = { 1, 2, 3 };

        public bool SupportsVersion(ushort version)
        {
            return version is >= 0x0301 and <= 0x0304 && !MissingVersions.Contains(version);
        }

        public bool SupportsCipherSuite(ushort cipherSuite)
        {
            // The signalling values are not suites: an engine does not support them.
            return cipherSuite is not (0x00FF or 0x5600) && !MissingCipherSuites.Contains(cipherSuite);
        }

        public bool SupportsGroup(ushort group)
        {
            return !MissingGroups.Contains(group);
        }

        public bool SupportsSignatureScheme(ushort signatureScheme)
        {
            return !MissingSignatureSchemes.Contains(signatureScheme);
        }

        public TlsExtensionSupport GetExtensionSupport(ushort type)
        {
            return Extensions.TryGetValue(type, out var support) ? support : DefaultExtensionSupport;
        }
    }
}
