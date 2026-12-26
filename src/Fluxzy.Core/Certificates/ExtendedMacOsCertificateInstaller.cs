// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Fluxzy.Misc;
using Fluxzy.Utils;

namespace Fluxzy.Certificates
{
    /// <summary>
    ///    Extended certificate installer for MacOs.
    ///    <para>
    ///        The certificate is trusted for whoever runs the process, without any elevation: for the current
    ///        user by default, for the whole machine only when the process already runs as root. Asking for
    ///        elevation to write the machine-wide (admin) trust settings does not work on recent macOS versions:
    ///        trustd asks again for the right com.apple.trust-settings.admin and cannot show its dialog for a
    ///        process started as root by an administrator prompt (errAuthorizationInteractionNotAllowed, -60007).
    ///    </para>
    /// </summary>
    public static class ExtendedMacOsCertificateInstaller
    {
        private const string SecurityToolPath = "/usr/bin/security";

        private const string SystemKeychainPath = "/Library/Keychains/System.keychain";

        /// <summary>
        /// Check if certificate is installed with : security verify-cert -c
        /// </summary>
        /// <param name="certificate"></param>
        /// <param name="tryElevate">Not used, the check never needs elevation</param>
        /// <returns></returns>
        public static bool IsCertificateInstalled(X509Certificate2 certificate, bool tryElevate)
        {
            var tempFile = ExtendedPathHelper.GetTempFileName();

            try {

                certificate.ExportToPem(tempFile);

                var runResult = ProcessUtils.QuickRun("security", $"verify-cert -c \"{tempFile}\"");
                return runResult.ExitCode == 0;
            }
            finally {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }
        }

        /// <summary>
        /// Trust the certificate as a root with : security add-trusted-cert -r trustRoot r.cer.
        /// Run as a regular user, the trust is set for this user only and macOS asks for the confirmation itself
        /// (password or Touch ID). Run as root, the trust is set for the whole machine.
        /// </summary>
        /// <param name="certificate"></param>
        /// <param name="tryElevate">Not used, no elevation is requested on macOS</param>
        /// <returns>true if the certificate is trusted when the method returns</returns>
        public static bool Install(X509Certificate2 certificate, bool tryElevate)
        {
            // Avoids a needless confirmation and a duplicate in the keychain
            if (IsCertificateInstalled(certificate, false))
                return true;

            var tempFile = ExtendedPathHelper.GetTempFileName();

            try {
                certificate.ExportToPem(tempFile);

                // No timeout: the command waits for the user to answer the system confirmation dialog
                ProcessUtils.QuickRunAsync(SecurityToolPath,
                    BuildTrustArguments(tempFile, Environment.IsPrivilegedProcess)).GetAwaiter().GetResult();
            }
            finally {
                if (File.Exists(tempFile))
                    File.Delete(tempFile);
            }

            // The exit code is not reliable: the certificate may be added to the keychain without being trusted
            return IsCertificateInstalled(certificate, false);
        }

        /// <summary>
        /// Remove the certificate and its user trust settings with : security delete-certificate -Z thumbprint -t
        /// </summary>
        /// <param name="thumbPrint">SHA-1 thumbprint of the certificate</param>
        /// <returns>true if a certificate was removed</returns>
        public static bool Uninstall(string thumbPrint)
        {
            if (!IsValidThumbPrint(thumbPrint))
                return false;

            var runResult = ProcessUtils.QuickRunAsync(SecurityToolPath, BuildUninstallArguments(thumbPrint))
                                        .GetAwaiter().GetResult();

            return runResult.ExitCode == 0;
        }

        /// <summary>
        /// Arguments of security that trust the certificate as a root. Without machineWide: no -d (admin trust
        /// settings) and no -k (another keychain than the user's default), both need root.
        /// </summary>
        internal static IReadOnlyList<string> BuildTrustArguments(string certificatePath, bool machineWide)
        {
            return machineWide
                ? new[] { "add-trusted-cert", "-d", "-r", "trustRoot", "-k", SystemKeychainPath, certificatePath }
                : new[] { "add-trusted-cert", "-r", "trustRoot", certificatePath };
        }

        internal static IReadOnlyList<string> BuildUninstallArguments(string thumbPrint)
        {
            return new[] { "delete-certificate", "-Z", thumbPrint, "-t" };
        }

        internal static bool IsValidThumbPrint(string? thumbPrint)
        {
            if (string.IsNullOrEmpty(thumbPrint))
                return false;

            foreach (var c in thumbPrint) {
                if (!Uri.IsHexDigit(c))
                    return false;
            }

            return true;
        }
    }
}
