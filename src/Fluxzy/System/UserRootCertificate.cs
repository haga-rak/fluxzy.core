// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using Fluxzy.Certificates;
using Fluxzy.Core;

namespace Fluxzy.Cli
{
    internal static class UserRootCertificate
    {
        private static readonly string[] Commands = { "start", "run", "cert", "certificate" };

        public static bool AppliesTo(string[] args)
        {
            return args.Length > 0 && Commands.Contains(args[0]) && !args.Contains("--cert-file");
        }

        public static string? EnsureCreated(
            EnvironmentProvider environmentProvider, string certificatePath, string machineName)
        {
            if (environmentProvider.GetEnvironmentVariable("FLUXZY_ROOT_CERTIFICATE") != null) {
                return null;
            }

            var fullPath = Path.GetFullPath(environmentProvider.ExpandEnvironmentVariables(certificatePath));

            if (File.Exists(fullPath)) {
                return null;
            }

            var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";

            try {
                var directory = Path.GetDirectoryName(fullPath)!;

                if (OperatingSystem.IsWindows()) {
                    Directory.CreateDirectory(directory);
                }
                else {
                    Directory.CreateDirectory(directory,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                }

                var commonName = $"Fluxzy Root CA - {machineName.Replace(",", string.Empty)}";

                if (commonName.Length > 64) {
                    commonName = commonName.Substring(0, 64);
                }

                var content = new CertificateBuilder(
                    new CertificateBuilderOptions(commonName) {
                        Organization = "Fluxzy"
                    }).CreateSelfSigned();

                var options = new FileStreamOptions {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write
                };

                if (!OperatingSystem.IsWindows()) {
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                }

                using (var stream = new FileStream(tempPath, options)) {
                    stream.Write(content);
                }

                File.Move(tempPath, fullPath, false);

                return fullPath;
            }
            catch (Exception) {
                try {
                    File.Delete(tempPath);
                }
                catch (Exception) {
                }

                return null;
            }
        }
    }
}
