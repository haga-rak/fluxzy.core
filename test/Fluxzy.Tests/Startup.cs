// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Misc;
using Fluxzy.Tests._Files;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

[assembly: TestFramework("Fluxzy.Tests.Startup", "Fluxzy.Tests")]

namespace Fluxzy.Tests
{
    public class Startup : XunitTestFramework
    {
        public Startup(IMessageSink messageSink)
            : base(messageSink)
        {
            // Before the "appdata" override and before anything reads the default root CA
            TestRootCertificate.Setup();

            Environment.SetEnvironmentVariable("appdata", "test-appdata");

            foreach (var fileSystemInfo in new DirectoryInfo(".").EnumerateFileSystemInfos().ToList()) {
                if (fileSystemInfo is DirectoryInfo directory && Guid.TryParse(directory.Name, out _)) {
                    directory.Delete(true);
                }

                if (fileSystemInfo is FileInfo file &&
                    (file.Name.EndsWith(".yml")
                     || file.Name.EndsWith(".yaml")
                     || file.Name.EndsWith(".temp")
                    )) {
                    file.Delete();
                }
            }

            InstallCertificate();

            DirectoryName = EmptyDirectory("static_website_dir");

            EmptyDirectory("Drop");

            ExtractDirectory(StorageContext.static_ws, DirectoryName);
            ExtractDirectory(File.ReadAllBytes("_Files/Archives/pink-floyd.fxzy"), ".artefacts/tests/pink-floyd");

            CertificateContext.InstallDefaultCertificate();

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && !ProcessUtils.IsElevationDisabled()) {
                var passwordFile = FindRepoPasswordFile();

                if (passwordFile != null) {
                    Environment.SetEnvironmentVariable("FLUXZY_SUDO_PASSWORD_FILE", passwordFile);
                }
            }
        }

        private static string? FindRepoPasswordFile()
        {
            var dir = new DirectoryInfo(Directory.GetCurrentDirectory());

            while (dir != null) {
                var candidate = Path.Combine(dir.FullName, ".password");

                if (File.Exists(candidate))
                    return candidate;

                dir = dir.Parent;
            }

            return null;
        }

        public static string DirectoryName { get; set; } = string.Empty;

        public static string DefaultMergeArchivePcapHash { get; } =
            "5cf21b2c48ae241f46ddebf30fca6de2f757df52d00d9cf939b750f0296d33b8";

        private static void ExtractDirectory(byte[] binary, string directoryName)
        {
            using var zipArchive = new ZipArchive(new MemoryStream(binary), ZipArchiveMode.Read);
            zipArchive.ExtractToDirectory(directoryName, true);
        }

        private void InstallCertificate()
        {
            TestRootCertificate.Trust(FluxzySetting.CreateDefault(IPAddress.Loopback, 4444)
                                                   .CaCertificate.GetX509Certificate());
        }

        public new void Dispose()
        {
            // Place tear down code here
            base.Dispose();
        }

        private static string EmptyDirectory(string directoryName)
        {
            if (Directory.Exists(directoryName)) {
                Directory.Delete(directoryName, true);
            }

            Directory.CreateDirectory(directoryName);

            return directoryName;
        }
    }
}
