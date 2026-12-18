// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Fluxzy.Cli.Commands
{
    /// <summary>
    /// The root CA of a session written as PEM files for the clients of the proxy.
    /// The files are removed on dispose.
    /// </summary>
    internal sealed class ExportedCertificateAuthority : IDisposable
    {
        private ExportedCertificateAuthority(string certificatePath, string bundlePath)
        {
            CertificatePath = certificatePath;
            BundlePath = bundlePath;
        }

        /// <summary>
        /// The root CA alone
        /// </summary>
        public string CertificatePath { get; }

        /// <summary>
        /// The system root certificates followed by the root CA. A client that replaces its trust
        /// store with this file still accepts the connections that fluxzy does not decrypt.
        /// </summary>
        public string BundlePath { get; }

        public static ExportedCertificateAuthority Create(FluxzySetting setting, string instanceIdentifier)
        {
            return Create(setting.CaCertificate.GetX509Certificate().ExportCertificatePem(),
                Path.Combine(Path.GetTempPath(), "fluxzy.cli"), instanceIdentifier);
        }

        public static ExportedCertificateAuthority Create(string certificatePem, string directory, string identifier)
        {
            Directory.CreateDirectory(directory);

            var certificatePath = Path.Combine(directory, $"ca-{identifier}.pem");
            var bundlePath = Path.Combine(directory, $"ca-bundle-{identifier}.pem");

            certificatePem = certificatePem.Trim();

            File.WriteAllText(certificatePath, certificatePem + "\n");

            var bundle = new StringBuilder();

            AppendSystemRoots(bundle);
            bundle.Append(certificatePem).Append('\n');

            File.WriteAllText(bundlePath, bundle.ToString());

            return new ExportedCertificateAuthority(certificatePath, bundlePath);
        }

        private static void AppendSystemRoots(StringBuilder bundle)
        {
            var seen = new HashSet<string>();

            foreach (var location in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser }) {
                try {
                    using var store = new X509Store(StoreName.Root, location);

                    store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

                    foreach (var certificate in store.Certificates) {
                        using (certificate) {
                            if (seen.Add(certificate.Thumbprint)) {
                                bundle.Append(certificate.ExportCertificatePem()).Append('\n');
                            }
                        }
                    }
                }
                catch (CryptographicException) {
                    // A store that cannot be opened contributes nothing
                }
            }
        }

        public void Dispose()
        {
            TryDelete(CertificatePath);
            TryDelete(BundlePath);
        }

        internal static void TryDelete(string path)
        {
            try {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Nothing more to do when the file is locked or already gone
            }
        }
    }
}
