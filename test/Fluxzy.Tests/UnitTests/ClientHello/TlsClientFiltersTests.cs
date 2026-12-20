// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Filters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    /// <summary>
    ///     The two filters on the TLS fingerprint of the client, against the fingerprints of real
    ///     captures.
    /// </summary>
    public class TlsClientFiltersTests
    {
        // What tls.peet.ws gave for the capture named "chrome".
        private const string ChromeJa4 = "t13d1517h2_8daaf6152771_cb7bf5808d99";

        private static readonly Authority Authority = new("example.com", 443, true);

        private static ExchangeContext Context(string? capture, FluxzySetting? setting = null)
        {
            return new ExchangeContext(Authority, new VariableContext(), setting, null!) {
                ClientHello = capture == null
                    ? null
                    : ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(capture))
            };
        }

        private static bool Apply(Filter filter, ExchangeContext? context)
        {
            return filter.Apply(context, Authority, null, null);
        }

        // ----- TlsClientFingerprintFilter -----

        [Fact]
        public void Fingerprint_Filter_Selects_The_Exact_Ja4_By_Default()
        {
            var filter = new TlsClientFingerprintFilter(ChromeJa4);

            Assert.Equal(StringSelectorOperation.Exact, filter.Operation);
            Assert.True(Apply(filter, Context("chrome")));
            Assert.False(Apply(filter, Context("firefox")));
            Assert.False(Apply(new TlsClientFingerprintFilter(ChromeJa4[..^1]), Context("chrome")));
        }

        [Fact]
        public void Fingerprint_Filter_Does_Not_Depend_On_The_Case_Of_The_Pattern()
        {
            Assert.True(Apply(new TlsClientFingerprintFilter(ChromeJa4.ToUpperInvariant()), Context("chrome")));
        }

        [Theory]
        [InlineData("t13d1517h2_", StringSelectorOperation.StartsWith, true, true)]
        [InlineData("_8daaf6152771_", StringSelectorOperation.Contains, true, true)]
        [InlineData("_cb7bf5808d99", StringSelectorOperation.EndsWith, true, false)]
        [InlineData("^t13d\\d{4}h2_", StringSelectorOperation.Regex, true, true)]
        [InlineData("^t12", StringSelectorOperation.Regex, false, false)]
        public void Fingerprint_Filter_Matches_A_Section_Of_The_Ja4(
            string pattern, StringSelectorOperation operation, bool chrome, bool firefox)
        {
            // Chrome and Firefox offer the same ciphers here: the first two sections are equal.
            var filter = new TlsClientFingerprintFilter(pattern, operation);

            Assert.Equal(chrome, Apply(filter, Context("chrome")));
            Assert.Equal(firefox, Apply(filter, Context("firefox")));
        }

        [Fact]
        public void Fingerprint_Filter_Captures_The_Ja4_Into_A_Variable()
        {
            var filter = new TlsClientFingerprintFilter("(?<ja4>.+)", StringSelectorOperation.Regex);
            var context = Context("chrome");

            Assert.True(Apply(filter, context));
            Assert.True(context.VariableContext.TryGet("user.ja4", out var value));
            Assert.Equal(ChromeJa4, value);
        }

        [Fact]
        public void Fingerprint_Filter_Never_Selects_An_Exchange_Without_Fingerprint()
        {
            var any = new TlsClientFingerprintFilter(".*", StringSelectorOperation.Regex);

            Assert.False(Apply(any, Context(null)));
            Assert.False(Apply(any, null));
            Assert.False(Apply(new TlsClientFingerprintFilter(), Context(null)));
        }

        [Fact]
        public void Fingerprint_Filter_Can_Be_Inverted()
        {
            var filter = new TlsClientFingerprintFilter(ChromeJa4) { Inverted = true };

            Assert.False(Apply(filter, Context("chrome")));
            Assert.True(Apply(filter, Context("firefox")));
            Assert.True(Apply(filter, Context(null)));
        }

        // ----- TlsClientNameFilter -----

        [Theory]
        [InlineData("chrome", "Chrome", true)]
        [InlineData("chrome", "chrome", true)]
        [InlineData("chrome", "Firefox", false)]
        [InlineData("chrome", "Chrom", false)]
        [InlineData("firefox", "Firefox", true)]
        [InlineData("curl-openssl", "curl", true)]
        [InlineData("python-ssl", "Python", true)]
        [InlineData("python-ssl", "OpenSSL", true)]
        [InlineData("openssl-s-client", "Python", true)]
        [InlineData("curl-tls12-http11", "curl", false)]
        public void Name_Filter_Selects_On_The_Name_Given_By_The_Database(string capture, string name, bool selected)
        {
            var filter = new TlsClientNameFilter(name);

            Assert.Equal(StringSelectorOperation.Exact, filter.Operation);
            Assert.Equal(selected, Apply(filter, Context(capture, new FluxzySetting())));
        }

        [Theory]
        [InlineData("Chrome Linux 158", StringSelectorOperation.Exact, true)]
        [InlineData("Linux", StringSelectorOperation.Contains, true)]
        [InlineData("158", StringSelectorOperation.EndsWith, true)]
        [InlineData("^Chrome .* 1\\d\\d$", StringSelectorOperation.Regex, true)]
        [InlineData("Windows", StringSelectorOperation.Contains, false)]
        [InlineData("Linux", StringSelectorOperation.Exact, false)]
        public void Name_Filter_Also_Tests_The_Name_With_Platform_And_Version(
            string pattern, StringSelectorOperation operation, bool selected)
        {
            var filter = new TlsClientNameFilter(pattern, operation);

            Assert.Equal(selected, Apply(filter, Context("chrome", new FluxzySetting())));
        }

        [Fact]
        public void Name_Filter_Uses_The_Database_Of_The_Setting()
        {
            var setting = new FluxzySetting().SetTlsClientDatabase(
                TlsClientDatabase.Parse($"{ChromeJa4};My monitoring agent"));

            Assert.True(Apply(new TlsClientNameFilter("My monitoring agent"), Context("chrome", setting)));

            // The database was replaced, not completed.
            Assert.False(Apply(new TlsClientNameFilter("Chrome"), Context("chrome", setting)));
        }

        [Fact]
        public void Name_Filter_Sees_A_Completed_Database()
        {
            var setting = new FluxzySetting().SetTlsClientDatabase(
                TlsClientDatabase.BuiltIn.With(new TlsClientEntry(ChromeJa4, "My monitoring agent")));

            Assert.True(Apply(new TlsClientNameFilter("My monitoring agent"), Context("chrome", setting)));
            Assert.True(Apply(new TlsClientNameFilter("Chrome"), Context("chrome", setting)));
        }

        [Fact]
        public void Name_Filter_Follows_A_Database_Changed_While_Running()
        {
            var setting = new FluxzySetting();
            var filter = new TlsClientNameFilter("My monitoring agent");

            // The fingerprint is shared by the connections that send it, and keeps the last answer.
            var fingerprint = Context("chrome").ClientHello;

            ExchangeContext NextExchange()
            {
                return new ExchangeContext(Authority, new VariableContext(), setting, null!) {
                    ClientHello = fingerprint
                };
            }

            Assert.False(Apply(filter, NextExchange()));

            setting.SetTlsClientDatabase(TlsClientDatabase.Parse($"{ChromeJa4};My monitoring agent"));

            Assert.True(Apply(filter, NextExchange()));

            setting.SetTlsClientDatabase(TlsClientDatabase.Empty);

            Assert.False(Apply(filter, NextExchange()));
        }

        [Fact]
        public void Name_Filter_Without_Setting_Uses_The_Built_In_Database()
        {
            Assert.True(Apply(new TlsClientNameFilter("Chrome"), Context("chrome")));
        }

        [Fact]
        public void Name_Filter_Never_Selects_An_Unknown_Fingerprint_Or_An_Exchange_Without_Fingerprint()
        {
            var any = new TlsClientNameFilter(".*", StringSelectorOperation.Regex);

            Assert.True(Apply(any, Context("chrome")));
            Assert.False(Apply(any, Context("curl-tls12-http11")));
            Assert.False(Apply(any, Context(null)));
            Assert.False(Apply(any, null));
        }

        // ----- YAML -----

        [Theory]
        [InlineData("TlsClientFingerprintFilter", typeof(TlsClientFingerprintFilter))]
        [InlineData("TlsClientFingerprint", typeof(TlsClientFingerprintFilter))]
        [InlineData("TlsClientNameFilter", typeof(TlsClientNameFilter))]
        [InlineData("TlsClientName", typeof(TlsClientNameFilter))]
        public void A_Yaml_Rule_Names_The_Filter_And_Matches_Exactly_By_Default(string typeKind, System.Type type)
        {
            var yaml = $"""
                rules:
                  - filter:
                      typeKind: {typeKind}
                      pattern: Chrome
                    action:
                      typeKind: ApplyCommentAction
                      comment: seen
                """;

            var ruleSet = new RuleConfigParser().TryGetRuleSetFromYaml(yaml, out _);

            Assert.NotNull(ruleSet);

            var filter = Assert.IsAssignableFrom<StringFilter>(System.Linq.Enumerable.Single(ruleSet!.Rules).Filter);

            Assert.IsType(type, filter);
            Assert.Equal("Chrome", filter.Pattern);
            Assert.Equal(StringSelectorOperation.Exact, filter.Operation);
        }

        [Fact]
        public void A_Yaml_Rule_Can_Ask_For_Another_Operation()
        {
            var yaml = """
                rules:
                  - filter:
                      typeKind: TlsClientFingerprintFilter
                      pattern: t13d1517h2_
                      operation: startsWith
                    action:
                      typeKind: ApplyCommentAction
                      comment: seen
                """;

            var ruleSet = new RuleConfigParser().TryGetRuleSetFromYaml(yaml, out _);
            var filter = Assert.IsType<TlsClientFingerprintFilter>(System.Linq.Enumerable.Single(ruleSet!.Rules).Filter);

            Assert.Equal(StringSelectorOperation.StartsWith, filter.Operation);
            Assert.True(Apply(filter, Context("chrome")));
        }

        [Fact]
        public void Setting_Starts_With_The_Built_In_Database_And_Refuses_None()
        {
            var setting = new FluxzySetting();

            Assert.Same(TlsClientDatabase.BuiltIn, setting.TlsClientDatabase);
            Assert.Throws<System.ArgumentNullException>(() => setting.SetTlsClientDatabase(null!));
        }
    }
}
