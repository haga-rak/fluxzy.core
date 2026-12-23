// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Readers;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Fluxzy.Tests.UnitTests.Archiving;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Validators
{
    /// <summary>
    ///     The warnings about the filters on the TLS fingerprint of the client that can select
    ///     nothing, and the database such a filter names an archived exchange with.
    /// </summary>
    public class TlsClientFilterValidatorTests
    {
        private const string Ja4 = "t13d1516h2_8daaf6152771_02713d6af862";

        private const string ProbeJa4 = "t12d0203h1_0123456789ab_0123456789ab";

        private static List<string> Warnings(Filter filter, TlsClientDatabase? database = null)
        {
            var setting = FluxzySetting.CreateDefault();

            setting.AddAlterationRules(new ApplyCommentAction("selected"), filter);

            if (database != null)
                setting.SetTlsClientDatabase(database);

            return AggregateFluxzySettingAnalyzer.Instance.Validate(setting)
                                                 .Where(r => r.Level == ValidationRuleLevel.Warning)
                                                 .Where(r => r.SenderName == "TlsClientFilterValidator")
                                                 .Select(r => r.Message)
                                                 .ToList();
        }

        [Theory]
        [InlineData("Chrome", StringSelectorOperation.Exact)]
        [InlineData("chrome", StringSelectorOperation.Exact)]
        [InlineData("Chrome Windows 131", StringSelectorOperation.Exact)]
        [InlineData("Windows", StringSelectorOperation.Contains)]
        [InlineData("Fire", StringSelectorOperation.StartsWith)]
        [InlineData("^(Chrome|Edge)$", StringSelectorOperation.Regex)]
        [InlineData("(?<client>.+)", StringSelectorOperation.Regex)]
        public void A_Name_That_A_Known_Client_Has_Is_Not_Reported(string pattern, StringSelectorOperation operation)
        {
            Assert.Empty(Warnings(new TlsClientNameFilter(pattern, operation)));
        }

        [Theory]
        [InlineData("Chrmoe", StringSelectorOperation.Exact)]
        [InlineData("Chrom", StringSelectorOperation.Exact)]
        [InlineData("", StringSelectorOperation.Exact)]
        [InlineData("Netscape", StringSelectorOperation.Contains)]
        [InlineData("^Chrome [0-9]+$", StringSelectorOperation.Regex)]
        public void A_Name_That_No_Known_Client_Has_Is_Reported(string pattern, StringSelectorOperation operation)
        {
            var warning = Assert.Single(Warnings(new TlsClientNameFilter(pattern, operation)));

            Assert.Contains($"No known TLS client matches `{pattern}`", warning);
            Assert.Contains(operation.ToString(), warning);
        }

        [Fact]
        public void A_Name_Is_Looked_For_In_The_Clients_Of_The_Setting()
        {
            var probes = new TlsClientDatabase(new[] { new TlsClientEntry(ProbeJa4, "Checkout probe", "Linux") });

            Assert.Single(Warnings(new TlsClientNameFilter("Checkout probe")));
            Assert.Empty(Warnings(new TlsClientNameFilter("Checkout probe"), TlsClientDatabase.BuiltIn.With(probes)));

            Assert.Empty(Warnings(new TlsClientNameFilter("Chrome"), TlsClientDatabase.BuiltIn.With(probes)));
            Assert.Single(Warnings(new TlsClientNameFilter("Chrome"), probes));
        }

        [Fact]
        public void A_Name_Is_Found_In_A_Combination_Of_Filters()
        {
            var filter = new FilterCollection(
                new HostFilter("example.com", StringSelectorOperation.Exact),
                new FilterCollection(new TlsClientNameFilter("Chrmoe"), new TlsClientNameFilter("Firefox")) {
                    Operation = SelectorCollectionOperation.Or
                }) {
                Operation = SelectorCollectionOperation.And
            };

            Assert.Contains("`Chrmoe`", Assert.Single(Warnings(filter)));
        }

        [Theory]
        [InlineData("${env.CLIENT_NAME}", StringSelectorOperation.Exact)]
        [InlineData("([unclosed", StringSelectorOperation.Regex)]
        public void A_Name_That_Cannot_Be_Checked_Is_Not_Reported(string pattern, StringSelectorOperation operation)
        {
            Assert.Empty(Warnings(new TlsClientNameFilter(pattern, operation)));
        }

        [Theory]
        [InlineData(Ja4, StringSelectorOperation.Exact, false)]
        [InlineData("T13D1516H2_8DAAF6152771_02713D6AF862", StringSelectorOperation.Exact, false)]
        [InlineData("t13d1516h2_", StringSelectorOperation.StartsWith, false)]
        [InlineData("8daaf6152771", StringSelectorOperation.Contains, false)]
        [InlineData("(?<ja4>.+)", StringSelectorOperation.Regex, false)]
        [InlineData("${env.JA4}", StringSelectorOperation.Exact, false)]
        [InlineData(Ja4, StringSelectorOperation.Exact, true)]
        public void A_Fingerprint_That_Can_Be_The_One_Of_A_Client_Is_Not_Reported(
            string pattern, StringSelectorOperation operation, bool caseSensitive)
        {
            Assert.Empty(Warnings(new TlsClientFingerprintFilter(pattern, operation) { CaseSensitive = caseSensitive }));
        }

        [Theory]
        [InlineData("8944762a59231c1283eb83955660552e", false)]
        [InlineData("771,4865-4866,0-23-65281,29-23,0", false)]
        [InlineData("t13d1516h2_8daaf6152771", false)]
        [InlineData("", false)]
        [InlineData("T13D1516H2_8DAAF6152771_02713D6AF862", true)]
        public void An_Exact_Fingerprint_That_Is_Not_A_Ja4_Is_Reported(string pattern, bool caseSensitive)
        {
            var warning = Assert.Single(Warnings(
                new TlsClientFingerprintFilter(pattern, StringSelectorOperation.Exact) { CaseSensitive = caseSensitive }));

            Assert.Contains($"`{pattern}` is not a JA4 fingerprint", warning);
        }

        [Fact]
        public void A_Rule_Without_These_Filters_Is_Not_Reported()
        {
            Assert.Empty(Warnings(new HostFilter("example.com", StringSelectorOperation.Exact)));
            Assert.Empty(Warnings(AnyFilter.Default));
        }

        private static ExchangeInfo Archived(string ja4)
        {
            using var reader = new FluxzyArchiveReader("_Files/Archives/pink-floyd.fxzy");

            return ExchangeInfoClientJa4Tests.WithClientJa4(reader.ReadAllExchanges().First(), ja4);
        }

        private static bool Selects(Filter filter, ExchangeInfo exchange)
        {
            return filter.Apply(
                null, new Authority(exchange.KnownAuthority, exchange.KnownPort, exchange.Secure), exchange, null);
        }

        /// <summary>
        ///     An archived exchange has no context to take the database from: the filter uses the
        ///     one of the setting it was initialized with.
        /// </summary>
        [Fact]
        public void On_An_Archive_The_Name_Comes_From_The_Setting_The_Filter_Was_Initialized_With()
        {
            var setting = FluxzySetting.CreateDefault().SetTlsClientDatabase(
                new TlsClientDatabase(new[] { new TlsClientEntry(ProbeJa4, "Checkout probe") }));

            var startupContext = new StartupContext(setting, new VariableContext(), null!);

            var alone = new TlsClientNameFilter("Checkout probe");
            var combined = new FilterCollection(new TlsClientNameFilter("Checkout probe"), AnyFilter.Default) {
                Operation = SelectorCollectionOperation.And
            };

            // Not initialized: the clients shipped with fluxzy
            Assert.False(Selects(alone, Archived(ProbeJa4)));
            Assert.False(Selects(combined, Archived(ProbeJa4)));

            alone.Init(startupContext);
            combined.Init(startupContext);

            Assert.True(Selects(alone, Archived(ProbeJa4)));
            Assert.True(Selects(combined, Archived(ProbeJa4)));
            Assert.False(Selects(alone, Archived(Ja4)));

            // The setting is read when the filter runs: a database set later is the one used
            setting.SetTlsClientDatabase(TlsClientDatabase.BuiltIn);

            Assert.False(Selects(alone, Archived(ProbeJa4)));
        }
    }
}
