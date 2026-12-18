// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Fluxzy.Certificates;
using Fluxzy.Core;
using Fluxzy.Misc.IpUtils;
using Fluxzy.Tests._Files;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Certificates
{
    public class CertificateTests : ProduceDeletableItem
    {
        [Fact]
        public void IsCa()
        {
            Assert.True(FluxzySecurityParams.Current.BuiltinCertificate.IsCa());
        }

        [Fact]
        public void EmbeddedRoot_BasicConstraints_IsCritical()
        {
            using var certificate = new X509Certificate2(FileStore.Fluxzy, "youshallnotpass");

            AssertCriticalCaBasicConstraints(certificate);
        }

        [Fact]
        public void EmbeddedRoot_KeepsIdentity_OfPreviouslyTrustedRoot()
        {
            using var certificate = new X509Certificate2(FileStore.Fluxzy, "youshallnotpass");

            var subjectKeyIdentifier = certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single();

            Assert.True(certificate.HasPrivateKey);
            Assert.Equal("4271811306425A0CE0B592076817A469C74DB2BC", subjectKeyIdentifier.SubjectKeyIdentifier);
            Assert.Equal("CN=fluxzy.io ROOT CA, E=dev@fluxzy.io, O=fluxzy.io, L=Paris, C=FR", certificate.Subject);
        }

        [Theory]
        [InlineData(CertificateKeyAlgorithm.Rsa)]
        [InlineData(CertificateKeyAlgorithm.EcdsaP256)]
        public void CreatedRoot_BasicConstraints_IsCritical(CertificateKeyAlgorithm algorithm)
        {
            var options = new CertificateBuilderOptions("Test root") { KeyAlgorithm = algorithm };

            using var certificate = new X509Certificate2(new CertificateBuilder(options).CreateSelfSigned());

            AssertCriticalCaBasicConstraints(certificate);
        }

        private static void AssertCriticalCaBasicConstraints(X509Certificate2 certificate)
        {
            var basicConstraints = certificate.Extensions.OfType<X509BasicConstraintsExtension>().Single();

            Assert.True(basicConstraints.CertificateAuthority);
            Assert.True(basicConstraints.Critical);
        }

        [Fact]
        public void LoadFromUserStoreBySerialNumber()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            var cert = Certificate.LoadFromUserStoreBySerialNumber(CertificateContext.SerialNumber);

            Assert.NotNull(cert);
            Assert.NotNull(cert.GetX509Certificate());
        }

        [Fact]
        public void LoadFromUserStoreBySerialNumber_Fail()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            Assert.Throws<FluxzyException>(() => {
                Certificate.LoadFromUserStoreBySerialNumber("invalid_sn").GetX509Certificate();
            });
        }

        [Fact]
        public void LoadFromUserStoreByThumbprint()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            var cert = Certificate.LoadFromUserStoreByThumbprint(CertificateContext.ThumbPrint);

            Assert.NotNull(cert);
            Assert.NotNull(cert.GetX509Certificate());
        }

        [Fact]
        public void LoadFromUserStoreByThumbprint_Fail()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            Assert.Throws<FluxzyException>(() => {
                Certificate.LoadFromUserStoreByThumbprint("invalid_thumb_print").GetX509Certificate();
            });
        }

        [Fact]
        public void LoadFromPkcs12()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
                return;
            }

            var cert = Certificate.LoadFromPkcs12("_Files/Certificates/client-cert.pifix", CertificateContext.DefaultPassword);

            Assert.NotNull(cert);
            Assert.NotNull(cert.GetX509Certificate());
        }

        [Fact]
        public void ExportToPem()
        {
            var certificate = new X509Certificate2(
                StorageContext.client_cert,
                CertificateContext.DefaultPassword
            );

            var fileName = GetRegisteredRandomFile();

            certificate.ExportToPem(fileName);

            Assert.True(File.Exists(fileName));
        }

        [Fact]
        public void Validate_SetDefaultCertificateForUser()
        {
            if (File.Exists("Drop/Validate_SetDefaultCertificateForUser/path.pfx")) {
                File.Delete("Drop/Validate_SetDefaultCertificateForUser/path.pfx");
            }

            var fakeBytes = new byte[5];

            var environmentProvider = new DictionaryEnvironmentProvider(new() {
                ["fake_dir"] = nameof(Validate_SetDefaultCertificateForUser)
            });
            
            FluxzySecurity.SetDefaultCertificateForUser(fakeBytes, environmentProvider, "Drop/%fake_dir%/path.pfx");

            Assert.True(File.Exists("Drop/Validate_SetDefaultCertificateForUser/path.pfx"));
        }
    }
}
