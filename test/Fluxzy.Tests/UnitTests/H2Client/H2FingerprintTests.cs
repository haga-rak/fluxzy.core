// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Xunit;

namespace Fluxzy.Tests.UnitTests.H2Client
{
    public class H2FingerprintTests
    {
        private const string Chrome = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string Curl = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";

        private const string FirefoxWithPriorityFrames =
            "1:65536;4:131072;5:16384|12517377|3:0:0:201,5:0:0:101,7:0:0:1,9:0:7:1,11:0:3:1,13:0:0:241|m,p,a,s";

        [Theory]
        [InlineData(Chrome)]
        [InlineData(Firefox)]
        [InlineData(Curl)]
        [InlineData(FirefoxWithPriorityFrames)]
        [InlineData("1:65536;2:0;4:6291456;6:262144;9:1;43690:7|15663105|0|m,a,s,p")]
        [InlineData("4:4294967295|2147483647|1:1:0:256|a,p,s,m")]
        [InlineData("|0|0|m,s,p,a")]
        public void The_Akamai_Text_Is_Read_And_Written_Back(string text)
        {
            var fingerprint = H2Fingerprint.Parse(text);

            Assert.Equal(text, fingerprint.AkamaiText);
            Assert.Equal(text, fingerprint.ToString());
            Assert.Equal(fingerprint, H2Fingerprint.Parse(fingerprint.AkamaiText));
        }

        [Fact]
        public void The_Settings_Keep_Their_Order_And_Unknown_Identifiers()
        {
            var fingerprint = H2Fingerprint.Parse("3:100;4:65536;2:0;9:1|0|0|m,s,a,p");

            Assert.Equal(
                new[] {
                    new H2SettingValue(SettingIdentifier.SettingsMaxConcurrentStreams, 100),
                    new H2SettingValue(SettingIdentifier.SettingsInitialWindowSize, 65536),
                    new H2SettingValue(SettingIdentifier.SettingsEnablePush, 0),
                    new H2SettingValue(9, 1)
                },
                fingerprint.Settings);
        }

        [Fact]
        public void The_Priority_Frames_Are_Read()
        {
            var fingerprint = H2Fingerprint.Parse(FirefoxWithPriorityFrames);

            Assert.Equal(6, fingerprint.Priorities.Count);
            Assert.Equal(new H2PriorityValue(3, new H2StreamPriority(201)), fingerprint.Priorities[0]);
            Assert.Equal(new H2PriorityValue(9, new H2StreamPriority(1, 7)), fingerprint.Priorities[3]);

            Assert.Equal(
                new H2PriorityValue(1, new H2StreamPriority(256, 0, true)),
                H2Fingerprint.Parse("|0|1:1:0:256|m,a,s,p").Priorities.Single());
        }

        [Fact]
        public void Both_Separators_Of_Settings_Are_Read_And_An_Absent_Window_Update_Too()
        {
            Assert.Equal(H2Fingerprint.Parse("1:65536;2:0|0|0|m,a,s,p"), H2Fingerprint.Parse("1:65536,2:0|00|0|m,a,s,p"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("1:2|3|0")]
        [InlineData("1:2|3|0|m,a,s,p|")]
        [InlineData("1:2|x|0|m,a,s,p")]
        [InlineData("1:2|-1|0|m,a,s,p")]
        [InlineData("1:2|4294967295|0|m,a,s,p")]
        [InlineData("1|0|0|m,a,s,p")]
        [InlineData("1:2:3|0|0|m,a,s,p")]
        [InlineData("70000:1|0|0|m,a,s,p")]
        [InlineData("1:4294967296|0|0|m,a,s,p")]
        [InlineData("1:2|0|0|m,a,s")]
        [InlineData("1:2|0|0|m,a,s,s")]
        [InlineData("1:2|0|0|m,a,s,p,m")]
        [InlineData("1:2|0|0|m,a,s,x")]
        [InlineData("1:2|0|3:2:0:1|m,a,s,p")]
        [InlineData("1:2|0|3:0:0:0|m,a,s,p")]
        [InlineData("1:2|0|3:0:0:257|m,a,s,p")]
        [InlineData("1:2|0|0:0:0:1|m,a,s,p")]
        [InlineData("1:2|0|3:0:0|m,a,s,p")]
        public void A_Text_That_Is_Not_A_Fingerprint_Is_Refused(string text)
        {
            Assert.False(H2Fingerprint.TryParse(text, out _));
            Assert.Throws<FormatException>(() => H2Fingerprint.Parse(text));
        }

        [Fact]
        public void A_Null_Text_Is_Refused()
        {
            Assert.False(H2Fingerprint.TryParse(null, out _));
            Assert.Throws<ArgumentNullException>(() => H2Fingerprint.Parse(null!));
        }

        [Fact]
        public void What_The_Text_Does_Not_Hold_Is_Given_Aside()
        {
            var fingerprint = H2Fingerprint.Parse(Firefox, new H2StreamPriority(42), 3);

            Assert.Equal(new H2StreamPriority(42), fingerprint.HeadersPriority);
            Assert.Equal(3, fingerprint.FirstStreamIdentifier);
            Assert.Equal(Firefox, fingerprint.AkamaiText);

            Assert.Null(H2Fingerprint.Parse(Firefox).HeadersPriority);
            Assert.Equal(1, H2Fingerprint.Parse(Firefox).FirstStreamIdentifier);
        }

        [Fact]
        public void Two_Fingerprints_With_The_Same_Content_Are_Equal()
        {
            var left = H2Fingerprint.Parse(FirefoxWithPriorityFrames, new H2StreamPriority(42, 13), 15);
            var right = H2Fingerprint.Parse(FirefoxWithPriorityFrames, new H2StreamPriority(42, 13), 15);

            Assert.NotSame(left, right);
            Assert.Equal(left, right);
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
        }

        public static TheoryData<string, string> DifferentTexts => new() {
            // A value, the set of settings, their order
            { Chrome, "1:65536;2:0;4:6291457;6:262144|15663105|0|m,a,s,p" },
            { Chrome, "1:65536;2:0;4:6291456|15663105|0|m,a,s,p" },
            { Chrome, "2:0;1:65536;4:6291456;6:262144|15663105|0|m,a,s,p" },
            // The window update
            { Chrome, "1:65536;2:0;4:6291456;6:262144|15663106|0|m,a,s,p" },
            { Chrome, "1:65536;2:0;4:6291456;6:262144|0|0|m,a,s,p" },
            // The priority frames
            { Chrome, "1:65536;2:0;4:6291456;6:262144|15663105|3:0:0:201|m,a,s,p" },
            { "|0|3:0:0:201|m,a,s,p", "|0|3:1:0:201|m,a,s,p" },
            { "|0|3:0:0:201|m,a,s,p", "|0|3:0:1:201|m,a,s,p" },
            { "|0|3:0:0:201|m,a,s,p", "|0|3:0:0:200|m,a,s,p" },
            { "|0|3:0:0:201|m,a,s,p", "|0|5:0:0:201|m,a,s,p" },
            // The order of the pseudo-headers
            { Chrome, "1:65536;2:0;4:6291456;6:262144|15663105|0|m,s,a,p" }
        };

        [Theory]
        [MemberData(nameof(DifferentTexts))]
        public void Each_Part_Of_The_Text_Makes_A_Different_Fingerprint(string left, string right)
        {
            Assert.NotEqual(H2Fingerprint.Parse(left), H2Fingerprint.Parse(right));
        }

        [Fact]
        public void What_Is_Not_In_The_Text_Makes_A_Different_Fingerprint_Too()
        {
            var reference = H2Fingerprint.Parse(Chrome, new H2StreamPriority(256, 0, true));

            Assert.NotEqual(reference, H2Fingerprint.Parse(Chrome));
            Assert.NotEqual(reference, H2Fingerprint.Parse(Chrome, new H2StreamPriority(255, 0, true)));
            Assert.NotEqual(reference, H2Fingerprint.Parse(Chrome, new H2StreamPriority(256, 1, true)));
            Assert.NotEqual(reference, H2Fingerprint.Parse(Chrome, new H2StreamPriority(256)));
            Assert.NotEqual(reference, H2Fingerprint.Parse(Chrome, new H2StreamPriority(256, 0, true), 3));
        }

        [Theory]
        [InlineData(0x0a0a, true)]
        [InlineData(0x1aca, true)]
        [InlineData(0xea8a, true)]
        [InlineData(0xfafa, true)]
        [InlineData(1, false)]
        [InlineData(6, false)]
        [InlineData(9, false)]
        [InlineData(0x0a0b, false)]
        [InlineData(0x0b0a, false)]
        [InlineData(0xa0a0, false)]
        public void A_Grease_Setting_Has_An_Identifier_Of_The_Form_0xXaXa(int identifier, bool grease)
        {
            Assert.Equal(grease, H2Fingerprint.IsGreaseSetting((ushort) identifier));
        }

        [Theory]
        [InlineData("1:65536;2:0;4:6291456;6:262144;6858:727942238|15663105|0|m,a,s,p",
            "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p")]
        [InlineData("60042:678860191;1:65536;2:0|15663105|0|m,a,s,p", "1:65536;2:0|15663105|0|m,a,s,p")]
        [InlineData("2570:1;6858:2|0|0|m,s,a,p", "|0|0|m,s,a,p")]
        [InlineData("3:100;4:65536;2:0|1048510465|0|m,s,a,p", "3:100;4:65536;2:0|1048510465|0|m,s,a,p")]
        public void The_Text_Without_Grease_Is_The_Same_On_Every_Connection(string text, string withoutGrease)
        {
            var fingerprint = H2Fingerprint.Parse(text);

            // The text itself is what was sent
            Assert.Equal(text, fingerprint.AkamaiText);
            Assert.Equal(withoutGrease, fingerprint.AkamaiTextWithoutGrease);
            Assert.Equal(withoutGrease, H2Fingerprint.Parse(withoutGrease).AkamaiText);
        }

        [Fact]
        public void The_Default_Is_What_Fluxzy_Has_Always_Sent()
        {
            Assert.Equal("1:65536;2:0;4:6291456;6:262144|6225921|0|m,s,p,a", H2Fingerprint.Default.AkamaiText);
            Assert.Null(H2Fingerprint.Default.HeadersPriority);
            Assert.Equal(1, H2Fingerprint.Default.FirstStreamIdentifier);
        }

        [Fact]
        public void The_Windows_Are_Those_The_Peer_Sees()
        {
            var chrome = H2Fingerprint.Parse(Chrome);

            Assert.Equal(6291456, chrome.StreamWindowSize);
            Assert.Equal(15728640, chrome.ConnectionWindowSize);

            // Nothing sent: the defaults of the protocol.
            var silent = H2Fingerprint.Parse("|0|0|m,a,s,p");

            Assert.Equal(65535, silent.StreamWindowSize);
            Assert.Equal(65535, silent.ConnectionWindowSize);
            Assert.Equal(16384, silent.MaxFrameSize);
            Assert.Null(silent.MaxHeaderListSize);

            // A window above what a signed integer holds is not a window the peer can use.
            var huge = H2Fingerprint.Parse("4:4294967295;6:4294967295|2147483647|0|m,a,s,p");

            Assert.Equal(int.MaxValue, huge.StreamWindowSize);
            Assert.Equal(int.MaxValue, huge.ConnectionWindowSize);
            Assert.Equal(int.MaxValue, huge.MaxHeaderListSize);
        }

        [Fact]
        public void A_Setting_Sent_Twice_Takes_Its_Last_Value()
        {
            var fingerprint = H2Fingerprint.Parse("4:1000;5:20000;4:3000|0|0|m,a,s,p");

            Assert.Equal(3, fingerprint.Settings.Count);
            Assert.Equal(3000, fingerprint.StreamWindowSize);
            Assert.Equal(20000, fingerprint.MaxFrameSize);
        }

        [Fact]
        public void Values_That_Cannot_Be_Sent_Are_Refused()
        {
            var none = Array.Empty<H2SettingValue>();

            Assert.Throws<ArgumentNullException>(() => new H2Fingerprint(null!));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2Fingerprint(none, 0x80000000));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2Fingerprint(none, firstStreamIdentifier: 2));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2Fingerprint(none, firstStreamIdentifier: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2StreamPriority(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2StreamPriority(257));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2StreamPriority(1, -1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new H2PriorityValue(0, new H2StreamPriority(1)));

            var tooMany = Enumerable.Range(0, H2Fingerprint.MaxEntryCount + 1)
                                    .Select(i => new H2SettingValue((ushort) i, 1))
                                    .ToList();

            Assert.Throws<ArgumentException>(() => new H2Fingerprint(tooMany));

            _ = new H2Fingerprint(tooMany.Take(H2Fingerprint.MaxEntryCount));
        }

        [Fact]
        public void The_Fingerprint_Does_Not_Follow_The_List_It_Was_Made_From()
        {
            var settings = new List<H2SettingValue> { new(1, 65536) };
            var fingerprint = new H2Fingerprint(settings);

            settings.Add(new H2SettingValue(2, 0));

            Assert.Equal("1:65536|0|0|m,s,p,a", fingerprint.AkamaiText);
        }
    }

    public class H2PseudoHeaderOrderTests
    {
        [Fact]
        public void The_Default_Is_The_Order_Of_Fluxzy()
        {
            H2PseudoHeaderOrder order = default;

            Assert.Equal("m,s,p,a", order.ToString());
            Assert.Equal(H2PseudoHeader.Method, order[0]);
            Assert.Equal(H2PseudoHeader.Scheme, order[1]);
            Assert.Equal(H2PseudoHeader.Path, order[2]);
            Assert.Equal(H2PseudoHeader.Authority, order[3]);
            Assert.Equal(order, H2PseudoHeaderOrder.Parse("m,s,p,a"));
        }

        [Fact]
        public void Every_Order_Is_Read_And_Written_Back()
        {
            var letters = new[] { 'm', 'a', 's', 'p' };
            var seen = new HashSet<H2PseudoHeaderOrder>();

            foreach (var a in letters)
            foreach (var b in letters)
            foreach (var c in letters)
            foreach (var d in letters) {
                var text = $"{a},{b},{c},{d}";

                if (text.Replace(",", "").Distinct().Count() != 4) {
                    Assert.False(H2PseudoHeaderOrder.TryParse(text, out _));

                    continue;
                }

                var order = H2PseudoHeaderOrder.Parse(text);

                Assert.Equal(text, order.ToString());
                Assert.True(seen.Add(order));
            }

            Assert.Equal(24, seen.Count);
        }

        [Fact]
        public void An_Order_Is_Made_From_Its_Pseudo_Headers()
        {
            var order = new H2PseudoHeaderOrder(
                H2PseudoHeader.Method, H2PseudoHeader.Authority, H2PseudoHeader.Scheme, H2PseudoHeader.Path);

            Assert.Equal("m,a,s,p", order.ToString());
            Assert.Equal(H2PseudoHeader.Authority, order[1]);
            Assert.Equal(order, H2PseudoHeaderOrder.Parse("MASP"));
            Assert.Equal(order, H2PseudoHeaderOrder.Parse("m, a, s, p"));

            Assert.Throws<ArgumentException>(() => new H2PseudoHeaderOrder(
                H2PseudoHeader.Method, H2PseudoHeader.Method, H2PseudoHeader.Scheme, H2PseudoHeader.Path));

            Assert.Throws<ArgumentOutOfRangeException>(() => order[4]);
        }

        [Theory]
        [InlineData("")]
        [InlineData("m,a,s")]
        [InlineData("m,a,s,p,m")]
        [InlineData("m,a,s,x")]
        [InlineData("m;a;s;p")]
        public void What_Is_Not_An_Order_Is_Refused(string text)
        {
            Assert.False(H2PseudoHeaderOrder.TryParse(text, out _));
            Assert.Throws<FormatException>(() => H2PseudoHeaderOrder.Parse(text));
        }
    }

    public class H2StreamSettingFingerprintTests
    {
        [Fact]
        public void A_New_Setting_Announces_The_Default_Fingerprint()
        {
            Assert.Equal(H2Fingerprint.Default, new H2StreamSetting().ResolveFingerprint());
        }

        [Fact]
        public void Without_A_Fingerprint_The_Known_Settings_Are_Announced_In_Ascending_Order()
        {
            var setting = new H2StreamSetting();

            setting.AdvertiseSettings.Add(SettingIdentifier.SettingsMaxFrameSize);
            setting.AdvertiseSettings.Add(SettingIdentifier.SettingsMaxConcurrentStreams);
            setting.AdvertiseSettings.Remove(SettingIdentifier.SettingsEnablePush);
            setting.Local.WindowSize = 1_000_000;

            Assert.Equal(
                "1:65536;3:256;4:1000000;5:16384;6:262144|934465|0|m,s,p,a",
                setting.ResolveFingerprint().AkamaiText);
        }

        [Fact]
        public void A_Window_Below_The_Protocol_Default_Sends_No_Window_Update()
        {
            var setting = new H2StreamSetting();

            setting.Local.WindowSize = 1024;

            Assert.Equal(0u, setting.ResolveFingerprint().ConnectionWindowIncrement);
        }

        [Fact]
        public void A_Fingerprint_Replaces_What_The_Other_Properties_Describe()
        {
            var fingerprint = H2Fingerprint.Parse("3:100;4:65536;2:0|1048510465|0|m,s,a,p");

            var setting = new H2StreamSetting {
                Fingerprint = fingerprint
            };

            setting.AdvertiseSettings.Clear();
            setting.Local.WindowSize = 1;

            Assert.Same(fingerprint, setting.ResolveFingerprint());
        }
    }
}
