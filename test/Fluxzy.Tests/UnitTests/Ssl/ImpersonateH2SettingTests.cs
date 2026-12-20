// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Fluxzy.Clients.H2;
using Fluxzy.Clients.H2.Frames;
using Fluxzy.Clients.Ssl;
using Fluxzy.Rules.Actions;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Ssl
{
    /// <summary>
    ///     How the HTTP/2 part of an impersonation profile becomes a fingerprint.
    /// </summary>
    public class ImpersonateH2SettingTests
    {
        private const string Chromium = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";

        private static readonly Dictionary<string, string> Expected = new() {
            ["Chrome_Windows_131"] = Chromium,
            ["Chrome_Windows_139"] = Chromium,
            ["Chrome_Android_131"] = Chromium,
            ["Edge_Windows_131"] = Chromium,
            ["Firefox_Windows_133"] = Firefox,
            ["Firefox_Windows_142"] = Firefox
        };

        public static IEnumerable<object[]> BuiltInProfiles =>
            Expected.Select(e => new object[] { e.Key, e.Value });

        [Theory]
        [MemberData(nameof(BuiltInProfiles))]
        public void A_Built_In_Profile_Has_The_Fingerprint_Of_Its_Browser(string name, string expected)
        {
            var fingerprint = Load(name).H2Settings.ToH2Fingerprint();

            Assert.Equal(expected, fingerprint.AkamaiText);

            if (name.StartsWith("Firefox", StringComparison.Ordinal)) {
                Assert.Equal(new H2StreamPriority(42), fingerprint.HeadersPriority);
                Assert.Equal(3, fingerprint.FirstStreamIdentifier);
            }
            else {
                Assert.Equal(new H2StreamPriority(256, 0, true), fingerprint.HeadersPriority);
                Assert.Equal(1, fingerprint.FirstStreamIdentifier);
            }
        }

        [Fact]
        public void Every_Built_In_Profile_Is_Covered()
        {
            foreach (var (profile, _) in ImpersonateProfileManager.GetBuiltInProfiles()) {
                Assert.Contains(profile.ToString(), Expected.Keys);
            }
        }

        [Fact]
        public void The_Settings_Are_Sent_In_The_Order_Of_The_Profile_Unknown_Ones_Included()
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem> {
                new(SettingIdentifier.SettingsMaxConcurrentStreams, 100),
                new(SettingIdentifier.SettingsInitialWindowSize, 65536),
                new(SettingIdentifier.SettingsEnablePush, 0),
                new((SettingIdentifier) 9, 1)
            }, true);

            Assert.Equal("3:100;4:65536;2:0;9:1|1|0|m,s,p,a", setting.ToH2Fingerprint().AkamaiText);
        }

        [Fact]
        public void The_Initial_Window_Size_Of_A_Profile_Is_The_Connection_Window_Alone()
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem> {
                new(SettingIdentifier.SettingsInitialWindowSize, 100000)
            }, true) {
                InitialWindowSize = 200000
            };

            var fingerprint = setting.ToH2Fingerprint();

            Assert.Equal("4:100000|134465|0|m,s,p,a", fingerprint.AkamaiText);
            Assert.Equal(100000, fingerprint.StreamWindowSize);
            Assert.Equal(200000, fingerprint.ConnectionWindowSize);
        }

        [Fact]
        public void Without_An_Initial_Window_Size_The_Connection_Window_Is_The_Stream_Window()
        {
            var announced = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem> {
                new(SettingIdentifier.SettingsInitialWindowSize, 100000)
            }, true);

            Assert.Equal("4:100000|34465|0|m,s,p,a", announced.ToH2Fingerprint().AkamaiText);

            // Not announced: the stream window fluxzy uses by default.
            var silent = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true);

            Assert.Equal("|6225921|0|m,s,p,a", silent.ToH2Fingerprint().AkamaiText);
        }

        [Fact]
        public void A_Connection_Window_Below_The_Protocol_Default_Sends_No_Window_Update()
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true) {
                InitialWindowSize = 1000
            };

            Assert.Equal(0u, setting.ToH2Fingerprint().ConnectionWindowIncrement);
        }

        [Fact]
        public void Default_Values_Are_Completed_And_Overridden_In_Place_When_Kept()
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem> {
                new(SettingIdentifier.SettingsMaxConcurrentStreams, 10),
                new(SettingIdentifier.SettingsInitialWindowSize, 100000)
            }, false);

            Assert.Equal(
                "1:65536;2:0;4:100000;6:262144;3:10|34465|0|m,s,p,a",
                setting.ToH2Fingerprint().AkamaiText);
        }

        [Fact]
        public void The_Shape_Of_Requests_Is_Part_Of_The_Profile()
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true) {
                PseudoHeaderOrder = "m,p,a,s",
                HeadersPriority = new ImpersonateH2Priority(42, 13, true),
                FirstStreamId = 15
            };

            var fingerprint = setting.ToH2Fingerprint();

            Assert.Equal(H2PseudoHeaderOrder.Parse("m,p,a,s"), fingerprint.PseudoHeaderOrder);
            Assert.Equal(new H2StreamPriority(42, 13, true), fingerprint.HeadersPriority);
            Assert.Equal(15, fingerprint.FirstStreamIdentifier);
        }

        [Fact]
        public void The_Stream_Setting_Of_A_Profile_Holds_Its_Fingerprint()
        {
            var setting = Load("Chrome_Windows_131").H2Settings;

            Assert.Equal(setting.ToH2Fingerprint(), setting.ToH2StreamSetting().Fingerprint);
            Assert.Equal(setting.ToH2Fingerprint(), setting.ToH2StreamSetting().ResolveFingerprint());
        }

        [Theory]
        [InlineData("m,a,s")]
        [InlineData("m,a,s,x")]
        [InlineData("")]
        public void An_Order_That_Is_Not_One_Is_Refused(string order)
        {
            var setting = new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true) {
                PseudoHeaderOrder = order
            };

            Assert.Throws<ArgumentException>(() => setting.ToH2Fingerprint());
        }

        [Fact]
        public void Values_That_Cannot_Be_Sent_Are_Refused()
        {
            Assert.ThrowsAny<ArgumentException>(() =>
                new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true) {
                    HeadersPriority = new ImpersonateH2Priority(0)
                }.ToH2Fingerprint());

            Assert.ThrowsAny<ArgumentException>(() =>
                new ImpersonateH2Setting(new List<ImpersonateH2SettingItem>(), true) {
                    FirstStreamId = 2
                }.ToH2Fingerprint());
        }

        [Fact]
        public void A_Profile_File_Written_Before_These_Values_Existed_Is_Still_Read()
        {
            const string json = """
                {
                  "settings": [
                    { "identifier": 1, "value": 65536 },
                    { "identifier": 2, "value": 0 },
                    { "identifier": 4, "value": 6291456 },
                    { "identifier": 6, "value": 262144 }
                  ],
                  "removeDefaultValues": true,
                  "initialWindowSize": 15728640
                }
                """;

            var setting = JsonSerializer.Deserialize<ImpersonateH2Setting>(
                json, ImpersonateConfigurationManager.JsonSerializerOptions)!;

            var fingerprint = setting.ToH2Fingerprint();

            Assert.Equal("1:65536;2:0;4:6291456;6:262144|15663105|0|m,s,p,a", fingerprint.AkamaiText);
            Assert.Null(fingerprint.HeadersPriority);
            Assert.Equal(1, fingerprint.FirstStreamIdentifier);
        }

        [Theory]
        [MemberData(nameof(BuiltInProfiles))]
        public void A_Profile_Survives_Its_File(string name, string expected)
        {
            var configuration = Load(name);

            var json = JsonSerializer.Serialize(configuration, ImpersonateConfigurationManager.JsonSerializerOptions);

            var read = JsonSerializer.Deserialize<ImpersonateConfiguration>(
                json, ImpersonateConfigurationManager.JsonSerializerOptions)!;

            Assert.Equal(expected, read.H2Settings.ToH2Fingerprint().AkamaiText);
            Assert.Equal(configuration.H2Settings.ToH2Fingerprint(), read.H2Settings.ToH2Fingerprint());
        }

        [Fact]
        public void A_File_Can_Hold_A_Setting_Fluxzy_Does_Not_Know()
        {
            const string json = """
                {
                  "settings": [
                    { "identifier": 3, "value": 100 },
                    { "identifier": 9, "value": 1 },
                    { "identifier": 43690, "value": 7 }
                  ],
                  "removeDefaultValues": true,
                  "initialWindowSize": 65535,
                  "pseudoHeaderOrder": "m,s,a,p",
                  "headersPriority": { "weight": 16, "streamDependency": 3, "exclusive": true },
                  "firstStreamId": 5
                }
                """;

            var setting = JsonSerializer.Deserialize<ImpersonateH2Setting>(
                json, ImpersonateConfigurationManager.JsonSerializerOptions)!;

            var fingerprint = setting.ToH2Fingerprint();

            Assert.Equal("3:100;9:1;43690:7|0|0|m,s,a,p", fingerprint.AkamaiText);
            Assert.Equal(new H2StreamPriority(16, 3, true), fingerprint.HeadersPriority);
            Assert.Equal(5, fingerprint.FirstStreamIdentifier);
        }

        private static ImpersonateConfiguration Load(string name)
        {
            return ImpersonateConfigurationManager.Instance.LoadConfiguration(name)!;
        }
    }
}
