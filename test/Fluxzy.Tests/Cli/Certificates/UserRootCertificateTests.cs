// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Cli;
using Fluxzy.Core;
using Fluxzy.Misc.IpUtils;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.Cli.Certificates
{
    public class UserRootCertificateTests : ProduceDeletableItem
    {
        private static readonly DictionaryEnvironmentProvider EmptyEnvironment = new(new Dictionary<string, string>());

        private string NewCertificatePath()
        {
            return Path.Combine(GetRegisteredRandomDirectory(), ".fluxzy", "rootca.pfx");
        }

        [Theory]
        [InlineData(true, "start")]
        [InlineData(true, "run", "--", "curl")]
        [InlineData(true, "cert", "export", "ca.pem")]
        [InlineData(true, "certificate", "default")]
        [InlineData(false)]
        [InlineData(false, "dissect", "file.fxzy")]
        [InlineData(false, "start", "--cert-file", "ca.pfx")]
        public void AppliesTo(bool expected, params string[] args)
        {
            Assert.Equal(expected, UserRootCertificate.AppliesTo(args));
        }

        [Fact]
        public void Creates_When_Absent()
        {
            var path = NewCertificatePath();

            var created = UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "box");

            Assert.Equal(Path.GetFullPath(path), created);

            var security = new FluxzySecurity(path, EmptyEnvironment);

            Assert.False(security.IsEmbedded);
            Assert.True(security.BuiltinCertificate.HasPrivateKey);
            Assert.True(security.BuiltinCertificate.IsCa());
            Assert.Contains("CN=Fluxzy Root CA - box", security.BuiltinCertificate.Subject);

            using var embedded = FluxzySecurity.LoadEmbeddedCertificate();

            Assert.NotEqual(embedded.Thumbprint, security.BuiltinCertificate.Thumbprint);
        }

        [Fact]
        public void Common_Name_Is_Sanitized_And_Capped()
        {
            var path = NewCertificatePath();

            Assert.NotNull(UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "a,b" + new string('x', 100)));

            using var certificate = new X509Certificate2(path);

            Assert.Equal(64, certificate.GetNameInfo(X509NameType.SimpleName, false).Length);
            Assert.StartsWith("Fluxzy Root CA - abx", certificate.GetNameInfo(X509NameType.SimpleName, false));
        }

        [Fact]
        public void Never_Overwrites()
        {
            var path = NewCertificatePath();

            Assert.NotNull(UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "box"));

            var before = File.ReadAllBytes(path);

            Assert.Null(UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "box"));
            Assert.Equal(before, File.ReadAllBytes(path));
        }

        [Fact]
        public void Skipped_When_Environment_Variable_Set()
        {
            var path = NewCertificatePath();

            var environment = new DictionaryEnvironmentProvider(new() {
                ["FLUXZY_ROOT_CERTIFICATE"] = "any.pfx"
            });

            Assert.Null(UserRootCertificate.EnsureCreated(environment, path, "box"));
            Assert.False(File.Exists(path));
        }

        [Fact]
        public void Restricts_Permissions_On_Unix()
        {
            if (OperatingSystem.IsWindows()) {
                return;
            }

            var path = NewCertificatePath();

            UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "box");

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(path)!));
        }

        [Fact]
        public async Task Concurrent_Calls_Yield_One_Certificate()
        {
            // Several rounds: the calls of a round do not always end close enough to each other
            for (var round = 0; round < 12; round++) {
                var path = NewCertificatePath();

                var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                    Task.Run(() => UserRootCertificate.EnsureCreated(EmptyEnvironment, path, "box"))));

                Assert.Single(results, r => r != null);
                Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));

                using var certificate = new X509Certificate2(path);

                Assert.True(certificate.HasPrivateKey);
            }
        }

        [Fact]
        public void SetDefaultCertificateForUser_Restricts_Permissions_On_Unix()
        {
            if (OperatingSystem.IsWindows()) {
                return;
            }

            var path = NewCertificatePath();

            FluxzySecurity.SetDefaultCertificateForUser(new byte[5], EmptyEnvironment, path);

            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
    }
}
