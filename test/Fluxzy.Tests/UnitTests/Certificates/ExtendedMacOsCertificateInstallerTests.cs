// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Certificates;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Certificates
{
    public class ExtendedMacOsCertificateInstallerTests
    {
        [Fact]
        public void BuildTrustArguments_ForUser_TargetsNeitherAdminDomainNorSystemKeychain()
        {
            var arguments = ExtendedMacOsCertificateInstaller.BuildTrustArguments("/tmp/ca.pem", false);

            // -d and -k both need root, and root cannot write the admin trust settings behind a prompt
            Assert.Equal(new[] { "add-trusted-cert", "-r", "trustRoot", "/tmp/ca.pem" }, arguments);
        }

        [Fact]
        public void BuildTrustArguments_MachineWide_TargetsAdminDomainAndSystemKeychain()
        {
            var arguments = ExtendedMacOsCertificateInstaller.BuildTrustArguments("/tmp/ca.pem", true);

            Assert.Equal(new[] {
                "add-trusted-cert", "-d", "-r", "trustRoot", "-k", "/Library/Keychains/System.keychain",
                "/tmp/ca.pem"
            }, arguments);
        }

        [Fact]
        public void BuildUninstallArguments_DeletesByHashWithUserTrustSettings()
        {
            var arguments = ExtendedMacOsCertificateInstaller.BuildUninstallArguments("ABCDEF0123");

            Assert.Equal(new[] { "delete-certificate", "-Z", "ABCDEF0123", "-t" }, arguments);
        }

        [Theory]
        [InlineData("501A2CA50E6CCA4E8DBAB4E6CBE6E6193D36416D", true)]
        [InlineData("501a2ca50e6cca4e", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("-c", false)]
        [InlineData("Fluxzy Root CA", false)]
        public void IsValidThumbPrint(string? thumbPrint, bool expected)
        {
            Assert.Equal(expected, ExtendedMacOsCertificateInstaller.IsValidThumbPrint(thumbPrint));
        }

        [Fact]
        public void Uninstall_InvalidThumbPrint_ReturnsFalseWithoutRunningAnything()
        {
            // An option-like value must never reach the security tool
            Assert.False(ExtendedMacOsCertificateInstaller.Uninstall("-c"));
        }
    }
}
