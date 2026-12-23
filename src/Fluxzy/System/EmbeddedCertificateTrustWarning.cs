// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Certificates;
using Fluxzy.Core;

namespace Fluxzy.Cli
{
    internal static class EmbeddedCertificateTrustWarning
    {
        /// <summary>
        ///     The warning to print when the built-in root CA is trusted on this machine, null otherwise
        /// </summary>
        public static string? GetMessage(
            EnvironmentProvider environmentProvider, CertificateAuthorityManager certificateAuthorityManager)
        {
            if (environmentProvider.EnvironmentVariableActive(EmbeddedCertificateWarning.DisableVariable)) {
                return null;
            }

            try {
                using var embedded = FluxzySecurity.LoadEmbeddedCertificate();

                if (!certificateAuthorityManager.IsCertificateInstalled(embedded)) {
                    return null;
                }

                return "WARNING: the fluxzy built-in root CA is trusted on this machine. Its private key is public: " +
                       "anyone can intercept the TLS traffic of this machine for as long as it stays trusted. " +
                       $"Remove it with `fluxzy cert uninstall {embedded.Thumbprint}`.";
            }
            catch (Exception) {
                return null;
            }
        }
    }
}
