// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Fluxzy.Certificates;
using Fluxzy.Cli;
using Fluxzy.Core;

namespace Fluxzy.Tests
{
    /// <summary>
    ///     The root CA of the test run. It is created once per machine and user, so the tests never need
    ///     the built-in root CA, whose private key is public, to be trusted by the machine.
    /// </summary>
    internal static class TestRootCertificate
    {
        private const string EnvironmentVariableName = "FLUXZY_ROOT_CERTIFICATE";

        /// <summary>
        ///     Must be called before anything reads the default root CA. An existing FLUXZY_ROOT_CERTIFICATE
        ///     is kept as is, which lets a build agent provide a root CA it already trusts.
        /// </summary>
        public static string Setup()
        {
            var path = Environment.GetEnvironmentVariable(EnvironmentVariableName);

            if (string.IsNullOrWhiteSpace(path)) {
                path = Path.Combine(GetBaseDirectory(), ".fluxzy-tests", "rootca.pfx");

                UserRootCertificate.EnsureCreated(
                    new DictionaryEnvironmentProvider(new Dictionary<string, string>()), path,
                    $"tests - {Environment.MachineName}");

                if (!File.Exists(path)) {
                    throw new InvalidOperationException($"Unable to create the root CA of the tests at {path}");
                }

                Environment.SetEnvironmentVariable(EnvironmentVariableName, path);
            }

            return path;
        }

        /// <summary>
        ///     Makes the HTTP clients of the tests trust the certificate
        /// </summary>
        public static void Trust(X509Certificate2 certificate)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
                // CurrentUser\Root is read by .NET only and needs no privilege, the external clients
                // used by the tests (curl, grpcurl) do not validate certificates
                AddToRootStore(certificate, StoreLocation.CurrentUser);

                return;
            }

            var authorityManager = new DefaultCertificateAuthorityManager();

            if (authorityManager.IsCertificateInstalled(certificate)) {
                return;
            }

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                try {
                    // No confirmation dialog, unlike CurrentUser\Root, but needs an elevated process
                    AddToRootStore(certificate, StoreLocation.LocalMachine);

                    return;
                }
                catch (Exception) {
                    // Not elevated
                }
            }

            authorityManager.InstallCertificate(certificate);
        }

        private static void AddToRootStore(X509Certificate2 certificate, StoreLocation storeLocation)
        {
            using var publicCertificate = new X509Certificate2(certificate.Export(X509ContentType.Cert));
            using var store = new X509Store(StoreName.Root, storeLocation);

            store.Open(OpenFlags.ReadWrite);

            if (store.Certificates.Find(X509FindType.FindByThumbprint, publicCertificate.Thumbprint, false)
                     .Count == 0) {
                store.Add(publicCertificate);
            }
        }

        private static string GetBaseDirectory()
        {
            var applicationData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            return string.IsNullOrEmpty(applicationData) ? Path.GetTempPath() : applicationData;
        }
    }
}
