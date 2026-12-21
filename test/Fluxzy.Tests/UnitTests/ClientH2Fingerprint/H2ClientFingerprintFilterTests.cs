// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using Fluxzy.Clients.H2;
using Fluxzy.Core;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientH2Fingerprint
{
    /// <summary>
    ///     The filter on the HTTP/2 fingerprint of the client, on a live exchange, and the
    ///     warning about a filter that can select nothing.
    /// </summary>
    public class H2ClientFingerprintFilterTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        private static readonly Authority Authority = new("example.com", 443, true);

        private static ExchangeContext Context(string? fingerprint)
        {
            return new ExchangeContext(Authority, new VariableContext(), null, null!) {
                ClientH2Fingerprint = fingerprint == null
                    ? null
                    : H2Fingerprint.Parse(fingerprint, new H2StreamPriority(256, 0, true))
            };
        }

        [Theory]
        [InlineData(Chromium, StringSelectorOperation.Exact, true)]
        [InlineData(Firefox, StringSelectorOperation.Exact, false)]
        [InlineData("|m,a,s,p", StringSelectorOperation.EndsWith, true)]
        [InlineData("1:65536;2:0;", StringSelectorOperation.StartsWith, true)]
        [InlineData("|12517377|", StringSelectorOperation.Contains, false)]
        public void The_Filter_Matches_The_Text_Of_The_Fingerprint(
            string pattern, StringSelectorOperation operation, bool expected)
        {
            var filter = new H2ClientFingerprintFilter(pattern, operation);

            Assert.Equal(expected, filter.Apply(Context(Chromium), Authority, null, null));
        }

        [Fact]
        public void An_Exchange_Without_Fingerprint_Is_Never_Selected()
        {
            Assert.False(new H2ClientFingerprintFilter(".*", StringSelectorOperation.Regex)
                .Apply(Context(null), Authority, null, null));

            Assert.False(new H2ClientFingerprintFilter(string.Empty, StringSelectorOperation.Contains)
                .Apply(Context(null), Authority, null, null));
        }

        [Fact]
        public void A_Named_Group_Captures_The_Fingerprint_Into_A_Variable()
        {
            var context = Context(Firefox);
            var filter = new H2ClientFingerprintFilter(@"\|(?<order>[mpas,]+)$", StringSelectorOperation.Regex);

            Assert.True(filter.Apply(context, Authority, null, null));
            Assert.Equal("m,p,a,s", context.VariableContext.EvaluateVariable("${user.order}", null));
        }

        [Fact]
        public void The_Filter_Declares_That_It_Reads_The_Fingerprint()
        {
            var rule = new Rule(new ApplyCommentAction("selected"), new H2ClientFingerprintFilter(Chromium));

            Assert.True(new PartitionedRules(new[] { rule }).ReadsClientH2Fingerprint);

            var combined = new Rule(
                new ApplyCommentAction("selected"),
                new FilterCollection(AnyFilter.Default, new H2ClientFingerprintFilter(Chromium)));

            Assert.True(new PartitionedRules(new[] { combined }).ReadsClientH2Fingerprint);
        }

        private static List<string> Warnings(Filter filter)
        {
            var setting = FluxzySetting.CreateDefault();

            setting.AddAlterationRules(new ApplyCommentAction("selected"), filter);

            return AggregateFluxzySettingAnalyzer.Instance.Validate(setting)
                                                 .Where(r => r.Level == ValidationRuleLevel.Warning)
                                                 .Select(r => r.Message)
                                                 .ToList();
        }

        [Theory]
        [InlineData(Chromium, StringSelectorOperation.Exact)]
        [InlineData(Firefox, StringSelectorOperation.Exact)]
        [InlineData("3:100;4:65536;2:0|1048510465|0|m,s,a,p", StringSelectorOperation.Exact)]
        [InlineData("|0|3:0:0:201,5:0:0:101|m,p,a,s", StringSelectorOperation.Exact)]
        // Anything but an exact match is a part of a fingerprint.
        [InlineData("|m,a,s,p", StringSelectorOperation.EndsWith)]
        [InlineData("chrome", StringSelectorOperation.Contains)]
        [InlineData("(?<h2>.+)", StringSelectorOperation.Regex)]
        // A variable is known when the filter runs.
        [InlineData("${user.h2}", StringSelectorOperation.Exact)]
        public void A_Pattern_That_Can_Select_Is_Not_Reported(string pattern, StringSelectorOperation operation)
        {
            Assert.Empty(Warnings(new H2ClientFingerprintFilter(pattern, operation)));
        }

        [Theory]
        [InlineData("chrome")]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862")]
        [InlineData("1:65536;2:0;4:6291456;6:262144|15663105|0")]
        [InlineData("1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s")]
        // A fingerprint, but not as fluxzy writes it: the settings are separated with a semicolon.
        [InlineData("1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        public void An_Exact_Pattern_That_Is_Not_A_Fingerprint_Is_Reported(string pattern)
        {
            var warning = Assert.Single(Warnings(new H2ClientFingerprintFilter(pattern)));

            Assert.Contains($"`{pattern}` is not an HTTP/2 fingerprint", warning);
            Assert.Contains(nameof(H2ClientFingerprintFilter), warning);
        }

        [Fact]
        public void The_Warning_Is_Found_In_A_Combination_Of_Filters()
        {
            var filter = new FilterCollection(AnyFilter.Default, new H2ClientFingerprintFilter("chrome"));

            Assert.Contains("`chrome`", Assert.Single(Warnings(filter)));
        }
    }
}
