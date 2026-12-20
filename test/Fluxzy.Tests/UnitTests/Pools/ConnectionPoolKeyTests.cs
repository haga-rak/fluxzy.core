// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Linq;
using Fluxzy.Clients;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Clients.Ssl;
using Fluxzy.Clients.Ssl.Mirror;
using Fluxzy.Core;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules.Actions;
using Fluxzy.Tests.UnitTests.ClientHello;
using Org.BouncyCastle.Tls;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Pools
{
    public class ConnectionPoolKeyTests
    {
        private const string Ja3 = "771,4865-4866-4867-49195,0-23-65281-10-11-35-16-5-13-51-45-43,29-23-24,0";

        private const string OtherJa3 = "771,4865-4867-4866-49195,0-23-65281-10-11-35-16-5-13-51-45-43,29-23-24,0";

        private static readonly Authority Secure = new("example.com", 443, true);

        private static ConnectionPoolKey Key(
            Authority authority, TlsFingerPrint? fingerPrint = null, H2StreamSetting? h2Setting = null)
        {
            return new ConnectionPoolKey(authority, new AdvancedTlsSettings {
                TlsFingerPrint = fingerPrint,
                H2StreamSetting = h2Setting
            });
        }

        private static void AssertSame(ConnectionPoolKey left, ConnectionPoolKey right)
        {
            Assert.True(left.Equals(right));
            Assert.True(right.Equals(left));
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }

        private static void AssertDifferent(ConnectionPoolKey left, ConnectionPoolKey right)
        {
            Assert.False(left.Equals(right));
            Assert.False(right.Equals(left));
        }

        private static List<SignatureAndHashAlgorithm> SignatureAlgorithms(params int[] schemes)
        {
            return schemes.Select(s => SignatureAndHashAlgorithm.GetInstance(
                SignatureScheme.GetHashAlgorithm(s), SignatureScheme.GetSignatureAlgorithm(s))).ToList();
        }

        private static ConnectionPoolKey MirrorKey(ClientHelloMirror? mirror, TlsFingerPrint? fingerPrint = null)
        {
            return new ConnectionPoolKey(Secure, new AdvancedTlsSettings {
                ClientHelloMirror = mirror,
                TlsFingerPrint = fingerPrint
            });
        }

        private static TlsClientHelloFingerprint Client(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        [Fact]
        public void The_Mirror_Of_A_Client_Is_Part_Of_The_Key()
        {
            var chrome = Client("chrome");
            var firefox = Client("firefox");

            var mirror = ClientHelloMirror.For(chrome, FingerprintMirrorPolicy.BestEffort);

            // Two exchanges of clients that have the same fingerprint hold the same mirror.
            AssertSame(MirrorKey(mirror), MirrorKey(ClientHelloMirror.For(chrome, FingerprintMirrorPolicy.BestEffort)));

            AssertDifferent(MirrorKey(mirror), MirrorKey(null));
            AssertDifferent(MirrorKey(mirror), MirrorKey(ClientHelloMirror.For(firefox, FingerprintMirrorPolicy.BestEffort)));
            AssertDifferent(MirrorKey(mirror), MirrorKey(ClientHelloMirror.For(chrome, FingerprintMirrorPolicy.Exact)));
        }

        [Fact]
        public void The_Same_ClientHello_From_Another_Fingerprint_Instance_Is_Another_Key()
        {
            // Past the capacity of the fingerprint cache, a fingerprint is no longer shared
            // between connections: each one then gets its own upstream connections.
            AssertDifferent(
                MirrorKey(ClientHelloMirror.For(Client("chrome"), FingerprintMirrorPolicy.BestEffort)),
                MirrorKey(ClientHelloMirror.For(Client("chrome"), FingerprintMirrorPolicy.BestEffort)));
        }

        [Fact]
        public void A_Mirror_With_Nothing_To_Send_Does_Not_Change_The_Key()
        {
            AssertSame(MirrorKey(ClientHelloMirror.NoClientHello), MirrorKey(null));

            var fingerPrint = TlsFingerPrint.ParseFromJa3(Ja3);

            AssertSame(MirrorKey(ClientHelloMirror.NoClientHello, fingerPrint), MirrorKey(null, fingerPrint));
        }

        [Fact]
        public void A_Mirror_Replaces_The_Fingerprint_In_The_Key()
        {
            var mirror = ClientHelloMirror.For(Client("chrome"), FingerprintMirrorPolicy.BestEffort);

            AssertSame(MirrorKey(mirror, TlsFingerPrint.ParseFromJa3(Ja3)), MirrorKey(mirror));
            AssertSame(MirrorKey(mirror, TlsFingerPrint.ParseFromJa3(Ja3)), MirrorKey(mirror, TlsFingerPrint.ParseFromJa3(OtherJa3)));
        }

        [Fact]
        public void A_Plain_Authority_Ignores_The_Mirror()
        {
            var plain = new Authority("example.com", 80, false);
            var mirror = ClientHelloMirror.For(Client("chrome"), FingerprintMirrorPolicy.BestEffort);

            AssertSame(
                new ConnectionPoolKey(plain, new AdvancedTlsSettings { ClientHelloMirror = mirror }),
                new ConnectionPoolKey(plain, null));
        }

        [Fact]
        public void Same_Authority_Without_Settings_Is_The_Same_Key()
        {
            AssertSame(Key(Secure), Key(new Authority("EXAMPLE.com", 443, true)));
            AssertSame(Key(Secure), new ConnectionPoolKey(Secure, null));
        }

        [Fact]
        public void Authority_Is_Part_Of_The_Key()
        {
            AssertDifferent(Key(Secure), Key(new Authority("example.org", 443, true)));
            AssertDifferent(Key(Secure), Key(new Authority("example.com", 8443, true)));
            AssertDifferent(Key(Secure), Key(new Authority("example.com", 443, false)));
        }

        [Fact]
        public void A_Fingerprint_Differs_From_No_Fingerprint()
        {
            AssertDifferent(Key(Secure), Key(Secure, TlsFingerPrint.ParseFromJa3(Ja3)));
        }

        [Fact]
        public void Two_Instances_Of_The_Same_Fingerprint_Are_The_Same_Key()
        {
            AssertSame(
                Key(Secure, TlsFingerPrint.ParseFromJa3(Ja3)),
                Key(Secure, TlsFingerPrint.ParseFromJa3(Ja3)));
        }

        [Fact]
        public void The_Order_Of_The_Ciphers_Is_Part_Of_The_Key()
        {
            AssertDifferent(
                Key(Secure, TlsFingerPrint.ParseFromJa3(Ja3)),
                Key(Secure, TlsFingerPrint.ParseFromJa3(OtherJa3)));
        }

        [Fact]
        public void Grease_Is_Part_Of_The_Key()
        {
            // TlsFingerPrint.Equals says these two are equal: the JA3 text is the same.
            var plain = TlsFingerPrint.ParseFromJa3(Ja3, false);
            var greased = TlsFingerPrint.ParseFromJa3(Ja3, true);

            Assert.Equal(plain, greased);
            AssertDifferent(Key(Secure, plain), Key(Secure, greased));
        }

        [Fact]
        public void Signature_Algorithms_Are_Part_Of_The_Key()
        {
            var first = SignatureAlgorithms(SignatureScheme.ecdsa_secp256r1_sha256, SignatureScheme.rsa_pss_rsae_sha256);
            var same = SignatureAlgorithms(SignatureScheme.ecdsa_secp256r1_sha256, SignatureScheme.rsa_pss_rsae_sha256);
            var reordered = SignatureAlgorithms(SignatureScheme.rsa_pss_rsae_sha256, SignatureScheme.ecdsa_secp256r1_sha256);
            var shorter = SignatureAlgorithms(SignatureScheme.ecdsa_secp256r1_sha256);

            TlsFingerPrint With(List<SignatureAndHashAlgorithm>? algorithms)
            {
                return TlsFingerPrint.ParseFromJa3(Ja3, signatureAndHashAlgorithms: algorithms);
            }

            AssertSame(Key(Secure, With(first)), Key(Secure, With(same)));
            AssertDifferent(Key(Secure, With(first)), Key(Secure, With(reordered)));
            AssertDifferent(Key(Secure, With(first)), Key(Secure, With(shorter)));
            AssertDifferent(Key(Secure, With(first)), Key(Secure, With(null)));
        }

        [Fact]
        public void Key_Shares_Are_Part_Of_The_Key()
        {
            TlsFingerPrint With(int[]? groups)
            {
                return TlsFingerPrint.ParseFromJa3(Ja3, earlyShardGroups: groups);
            }

            AssertSame(Key(Secure, With(new[] { 29, 23 })), Key(Secure, With(new[] { 29, 23 })));
            AssertDifferent(Key(Secure, With(new[] { 29, 23 })), Key(Secure, With(new[] { 29 })));
            AssertDifferent(Key(Secure, With(new[] { 29, 23 })), Key(Secure, With(new[] { 23, 29 })));

            // No list means "derived from the supported groups", an empty list means none.
            AssertDifferent(Key(Secure, With(null)), Key(Secure, With(new int[0])));
        }

        [Fact]
        public void No_H2_Setting_Is_The_Default_H2_Setting()
        {
            AssertSame(Key(Secure), Key(Secure, h2Setting: new H2StreamSetting()));
        }

        [Fact]
        public void Two_Settings_Built_From_The_Same_Profile_Are_The_Same_Key()
        {
            var profile = ImpersonateConfigurationManager.Instance
                                                         .LoadConfiguration(ImpersonateProfileManager.Chrome131Windows)!;

            AssertSame(
                Key(Secure, h2Setting: profile.H2Settings.ToH2StreamSetting()),
                Key(Secure, h2Setting: profile.H2Settings.ToH2StreamSetting()));
        }

        [Fact]
        public void An_Announced_H2_Value_Is_Part_Of_The_Key()
        {
            var changed = new H2StreamSetting();
            changed.SetSetting(SettingIdentifier.SettingsHeaderTableSize, 4096);

            AssertDifferent(Key(Secure), Key(Secure, h2Setting: changed));
        }

        [Fact]
        public void The_Set_Of_Announced_H2_Settings_Is_Part_Of_The_Key()
        {
            var fewer = new H2StreamSetting();
            fewer.AdvertiseSettings.Remove(SettingIdentifier.SettingsEnablePush);

            var more = new H2StreamSetting();
            more.AdvertiseSettings.Add(SettingIdentifier.SettingsMaxConcurrentStreams);

            AssertDifferent(Key(Secure), Key(Secure, h2Setting: fewer));
            AssertDifferent(Key(Secure), Key(Secure, h2Setting: more));
        }

        [Fact]
        public void A_Value_That_Is_Not_Announced_Is_Not_Part_Of_The_Key()
        {
            var setting = new H2StreamSetting();

            Assert.DoesNotContain(SettingIdentifier.SettingsMaxConcurrentStreams, setting.AdvertiseSettings);

            setting.Local.SettingsMaxConcurrentStreams = 7;

            AssertSame(Key(Secure), Key(Secure, h2Setting: setting));
        }

        [Fact]
        public void The_Connection_Window_Is_Part_Of_The_Key_Even_When_Not_Announced()
        {
            H2StreamSetting WithWindow(int windowSize)
            {
                var setting = new H2StreamSetting();

                setting.AdvertiseSettings.Remove(SettingIdentifier.SettingsInitialWindowSize);
                setting.Local.WindowSize = windowSize;

                return setting;
            }

            // The WINDOW_UPDATE sent after the settings is computed from it.
            AssertSame(Key(Secure, h2Setting: WithWindow(1_000_000)), Key(Secure, h2Setting: WithWindow(1_000_000)));
            AssertDifferent(Key(Secure, h2Setting: WithWindow(1_000_000)), Key(Secure, h2Setting: WithWindow(2_000_000)));
        }

        [Fact]
        public void The_Key_Does_Not_Follow_Later_Changes_Of_The_Setting()
        {
            // A pool keeps the setting and writes to it; the key it is registered under must not move.
            var setting = new H2StreamSetting();
            var key = Key(Secure, h2Setting: setting);
            var hashCode = key.GetHashCode();

            setting.SetSetting(SettingIdentifier.SettingsHeaderTableSize, 4096);
            setting.Local.WindowSize = 1;
            setting.AdvertiseSettings.Clear();

            Assert.Equal(hashCode, key.GetHashCode());
            AssertSame(Key(Secure), key);
        }

        [Fact]
        public void A_Setting_With_The_Default_Fingerprint_Is_The_Default_H2_Setting()
        {
            AssertSame(Key(Secure), Key(Secure, h2Setting: WithFingerprint(H2Fingerprint.Default.AkamaiText)));
        }

        [Fact]
        public void Two_Fingerprints_With_The_Same_Content_Are_The_Same_Key()
        {
            const string chrome = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";

            AssertSame(
                Key(Secure, h2Setting: WithFingerprint(chrome, new H2StreamPriority(256, 0, true))),
                Key(Secure, h2Setting: WithFingerprint(chrome, new H2StreamPriority(256, 0, true))));
        }

        [Theory]
        // The order of the settings, one the default does not send, one fluxzy does not know
        [InlineData("2:0;1:65536;4:6291456;6:262144|6225921|0|m,s,p,a")]
        [InlineData("1:65536;2:0;3:100;4:6291456;6:262144|6225921|0|m,s,p,a")]
        [InlineData("1:65536;2:0;4:6291456;6:262144;9:1|6225921|0|m,s,p,a")]
        // The connection window alone
        [InlineData("1:65536;2:0;4:6291456;6:262144|15663105|0|m,s,p,a")]
        [InlineData("1:65536;2:0;4:6291456;6:262144|0|0|m,s,p,a")]
        // A PRIORITY frame, the order of the pseudo-headers
        [InlineData("1:65536;2:0;4:6291456;6:262144|6225921|3:0:0:201|m,s,p,a")]
        [InlineData("1:65536;2:0;4:6291456;6:262144|6225921|0|m,a,s,p")]
        public void Each_Part_Of_The_H2_Fingerprint_Is_Part_Of_The_Key(string akamaiText)
        {
            AssertDifferent(Key(Secure), Key(Secure, h2Setting: WithFingerprint(akamaiText)));
        }

        [Fact]
        public void What_The_Fingerprint_Text_Does_Not_Hold_Is_Part_Of_The_Key_Too()
        {
            var text = H2Fingerprint.Default.AkamaiText;

            AssertDifferent(Key(Secure), Key(Secure, h2Setting: WithFingerprint(text, new H2StreamPriority(42))));
            AssertDifferent(Key(Secure), Key(Secure, h2Setting: WithFingerprint(text, firstStreamIdentifier: 3)));
        }

        [Fact]
        public void The_Key_Does_Not_Follow_A_Later_Change_Of_Fingerprint()
        {
            var setting = WithFingerprint("1:65536|0|0|m,a,s,p");
            var key = Key(Secure, h2Setting: setting);

            setting.Fingerprint = H2Fingerprint.Default;

            AssertSame(Key(Secure, h2Setting: WithFingerprint("1:65536|0|0|m,a,s,p")), key);
            AssertDifferent(Key(Secure), key);
        }

        private static H2StreamSetting WithFingerprint(
            string akamaiText, H2StreamPriority? headersPriority = null, int firstStreamIdentifier = 1)
        {
            return new H2StreamSetting {
                Fingerprint = H2Fingerprint.Parse(akamaiText, headersPriority, firstStreamIdentifier)
            };
        }

        [Fact]
        public void A_Plain_Authority_Ignores_Tls_And_H2_Settings()
        {
            var plain = new Authority("example.com", 80, false);

            var changed = new H2StreamSetting();
            changed.SetSetting(SettingIdentifier.SettingsHeaderTableSize, 4096);

            AssertSame(Key(plain), Key(plain, TlsFingerPrint.ParseFromJa3(Ja3), changed));
        }

        [Fact]
        public void The_Key_Finds_Its_Entry_In_A_Dictionary()
        {
            var profile = ImpersonateConfigurationManager.Instance
                                                         .LoadConfiguration(ImpersonateProfileManager.Chrome131Windows)!;

            var pools = new Dictionary<ConnectionPoolKey, string> {
                [Key(Secure)] = "default",
                [Key(Secure, TlsFingerPrint.ParseFromImpersonateConfiguration(profile),
                    profile.H2Settings.ToH2StreamSetting())] = "chrome"
            };

            Assert.Equal(2, pools.Count);
            Assert.Equal("default", pools[Key(Secure, h2Setting: new H2StreamSetting())]);

            Assert.Equal("chrome", pools[Key(Secure, TlsFingerPrint.ParseFromImpersonateConfiguration(profile),
                profile.H2Settings.ToH2StreamSetting())]);
        }
    }
}
