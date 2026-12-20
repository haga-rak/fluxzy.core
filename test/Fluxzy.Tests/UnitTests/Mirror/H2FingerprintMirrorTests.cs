// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Threading.Tasks;
using Fluxzy.Clients.H2;
using Fluxzy.Core;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Mirror
{
    /// <summary>
    ///     What is announced to a remote in place of the HTTP/2 fingerprint of a client, for
    ///     each policy.
    /// </summary>
    public class H2FingerprintMirrorTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";

        private static readonly Authority Authority = new("example.com", 443, true);

        private static H2FingerprintMirror Mirror(string text, FingerprintMirrorPolicy policy)
        {
            return H2FingerprintMirror.Create(
                H2Fingerprint.Parse(text, new H2StreamPriority(42), 3), policy);
        }

        [Theory]
        [InlineData(Chromium)]
        [InlineData("1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s")]
        [InlineData("3:100;4:65536;2:0|1048510465|0|m,s,a,p")]
        [InlineData("2:0;4:4194304;6:10485760;9:1;60042:7|1073741824|3:0:0:201,5:0:0:101|a,m,p,s")]
        [InlineData("2:0;5:131072|0|0|m,a,s,p")]
        public void A_Fingerprint_Fluxzy_Can_Honour_Is_Sent_As_It_Is(string text)
        {
            foreach (var policy in new[] { FingerprintMirrorPolicy.BestEffort, FingerprintMirrorPolicy.Exact }) {
                var mirror = Mirror(text, policy);

                Assert.True(mirror.IsExact);
                Assert.Same(mirror.Client, mirror.Sent);
                Assert.Empty(mirror.Changes);
                Assert.Empty(mirror.Risks);
                Assert.Equal(string.Empty, mirror.DescribeGap());
                Assert.Equal(string.Empty, mirror.DescribeRisk());
            }
        }

        [Theory]
        [InlineData("1:4096;2:1;4:65535|0|0|m,s,p,a", "1:4096;2:0;4:65535|0|0|m,s,p,a")]
        // A client that does not announce it leaves push enabled.
        [InlineData("4:16777216|16711681|0|m,p,a,s", "2:0;4:16777216|16711681|0|m,p,a,s")]
        [InlineData("1:4096;3:100|0|0|m,p,a,s", "1:4096;2:0;3:100|0|0|m,p,a,s")]
        [InlineData("1:4096|0|0|m,p,a,s", "1:4096;2:0|0|0|m,p,a,s")]
        [InlineData("|0|0|m,p,a,s", "2:0|0|0|m,p,a,s")]
        public void Best_Effort_Keeps_Push_Disabled(string client, string sent)
        {
            var mirror = Mirror(client, FingerprintMirrorPolicy.BestEffort);

            Assert.False(mirror.IsExact);
            Assert.Equal(sent, mirror.Sent.AkamaiText);
            Assert.Single(mirror.Changes);
            Assert.Empty(mirror.Risks);
            Assert.Contains(client, mirror.DescribeGap());
            Assert.Contains("SETTINGS_ENABLE_PUSH", mirror.DescribeGap());
        }

        [Fact]
        public void Best_Effort_Lowers_A_Frame_Size_Fluxzy_Does_Not_Read()
        {
            var mirror = Mirror("2:0;5:16777215;4:65535|0|0|m,s,p,a", FingerprintMirrorPolicy.BestEffort);

            Assert.Equal("2:0;5:131072;4:65535|0|0|m,s,p,a", mirror.Sent.AkamaiText);
            Assert.Contains("SETTINGS_MAX_FRAME_SIZE", Assert.Single(mirror.Changes));
        }

        [Theory]
        [InlineData("1:4096;2:1;4:65535|0|0|m,s,p,a", 1)]
        [InlineData("4:16777216|16711681|0|m,p,a,s", 1)]
        [InlineData("2:0;5:16777215|0|0|m,s,p,a", 1)]
        [InlineData("5:16777215|0|0|m,s,p,a", 2)]
        public void Exact_Sends_Everything_And_Says_What_It_Risks(string client, int risks)
        {
            var mirror = Mirror(client, FingerprintMirrorPolicy.Exact);

            Assert.True(mirror.IsExact);
            Assert.Same(mirror.Client, mirror.Sent);
            Assert.Equal(risks, mirror.Risks.Count);
            Assert.Contains(client, mirror.DescribeRisk());
            Assert.Equal(string.Empty, mirror.DescribeGap());
        }

        [Fact]
        public void What_Is_Not_A_Setting_Is_Never_Changed()
        {
            var client = H2Fingerprint.Parse(
                "1:4096;2:1|15663105|3:0:0:201,5:1:3:1|a,m,p,s", new H2StreamPriority(256, 0, true), 15);

            var sent = H2FingerprintMirror.Create(client, FingerprintMirrorPolicy.BestEffort).Sent;

            Assert.Equal("1:4096;2:0|15663105|3:0:0:201,5:1:3:1|a,m,p,s", sent.AkamaiText);
            Assert.Equal(client.HeadersPriority, sent.HeadersPriority);
            Assert.Equal(client.FirstStreamIdentifier, sent.FirstStreamIdentifier);
            Assert.Equal(client.Priorities, sent.Priorities);
        }

        [Fact]
        public void The_Mirror_Is_Made_Once_Per_Policy()
        {
            var client = H2Fingerprint.Parse("1:4096;2:1|0|0|m,s,p,a");

            Assert.Same(client.GetMirror(FingerprintMirrorPolicy.BestEffort), client.GetMirror(FingerprintMirrorPolicy.BestEffort));
            Assert.Same(client.GetMirror(FingerprintMirrorPolicy.Exact), client.GetMirror(FingerprintMirrorPolicy.Exact));
            Assert.NotSame(client.GetMirror(FingerprintMirrorPolicy.BestEffort), client.GetMirror(FingerprintMirrorPolicy.Exact));
        }

        private static ExchangeContext Context(H2Fingerprint? clientFingerprint, FluxzySetting? setting = null)
        {
            return new ExchangeContext(Authority, new VariableContext(), setting, null!) {
                ClientH2Fingerprint = clientFingerprint
            };
        }

        private static ValueTask Run(Action action, ExchangeContext context)
        {
            action.Init(new StartupContext(FluxzySetting.CreateLocalRandomPort(), new VariableContext(), null!));

            return action.InternalAlter(context, null, null, action.ActionScope, null!);
        }

        [Fact]
        public async Task The_Exchange_Announces_The_Fingerprint_Of_Its_Client()
        {
            var client = H2Fingerprint.Parse(Chromium, new H2StreamPriority(256, 0, true));
            var context = Context(client);

            await Run(new MirrorClientFingerprintAction(), context);

            Assert.Same(client, context.AdvancedTlsSettings.H2StreamSetting!.Fingerprint);
            Assert.Same(client.GetMirror(FingerprintMirrorPolicy.BestEffort), context.AdvancedTlsSettings.ClientH2Mirror);
        }

        [Fact]
        public async Task The_Policy_Of_The_Setting_Selects_What_Is_Announced()
        {
            var client = H2Fingerprint.Parse("1:4096;2:1|0|0|m,s,p,a");

            var bestEffort = Context(client);
            var exact = Context(client, FluxzySetting.CreateLocalRandomPort()
                                                     .SetFingerprintMirrorPolicy(FingerprintMirrorPolicy.Exact));

            await Run(new MirrorClientFingerprintAction(), bestEffort);
            await Run(new MirrorClientFingerprintAction(), exact);

            Assert.Equal("1:4096;2:0|0|0|m,s,p,a", bestEffort.AdvancedTlsSettings.H2StreamSetting!.Fingerprint!.AkamaiText);
            Assert.Same(client, exact.AdvancedTlsSettings.H2StreamSetting!.Fingerprint);
        }

        [Fact]
        public async Task A_Client_Without_Fingerprint_Gets_The_Connection_Of_Fluxzy()
        {
            var context = Context(null);

            await Run(new ImpersonateAction("Firefox_Windows_142"), context);

            Assert.NotNull(context.AdvancedTlsSettings.H2StreamSetting);

            await Run(new MirrorClientFingerprintAction(), context);

            // The last rule decides: what the profile asked for goes.
            Assert.Null(context.AdvancedTlsSettings.H2StreamSetting);
            Assert.Null(context.AdvancedTlsSettings.ClientH2Mirror);
        }

        [Fact]
        public async Task A_Profile_Applied_After_The_Mirror_Wins()
        {
            var context = Context(H2Fingerprint.Parse(Chromium));

            await Run(new MirrorClientFingerprintAction(), context);
            await Run(new ImpersonateAction("Firefox_Windows_142"), context);

            Assert.Equal(
                "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s",
                context.AdvancedTlsSettings.H2StreamSetting!.Fingerprint!.AkamaiText);

            Assert.Null(context.AdvancedTlsSettings.ClientH2Mirror);
        }

        [Fact]
        public void The_Action_Declares_That_It_Reads_The_Fingerprint()
        {
            Assert.IsAssignableFrom<IClientH2FingerprintConsumer>(new MirrorClientFingerprintAction());
        }
    }
}
