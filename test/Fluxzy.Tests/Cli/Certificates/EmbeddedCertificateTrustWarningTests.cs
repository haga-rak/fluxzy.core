// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Fluxzy.Certificates;
using Fluxzy.Cli;
using Fluxzy.Core;
using Xunit;

namespace Fluxzy.Tests.Cli.Certificates
{
    public class EmbeddedCertificateTrustWarningTests
    {
        private static readonly DictionaryEnvironmentProvider EmptyEnvironment = new(new Dictionary<string, string>());

        [Fact]
        public void Warns_When_Embedded_Certificate_Is_Trusted()
        {
            using var embedded = FluxzySecurity.LoadEmbeddedCertificate();
            var manager = new FakeAuthorityManager(_ => true);

            var message = EmbeddedCertificateTrustWarning.GetMessage(EmptyEnvironment, manager);

            Assert.NotNull(message);
            Assert.StartsWith("WARNING: the fluxzy built-in root CA is trusted on this machine", message);
            Assert.Contains($"fluxzy cert uninstall {embedded.Thumbprint}", message);
            Assert.Equal(embedded.Thumbprint, manager.CheckedThumbprint);
        }

        [Fact]
        public void Silent_When_Embedded_Certificate_Is_Not_Trusted()
        {
            Assert.Null(EmbeddedCertificateTrustWarning.GetMessage(
                EmptyEnvironment, new FakeAuthorityManager(_ => false)));
        }

        [Theory]
        [InlineData("1")]
        [InlineData("true")]
        public void Silent_When_Opted_Out(string value)
        {
            var environment = new DictionaryEnvironmentProvider(new() {
                [EmbeddedCertificateWarning.DisableVariable] = value
            });

            var manager = new FakeAuthorityManager(_ => true);

            Assert.Null(EmbeddedCertificateTrustWarning.GetMessage(environment, manager));
            Assert.Null(manager.CheckedThumbprint);
        }

        [Fact]
        public void Silent_When_Trust_Cannot_Be_Read()
        {
            Assert.Null(EmbeddedCertificateTrustWarning.GetMessage(
                EmptyEnvironment, new FakeAuthorityManager(_ => throw new InvalidOperationException())));
        }

        [Fact]
        public void Test_Run_Does_Not_Use_The_Embedded_Certificate()
        {
            using var embedded = FluxzySecurity.LoadEmbeddedCertificate();

            Assert.False(FluxzySecurityParams.Current.IsEmbedded);

            Assert.NotEqual(embedded.Thumbprint,
                FluxzySetting.CreateDefault().CaCertificate.GetX509Certificate().Thumbprint);
        }

        private class FakeAuthorityManager : CertificateAuthorityManager
        {
            private readonly Func<X509Certificate2, bool> _isInstalled;

            public FakeAuthorityManager(Func<X509Certificate2, bool> isInstalled)
            {
                _isInstalled = isInstalled;
            }

            public string? CheckedThumbprint { get; private set; }

            public override bool IsCertificateInstalled(X509Certificate2 certificate)
            {
                CheckedThumbprint = certificate.Thumbprint;

                return _isInstalled(certificate);
            }

            public override ValueTask<bool> RemoveCertificate(string thumbPrint)
            {
                throw new NotSupportedException();
            }

            public override ValueTask<bool> InstallCertificate(X509Certificate2 certificate)
            {
                throw new NotSupportedException();
            }

            public override IEnumerable<CaCertificateInfo> EnumerateRootCertificates()
            {
                throw new NotSupportedException();
            }
        }
    }
}
