// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Linq;
using System.Threading.Tasks;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests.UnitTests.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Mirror
{
    public class MirrorClientFingerprintActionTests
    {
        private const string Ja3 = "771,4865-4866-4867-49195,0-23-65281-10-11-35-16-5-13-51-45-43,29-23-24,0";

        private static readonly Authority Authority = new("example.com", 443, true);

        private static ExchangeContext Context(string? capture, FluxzySetting? setting = null)
        {
            return new ExchangeContext(Authority, new VariableContext(), setting, null!) {
                ClientHello = capture == null
                    ? null
                    : ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(capture))
            };
        }

        private static ValueTask Run(Action action, ExchangeContext context)
        {
            return action.InternalAlter(context, null, null, action.ActionScope, null!);
        }

        [Fact]
        public async Task The_Exchange_Gets_The_Mirror_Of_Its_Client()
        {
            var context = Context("chrome");

            await Run(new MirrorClientFingerprintAction(), context);

            var mirror = context.AdvancedTlsSettings.ClientHelloMirror;

            Assert.NotNull(mirror);
            Assert.Same(context.ClientHello, mirror.Fingerprint);
            Assert.Same(ClientHelloMirror.For(context.ClientHello, FingerprintMirrorPolicy.BestEffort), mirror);
        }

        [Fact]
        public async Task The_Policy_Of_The_Setting_Selects_The_Mirror()
        {
            var setting = FluxzySetting.CreateLocalRandomPort()
                                       .SetFingerprintMirrorPolicy(FingerprintMirrorPolicy.Exact);

            var context = Context("curl-openssl", setting);

            await Run(new MirrorClientFingerprintAction(), context);

            var mirror = context.AdvancedTlsSettings.ClientHelloMirror!;

            Assert.Same(ClientHelloMirror.For(context.ClientHello, FingerprintMirrorPolicy.Exact), mirror);
            Assert.True(mirror.HasExtension(49));
        }

        [Fact]
        public async Task An_Exchange_Without_ClientHello_Gets_The_Mirror_That_Has_Nothing_To_Send()
        {
            var context = Context(null);

            await Run(new MirrorClientFingerprintAction(), context);

            Assert.Same(ClientHelloMirror.NoClientHello, context.AdvancedTlsSettings.ClientHelloMirror);
        }

        [Fact]
        public async Task The_Last_Rule_That_Shapes_The_ClientHello_Decides()
        {
            var setJa3 = new SetJa3FingerPrintAction(Ja3);
            var impersonate = new ImpersonateAction("Chrome_Windows_131");
            var mirror = new MirrorClientFingerprintAction();

            setJa3.Init(new StartupContext(FluxzySetting.CreateLocalRandomPort(), new VariableContext(), null!));
            impersonate.Init(new StartupContext(FluxzySetting.CreateLocalRandomPort(), new VariableContext(), null!));

            var context = Context("chrome");

            await Run(setJa3, context);
            await Run(mirror, context);

            Assert.Null(context.AdvancedTlsSettings.TlsFingerPrint);
            Assert.NotNull(context.AdvancedTlsSettings.ClientHelloMirror);

            await Run(setJa3, context);

            Assert.NotNull(context.AdvancedTlsSettings.TlsFingerPrint);
            Assert.Null(context.AdvancedTlsSettings.ClientHelloMirror);

            await Run(mirror, context);
            await Run(impersonate, context);

            Assert.NotNull(context.AdvancedTlsSettings.TlsFingerPrint);
            Assert.Null(context.AdvancedTlsSettings.ClientHelloMirror);
        }

        [Fact]
        public void The_Action_Makes_The_Proxy_Read_The_ClientHello()
        {
            var withAction = new PartitionedRules(new[] {
                new Rule(new MirrorClientFingerprintAction(), AnyFilter.Default)
            });

            var without = new PartitionedRules(new[] {
                new Rule(new AddResponseHeaderAction("x-test", "1"), AnyFilter.Default)
            });

            Assert.Equal(ClientHelloCaptureMode.InHandshake, withAction.ClientHelloCapture);
            Assert.Equal(ClientHelloCaptureMode.None, without.ClientHelloCapture);
        }

        [Fact]
        public void The_Policy_Defaults_To_BestEffort_And_Is_Kept_By_Serialization()
        {
            var setting = FluxzySetting.CreateLocalRandomPort();

            Assert.Equal(FingerprintMirrorPolicy.BestEffort, setting.FingerprintMirrorPolicy);

            setting.SetFingerprintMirrorPolicy(FingerprintMirrorPolicy.Exact);

            var json = System.Text.Json.JsonSerializer.Serialize(setting, GlobalArchiveOption.ConfigSerializerOptions);
            var restored = System.Text.Json.JsonSerializer.Deserialize<FluxzySetting>(
                json, GlobalArchiveOption.ConfigSerializerOptions)!;

            Assert.Equal(FingerprintMirrorPolicy.Exact, restored.FingerprintMirrorPolicy);
        }

        [Fact]
        public void The_Action_Is_Described_For_The_Documentation()
        {
            var example = new MirrorClientFingerprintAction().GetExamples().Single();

            Assert.IsType<MirrorClientFingerprintAction>(example.Action);
            Assert.Equal(FilterScope.RequestHeaderReceivedFromClient, example.Action.ActionScope);
        }
    }
}
