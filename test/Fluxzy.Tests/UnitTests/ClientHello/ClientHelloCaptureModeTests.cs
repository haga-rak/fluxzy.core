// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class ClientHelloCaptureModeTests
    {
        private const ClientHelloCaptureMode None = ClientHelloCaptureMode.None;
        private const ClientHelloCaptureMode InHandshake = ClientHelloCaptureMode.InHandshake;
        private const ClientHelloCaptureMode BeforeAuthorityRules = ClientHelloCaptureMode.BeforeAuthorityRules;

        private static Rule Plain()
        {
            return new Rule(new AddRequestHeaderAction("x-test", "1"), AnyFilter.Default);
        }

        private static Rule WithAction(ClientHelloCaptureMode capture)
        {
            return new Rule(new ClientHelloProbeAction(capture), AnyFilter.Default);
        }

        private static Rule WithFilter(Filter filter)
        {
            return new Rule(new AddRequestHeaderAction("x-test", "1"), filter);
        }

        // ----- Rules -----

        [Fact]
        public void No_Rule_Needs_Nothing()
        {
            Assert.Equal(None, new PartitionedRules(System.Array.Empty<Rule>()).ClientHelloCapture);
        }

        [Fact]
        public void Rules_That_Do_Not_Read_The_Fingerprint_Need_Nothing()
        {
            Assert.Equal(None, new PartitionedRules(new[] { Plain(), Plain() }).ClientHelloCapture);
        }

        // ----- Filters that read the fingerprint: the need follows the action of the rule -----

        public static TheoryData<string> FingerprintFilters => new() { "fingerprint", "name" };

        private static Filter FingerprintFilter(string kind)
        {
            return kind == "fingerprint"
                ? new TlsClientFingerprintFilter("t13d1516h2_8daaf6152771_02713d6af862")
                : new TlsClientNameFilter("Chrome");
        }

        [Theory]
        [MemberData(nameof(FingerprintFilters))]
        public void Fingerprint_Filter_With_An_Action_On_The_Request_Needs_The_Handshake_Only(string kind)
        {
            var rules = new[] { Plain(), new Rule(new AddRequestHeaderAction("x-test", "1"), FingerprintFilter(kind)) };

            Assert.Equal(InHandshake, new PartitionedRules(rules).ClientHelloCapture);
        }

        [Theory]
        [MemberData(nameof(FingerprintFilters))]
        public void Fingerprint_Filter_With_An_Action_On_The_Response_Needs_The_Handshake_Only(string kind)
        {
            var rules = new[] { new Rule(new AddResponseHeaderAction("x-test", "1"), FingerprintFilter(kind)) };

            Assert.Equal(InHandshake, new PartitionedRules(rules).ClientHelloCapture);
        }

        [Theory]
        [MemberData(nameof(FingerprintFilters))]
        public void Fingerprint_Filter_With_An_Action_On_The_Authority_Needs_It_Before(string kind)
        {
            // Whether the tunnel is decrypted is decided before any handshake.
            var rules = new[] { Plain(), new Rule(new SkipSslTunnelingAction(), FingerprintFilter(kind)) };

            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(rules).ClientHelloCapture);
        }

        [Theory]
        [MemberData(nameof(FingerprintFilters))]
        public void Fingerprint_Filter_With_An_Action_That_Runs_At_Every_Scope_Needs_It_Before(string kind)
        {
            var rules = new[] { new Rule(new BreakPointAction(), FingerprintFilter(kind)) };

            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(rules).ClientHelloCapture);
        }

        [Theory]
        [MemberData(nameof(FingerprintFilters))]
        public void Fingerprint_Filter_Inside_A_Collection_Follows_The_Action_Too(string kind)
        {
            Filter Collection()
            {
                return new FilterCollection(new HostFilter("example.org"), FingerprintFilter(kind));
            }

            var onRequest = new[] { new Rule(new AddRequestHeaderAction("x-test", "1"), Collection()) };
            var onAuthority = new[] { new Rule(new SkipSslTunnelingAction(), Collection()) };

            Assert.Equal(InHandshake, new PartitionedRules(onRequest).ClientHelloCapture);
            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(onAuthority).ClientHelloCapture);
        }

        [Fact]
        public void An_Action_On_The_Authority_Without_Fingerprint_Filter_Needs_Nothing()
        {
            var rules = new[] {
                new Rule(new SkipSslTunnelingAction(), new HostFilter("example.org")),
                new Rule(new AddRequestHeaderAction("x-test", "1"), new TlsClientNameFilter("Chrome"))
            };

            // The fingerprint filter is on another rule, that runs on the request.
            Assert.Equal(InHandshake, new PartitionedRules(rules).ClientHelloCapture);
        }

        // The enum is internal: the theories take its value as an integer.

        [Theory]
        [InlineData((int) None)]
        [InlineData((int) InHandshake)]
        [InlineData((int) BeforeAuthorityRules)]
        public void Action_Declares_Its_Need(int value)
        {
            var capture = (ClientHelloCaptureMode) value;

            Assert.Equal(capture, new PartitionedRules(new[] { Plain(), WithAction(capture) }).ClientHelloCapture);
        }

        [Theory]
        [InlineData((int) None)]
        [InlineData((int) InHandshake)]
        [InlineData((int) BeforeAuthorityRules)]
        public void Filter_Declares_Its_Need(int value)
        {
            var capture = (ClientHelloCaptureMode) value;
            var rules = new[] { Plain(), WithFilter(new ClientHelloProbeFilter(capture)) };

            Assert.Equal(capture, new PartitionedRules(rules).ClientHelloCapture);
        }

        [Fact]
        public void Filter_Nested_In_Collections_Declares_Its_Need()
        {
            var nested = new FilterCollection(
                new HostFilter("example.com"),
                new FilterCollection(new HostFilter("example.org"), new ClientHelloProbeFilter(InHandshake)));

            Assert.Equal(InHandshake, new PartitionedRules(new[] { WithFilter(nested) }).ClientHelloCapture);
        }

        [Fact]
        public void Earliest_Need_Wins_Whatever_The_Order_Of_The_Rules()
        {
            var rules = new[] { WithAction(InHandshake), WithFilter(new ClientHelloProbeFilter(BeforeAuthorityRules)), Plain() };

            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(rules).ClientHelloCapture);
            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(rules.Reverse().ToArray()).ClientHelloCapture);
        }

        [Fact]
        public void Need_Of_The_Filter_And_Of_The_Action_Of_A_Rule_Are_Combined()
        {
            var rule = new Rule(new ClientHelloProbeAction(InHandshake), new ClientHelloProbeFilter(BeforeAuthorityRules));

            Assert.Equal(BeforeAuthorityRules, new PartitionedRules(new[] { rule }).ClientHelloCapture);
        }

        // ----- Runtime setting -----

        [Fact]
        public void Runtime_Setting_Needs_Nothing_Before_It_Is_Initialized()
        {
            Assert.Equal(None, ProxyRuntimeSetting.CreateDefault.ClientHelloCapture);
        }

        [Fact]
        public void Runtime_Setting_Follows_The_Rules_When_They_Are_Updated()
        {
            var runtimeSetting = ProxyRuntimeSetting.CreateDefault;

            runtimeSetting.Init();
            Assert.Equal(None, runtimeSetting.ClientHelloCapture);

            runtimeSetting.UpdateRules(new[] { WithAction(InHandshake) });
            Assert.Equal(InHandshake, runtimeSetting.ClientHelloCapture);

            runtimeSetting.UpdateRules(new[] { WithAction(InHandshake), WithAction(BeforeAuthorityRules) });
            Assert.Equal(BeforeAuthorityRules, runtimeSetting.ClientHelloCapture);

            runtimeSetting.UpdateRules(new[] { Plain() });
            Assert.Equal(None, runtimeSetting.ClientHelloCapture);
        }

        [Fact]
        public void Runtime_Setting_Reads_The_Rules_Of_The_Startup_Setting()
        {
            var runtimeSetting = ProxyRuntimeSetting.CreateDefault;

            runtimeSetting.StartupSetting.AddAlterationRules(WithAction(InHandshake));
            runtimeSetting.Init();

            Assert.Equal(InHandshake, runtimeSetting.ClientHelloCapture);
        }

        // ----- Exchange context builder -----

        private static readonly Authority SampleAuthority = new("example.com", 443, true);

        private static TlsClientHelloFingerprint SampleFingerprint()
        {
            return TlsClientHelloFingerprintTests.Create(ClientHelloBytes.Hello(ClientHelloBytes.Alpn("h2")));
        }

        private static (ExchangeContextBuilder Builder, ClientHelloProbeAction AuthorityProbe) BuilderWithRules(
            params Rule[] rules)
        {
            var runtimeSetting = ProxyRuntimeSetting.CreateDefault;
            var probe = new ClientHelloProbeAction(BeforeAuthorityRules, FilterScope.OnAuthorityReceived);

            runtimeSetting.StartupSetting.AddAlterationRules(rules);
            runtimeSetting.StartupSetting.AddAlterationRulesForAny(probe);
            runtimeSetting.Init();

            return (new ExchangeContextBuilder(runtimeSetting), probe);
        }

        [Fact]
        public async Task Context_Without_Connection_State_Has_No_Fingerprint()
        {
            var (builder, probe) = BuilderWithRules();

            var context = await builder.Create(SampleAuthority, true);

            Assert.Null(context.ClientHello);
            Assert.Null(context.RemoteHostIp);
            Assert.Equal(new TlsClientHelloFingerprint?[] { null }, probe.Seen);
        }

        [Fact]
        public async Task Authority_Rules_See_The_Fingerprint_Of_The_Connection()
        {
            var (builder, probe) = BuilderWithRules();
            var fingerprint = SampleFingerprint();

            var context = await builder.Create(SampleAuthority, true, new DownstreamConnectionState { ClientHello = fingerprint });

            Assert.Same(fingerprint, context.ClientHello);
            Assert.Same(fingerprint, Assert.Single(probe.Seen));
            Assert.True(context.Secure);
        }

        [Fact]
        public async Task Authority_Filter_Matches_On_The_Fingerprint_Of_The_Connection()
        {
            var filter = new ClientHelloProbeFilter(BeforeAuthorityRules);
            var (builder, _) = BuilderWithRules(new Rule(new SkipSslTunnelingAction(), filter));

            var without = await builder.Create(SampleAuthority, true, new DownstreamConnectionState());
            var with = await builder.Create(SampleAuthority, true, new DownstreamConnectionState { ClientHello = SampleFingerprint() });

            Assert.False(without.BlindMode);
            Assert.True(with.BlindMode);
        }

        [Fact]
        public async Task Pinned_Ip_Applies_Unless_A_Rule_Forces_Another_One()
        {
            var pinned = IPAddress.Parse("203.0.113.7");
            var forced = IPAddress.Parse("198.51.100.9");

            var (plainBuilder, _) = BuilderWithRules();
            var (forcingBuilder, _) = BuilderWithRules(new Rule(new SpoofDnsAction { RemoteHostIp = forced.ToString() }, AnyFilter.Default));

            var state = new DownstreamConnectionState { PinnedIp = pinned };

            Assert.Equal(pinned, (await plainBuilder.Create(SampleAuthority, true, state)).RemoteHostIp);
            Assert.Equal(forced, (await forcingBuilder.Create(SampleAuthority, true, state)).RemoteHostIp);
        }

        [Fact]
        public async Task Bound_Builder_Gives_The_State_To_Every_Context_And_Follows_Its_Changes()
        {
            var (builder, probe) = BuilderWithRules();
            var state = new DownstreamConnectionState();
            IExchangeContextBuilder bound = new ConnectionBoundExchangeContextBuilder(builder, state);

            var before = await bound.Create(SampleAuthority, true);

            state.ClientHello = SampleFingerprint();

            var first = await bound.Create(SampleAuthority, true);
            var second = await bound.Create(new Authority("example.org", 443, true), true);

            Assert.Null(before.ClientHello);
            Assert.Same(state.ClientHello, first.ClientHello);
            Assert.Same(state.ClientHello, second.ClientHello);
            Assert.Equal(3, probe.Seen.Count);
        }

        [Fact]
        public async Task Builder_Unaware_Of_Connection_State_Still_Receives_It()
        {
            // A builder that only implements the two-argument method, as test doubles do.
            IExchangeContextBuilder builder = new Fluxzy.Tests._Fixtures.TestExchangeContextBuilder();
            var fingerprint = SampleFingerprint();
            var pinned = IPAddress.Parse("203.0.113.7");

            var context = await builder.Create(SampleAuthority, true,
                new DownstreamConnectionState { ClientHello = fingerprint, PinnedIp = pinned });

            Assert.Same(fingerprint, context.ClientHello);
            Assert.Equal(pinned, context.RemoteHostIp);
        }
    }
}
