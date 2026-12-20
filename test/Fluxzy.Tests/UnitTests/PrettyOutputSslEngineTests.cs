// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Cli.Commands.PrettyOutput;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Xunit;
using Action = Fluxzy.Rules.Action;

namespace Fluxzy.Tests.UnitTests
{
    /// <summary>
    ///     What the panel of start --pretty says of the TLS engines of the connections to the remote.
    /// </summary>
    public class PrettyOutputSslEngineTests
    {
        private static Rule[] Rules(params Action[] actions)
        {
            return actions.Select(a => new Rule(a, AnyFilter.Default)).ToArray();
        }

        private static string Plain(string markup)
        {
            return Spectre.Console.Markup.Remove(markup);
        }

        [Fact]
        public void Without_A_Fingerprint_Every_Connection_Is_On_The_Os_Engine()
        {
            var engine = PrettyOutputRenderer.DescribeSslEngine(
                false, Rules(new AddResponseHeaderAction("x-test", "1"), new SkipRemoteCertificateValidationAction()));

            Assert.Equal("OS Default", Plain(engine));
            Assert.Equal("OS Default", Plain(PrettyOutputRenderer.DescribeSslEngine(false, Array.Empty<Rule>())));
        }

        [Fact]
        public void A_Rule_That_Gives_A_Fingerprint_Brings_BouncyCastle_For_Its_Connections()
        {
            var actions = new Action[] {
                new MirrorClientFingerprintAction(),
                new ImpersonateAction("Chrome_Windows_131"),
                new SetJa3FingerPrintAction("771,4865-4866,0-23-65281,29-23,0")
            };

            foreach (var action in actions) {
                var engine = PrettyOutputRenderer.DescribeSslEngine(
                    false, Rules(new AddResponseHeaderAction("x-test", "1"), action));

                Assert.Equal("OS Default + BouncyCastle", Plain(engine));
            }
        }

        [Fact]
        public void With_UseBouncyCastle_Every_Connection_Is_On_BouncyCastle()
        {
            Assert.Equal("BouncyCastle", Plain(PrettyOutputRenderer.DescribeSslEngine(true, Array.Empty<Rule>())));

            Assert.Equal("BouncyCastle",
                Plain(PrettyOutputRenderer.DescribeSslEngine(true, Rules(new MirrorClientFingerprintAction()))));
        }

        /// <summary>
        ///     An action that sets the fingerprint of the connection to the remote has to say so,
        ///     or the panel does not know about it.
        /// </summary>
        [Fact]
        public void Every_Action_That_Shapes_The_ClientHello_Is_Marked()
        {
            var marked = typeof(ITlsFingerprintAction).Assembly.GetTypes()
                                                      .Where(t => !t.IsAbstract
                                                                  && typeof(ITlsFingerprintAction).IsAssignableFrom(t))
                                                      .Select(t => t.Name)
                                                      .OrderBy(n => n, StringComparer.Ordinal);

            Assert.Equal(
                new[] { "ImpersonateAction", "MirrorClientFingerprintAction", "SetJa3FingerPrintAction" }, marked);
        }
    }
}
