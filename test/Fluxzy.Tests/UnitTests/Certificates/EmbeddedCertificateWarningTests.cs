// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.IO;
using Fluxzy.Certificates;
using Fluxzy.Core;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Certificates
{
    public class EmbeddedCertificateWarningTests : ProduceDeletableItem
    {
        private static readonly DictionaryEnvironmentProvider EmptyEnvironment = new(new Dictionary<string, string>());

        private string CreatePkcs12()
        {
            var path = GetRegisteredRandomFile();

            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllBytes(path, new CertificateBuilder(new CertificateBuilderOptions("Test root")).CreateSelfSigned());

            return path;
        }

        private static FluxzySecurity CreateEmbedded()
        {
            return new FluxzySecurity("Drop/does-not-exist/rootca.pfx", EmptyEnvironment);
        }

        [Fact]
        public void Source_Embedded_When_Nothing_Configured()
        {
            Assert.True(CreateEmbedded().IsEmbedded);
        }

        [Fact]
        public void Source_NotEmbedded_When_File_Exists()
        {
            var security = new FluxzySecurity(CreatePkcs12(), EmptyEnvironment);

            Assert.False(security.IsEmbedded);
            Assert.StartsWith("CN=Test root", security.BuiltinCertificate.Subject);
        }

        [Fact]
        public void Source_NotEmbedded_When_Environment_Variable_Set()
        {
            var environment = new DictionaryEnvironmentProvider(new() {
                ["FLUXZY_ROOT_CERTIFICATE"] = CreatePkcs12()
            });

            var security = new FluxzySecurity("Drop/does-not-exist/rootca.pfx", environment);

            Assert.False(security.IsEmbedded);
        }

        [Fact]
        public void Warn_When_Embedded_And_Decrypting()
        {
            Assert.True(EmbeddedCertificateWarning.ShouldWarn(
                FluxzySetting.CreateDefault(), CreateEmbedded(), EmptyEnvironment));
        }

        [Fact]
        public void NoWarn_When_Default_Is_Not_Embedded()
        {
            var security = new FluxzySecurity(CreatePkcs12(), EmptyEnvironment);

            Assert.False(EmbeddedCertificateWarning.ShouldWarn(
                FluxzySetting.CreateDefault(), security, EmptyEnvironment));
        }

        [Fact]
        public void NoWarn_When_Custom_Certificate()
        {
            var setting = FluxzySetting.CreateDefault()
                                       .SetCaCertificate(Certificate.LoadFromPkcs12(CreatePkcs12()));

            Assert.False(EmbeddedCertificateWarning.ShouldWarn(setting, CreateEmbedded(), EmptyEnvironment));
        }

        [Fact]
        public void NoWarn_When_Decryption_Skipped()
        {
            var global = FluxzySetting.CreateDefault().SetSkipGlobalSslDecryption(true);
            var byRule = FluxzySetting.CreateDefault();

            byRule.AddAlterationRules(new SkipSslTunnelingAction(), AnyFilter.Default);

            Assert.False(EmbeddedCertificateWarning.ShouldWarn(global, CreateEmbedded(), EmptyEnvironment));
            Assert.False(EmbeddedCertificateWarning.ShouldWarn(byRule, CreateEmbedded(), EmptyEnvironment));
        }

        [Fact]
        public void NoWarn_When_Opted_Out()
        {
            var environment = new DictionaryEnvironmentProvider(new() {
                [EmbeddedCertificateWarning.DisableVariable] = "1"
            });

            Assert.False(EmbeddedCertificateWarning.ShouldWarn(
                FluxzySetting.CreateDefault(), CreateEmbedded(), environment));
        }
    }
}
