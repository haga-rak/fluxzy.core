// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Fluxzy.Clients.Ssl;
using Fluxzy.Core.ClientHello;
using Xunit;

namespace Fluxzy.Tests.UnitTests.ClientHello
{
    public class TlsClientDatabaseTests
    {
        private const string Chrome = "t13d1516h2_8daaf6152771_02713d6af862";
        private const string Firefox = "t13d1716h2_5b57614c22b0_eeeea6562960";
        private const string Unknown = "t13d0101h2_000000000000_000000000000";

        private const string ChromiumH2 = "1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p";
        private const string FirefoxH2 = "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s";
        private const string CurlH2 = "3:100;4:65536;2:0|1048510465|0|m,s,a,p";

        // ----- JA4 syntax -----

        [Theory]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862")]
        [InlineData("t12d3108h1_4b2b6b592ffe_4cab50e7e0e3")]
        [InlineData("t13d351200_bfa337485184_a141b6f9fa1c")]
        [InlineData("t13i1516h2_8daaf6152771_02713d6af862")]
        [InlineData("q13d0310h3_55b375c5d22e_cd85d2d88918")]
        [InlineData("dd2d0000zz_000000000000_000000000000")]
        [InlineData("ts3d0101h2_000000000000_000000000000")]
        public void A_Whole_Lower_Case_Ja4_Is_Valid(string value)
        {
            Assert.True(Ja4Syntax.IsValid(value));
        }

        [Theory]
        [InlineData("")]
        [InlineData("t13d1516h2")]
        [InlineData("t13d1516h2_8daaf6152771")]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af86")]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af8622")]
        [InlineData("x13d1516h2_8daaf6152771_02713d6af862")]
        [InlineData("t13x1516h2_8daaf6152771_02713d6af862")]
        [InlineData("t13d15a6h2_8daaf6152771_02713d6af862")]
        [InlineData("t13d1516h2-8daaf6152771_02713d6af862")]
        [InlineData("t13d1516h2_8daaf6152771-02713d6af862")]
        [InlineData("t13d1516h2_8daaf615277g_02713d6af862")]
        [InlineData("t13d1516h2_8DAAF6152771_02713d6af862")]
        [InlineData("T13d1516h2_8daaf6152771_02713d6af862")]
        [InlineData("t13d1516H2_8daaf6152771_02713d6af862")]
        [InlineData(" t13d1516h2_8daaf6152771_02713d6af862")]
        [InlineData("cd08e31494f9531f560d64c695473da9")]
        public void Anything_Else_Is_Not_A_Ja4(string value)
        {
            Assert.False(Ja4Syntax.IsValid(value));
        }

        // ----- Entry -----

        [Fact]
        public void Entry_Trims_Its_Fields_And_Lowers_The_Fingerprint()
        {
            var entry = new TlsClientEntry("  T13D1516H2_8DAAF6152771_02713D6AF862 ", " Chrome ", " Windows ", " 131 ");

            Assert.Equal(Chrome, entry.Ja4);
            Assert.Equal("Chrome", entry.Name);
            Assert.Equal("Windows", entry.Platform);
            Assert.Equal("131", entry.Version);
            Assert.Equal("Chrome Windows 131", entry.Label);
        }

        [Theory]
        [InlineData(null, null, "Chrome")]
        [InlineData("", " ", "Chrome")]
        [InlineData("Windows", null, "Chrome Windows")]
        [InlineData(null, "131", "Chrome 131")]
        public void Entry_Label_Leaves_Out_What_Is_Not_Known(string? platform, string? version, string label)
        {
            var entry = new TlsClientEntry(Chrome, "Chrome", platform, version);

            Assert.Equal(label, entry.Label);
            Assert.Equal(string.IsNullOrWhiteSpace(platform) ? null : platform, entry.Platform);
            Assert.Equal(string.IsNullOrWhiteSpace(version) ? null : version, entry.Version);
        }

        [Fact]
        public void Entry_Refuses_What_Is_Not_A_Ja4_And_An_Empty_Name()
        {
            Assert.Throws<ArgumentException>(() => new TlsClientEntry("cd08e31494f9531f560d64c695473da9", "Chrome"));
            Assert.Throws<ArgumentException>(() => new TlsClientEntry(Chrome, "  "));
            Assert.Throws<ArgumentNullException>(() => new TlsClientEntry(null!, "Chrome"));
            Assert.Throws<ArgumentNullException>(() => new TlsClientEntry(Chrome, null!));
        }

        [Fact]
        public void Entries_Are_Compared_By_Content()
        {
            var entry = new TlsClientEntry(Chrome, "Chrome", "Windows", "131");

            Assert.Equal(entry, new TlsClientEntry(Chrome.ToUpperInvariant(), "chrome", "WINDOWS", "131"));
            Assert.Equal(entry.GetHashCode(), new TlsClientEntry(Chrome, "chrome", "WINDOWS", "131").GetHashCode());

            Assert.NotEqual(entry, new TlsClientEntry(Firefox, "Chrome", "Windows", "131"));
            Assert.NotEqual(entry, new TlsClientEntry(Chrome, "Edge", "Windows", "131"));
            Assert.NotEqual(entry, new TlsClientEntry(Chrome, "Chrome", "Android", "131"));
            Assert.NotEqual(entry, new TlsClientEntry(Chrome, "Chrome", "Windows", "132"));
            Assert.NotEqual(entry, new TlsClientEntry(Chrome, "Chrome", "Windows"));
        }

        [Theory]
        [InlineData("1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p")]
        [InlineData("1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        [InlineData("  1:65536,2:0;4:6291456,6:262144|15663105|0|m,a,s,p ")]
        public void Entry_Holds_Its_Http2_Fingerprint_In_One_Form_Whatever_Separates_The_Settings(string text)
        {
            var entry = new TlsClientEntry(Chrome, "Chrome", "Windows", "139", text);

            Assert.Equal(ChromiumH2, entry.H2Fingerprint);
            Assert.Equal("Chrome Windows 139", entry.Label);
        }

        [Theory]
        [InlineData("1:65536;2:0;4:6291456;6:262144;6858:727942238|15663105|0|m,a,s,p")]
        [InlineData("1:65536;2:0;60042:678860191;4:6291456;6:262144|15663105|0|m,a,s,p")]
        public void Entry_Leaves_Out_The_Setting_That_Changes_On_Each_Connection(string text)
        {
            // What Chrome for Testing 131 and 139 send: a setting 0x?a?a with a random value.
            var entry = new TlsClientEntry(Chrome, "Chrome", "Windows", "139", text);

            Assert.Equal(ChromiumH2, entry.H2Fingerprint);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        public void Entry_Without_Http2_Fingerprint_Has_None(string? text)
        {
            Assert.Null(new TlsClientEntry(Chrome, "Chrome", "Windows", "131", text).H2Fingerprint);
        }

        [Theory]
        [InlineData("1:65536")]
        [InlineData("1:65536;2:0|15663105|0")]
        [InlineData("1:65536;2:0|15663105|0|m,a,s")]
        [InlineData("chromium")]
        public void Entry_Refuses_What_Is_Not_An_Http2_Fingerprint(string text)
        {
            var exception = Assert.Throws<ArgumentException>(
                () => new TlsClientEntry(Chrome, "Chrome", "Windows", "131", text));

            Assert.Contains(text, exception.Message);
        }

        [Fact]
        public void Entries_With_Another_Http2_Fingerprint_Are_Different_Entries_Of_The_Same_Client()
        {
            var entry = new TlsClientEntry(Chrome, "Chrome", "Windows", "139", ChromiumH2);
            var same = new TlsClientEntry(Chrome, "chrome", "WINDOWS", "139", ChromiumH2.Replace(';', ','));
            var other = new TlsClientEntry(Chrome, "Chrome", "Windows", "139", FirefoxH2);
            var without = new TlsClientEntry(Chrome, "Chrome", "Windows", "139");

            Assert.Equal(entry, same);
            Assert.Equal(entry.GetHashCode(), same.GetHashCode());

            Assert.NotEqual(entry, other);
            Assert.NotEqual(entry, without);

            Assert.True(entry.NamesTheClientOf(other));
            Assert.True(entry.NamesTheClientOf(without));
            Assert.True(without.NamesTheClientOf(entry));
            Assert.False(entry.NamesTheClientOf(new TlsClientEntry(Chrome, "Chrome", "Windows", "140", ChromiumH2)));
            Assert.False(entry.NamesTheClientOf(new TlsClientEntry(Firefox, "Chrome", "Windows", "139", ChromiumH2)));
        }

        // ----- Text form -----

        [Fact]
        public void Parse_Reads_One_Entry_Per_Line()
        {
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;131\n" +
                $"{Firefox};Firefox\n");

            Assert.Equal(2, database.Entries.Count);
            Assert.Equal(new TlsClientEntry(Chrome, "Chrome", "Windows", "131"), database.Entries[0]);
            Assert.Equal(new TlsClientEntry(Firefox, "Firefox"), database.Entries[1]);
        }

        [Fact]
        public void Parse_Ignores_Comments_Empty_Lines_Line_Endings_And_Spaces()
        {
            var database = TlsClientDatabase.Parse(
                "# a comment\r\n" +
                "\r\n" +
                "   \r\n" +
                $"  {Chrome} ;  Chrome ; Windows ; 131  \r\n" +
                "   # another comment\r\n" +
                $"{Firefox};Firefox;;\r\n" +
                $"{Unknown};Some client;Linux");

            Assert.Equal(3, database.Entries.Count);
            Assert.Equal(new TlsClientEntry(Chrome, "Chrome", "Windows", "131"), database.Entries[0]);
            Assert.Equal(new TlsClientEntry(Firefox, "Firefox"), database.Entries[1]);
            Assert.Equal(new TlsClientEntry(Unknown, "Some client", "Linux"), database.Entries[2]);
        }

        [Fact]
        public void Parse_Reads_The_Http2_Fingerprint_Of_A_Line()
        {
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;139;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p\n" +
                $"{Firefox} ; Firefox ;;; 1:65536,2:0,4:131072,5:16384|12517377|0|m,p,a,s \n" +
                $"{Unknown};Some client;Linux;1;\n");

            Assert.Equal(3, database.Entries.Count);
            Assert.Equal(new TlsClientEntry(Chrome, "Chrome", "Windows", "139", ChromiumH2), database.Entries[0]);
            Assert.Equal(new TlsClientEntry(Firefox, "Firefox", null, null, FirefoxH2), database.Entries[1]);
            Assert.Equal(new TlsClientEntry(Unknown, "Some client", "Linux", "1"), database.Entries[2]);
            Assert.Null(database.Entries[2].H2Fingerprint);
        }

        [Fact]
        public void Parse_Ignores_The_Fields_After_The_Fifth_One()
        {
            // Room for what a later version adds to a line.
            var database = TlsClientDatabase.Parse($"{Chrome};Chrome;Windows;131;1:65536,2:0|15663105|0|m,a,s,p;more");

            Assert.Equal(
                new TlsClientEntry(Chrome, "Chrome", "Windows", "131", "1:65536;2:0|15663105|0|m,a,s,p"),
                Assert.Single(database.Entries));
        }

        [Fact]
        public void Parse_Refuses_An_Http2_Fingerprint_Written_With_The_Separator_Of_The_Fields_And_Says_How_To_Write_It()
        {
            // The text as other tools print it: the line is cut at each `;`
            var exception = Assert.Throws<FormatException>(() => TlsClientDatabase.Parse(
                $"# mine\n{Chrome};Chrome;Windows;139;{ChromiumH2}\n"));

            Assert.StartsWith("Line 2:", exception.Message);
            Assert.Contains("`1:65536`", exception.Message);
            Assert.Contains("separated by `,`", exception.Message);
        }

        [Fact]
        public void Parse_Of_Nothing_Is_An_Empty_Database()
        {
            Assert.Empty(TlsClientDatabase.Parse("").Entries);
            Assert.Empty(TlsClientDatabase.Parse("# only a comment\n\n").Entries);
            Assert.Empty(TlsClientDatabase.Empty.Entries);
        }

        [Theory]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862", 1)]
        [InlineData("# fine\nChrome;t13d1516h2_8daaf6152771_02713d6af862", 2)]
        [InlineData("\n\nt13d1516h2_8daaf6152771_02713d6af862;", 3)]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862;Chrome\ncd08e31494f9531f560d64c695473da9;Chrome", 2)]
        [InlineData("t13d1516h2_8daaf6152771_02713d6af862,Chrome,Windows", 1)]
        public void Parse_Refuses_A_Line_That_Is_Not_An_Entry_And_Says_Which(string text, int line)
        {
            var exception = Assert.Throws<FormatException>(() => TlsClientDatabase.Parse(text));

            Assert.StartsWith($"Line {line}:", exception.Message);
        }

        [Fact]
        public void Load_Reads_A_File()
        {
            var fileName = Path.Combine(Path.GetTempPath(), $"fluxzy-tls-clients-{Guid.NewGuid():N}.txt");

            File.WriteAllText(fileName, $"# mine\n{Chrome};Chrome;Windows;131\n");

            try {
                var database = TlsClientDatabase.Load(fileName);

                Assert.Equal(new TlsClientEntry(Chrome, "Chrome", "Windows", "131"), Assert.Single(database.Entries));
            }
            finally {
                File.Delete(fileName);
            }
        }

        // ----- Search -----

        [Fact]
        public void Find_Gives_Every_Client_Known_For_A_Fingerprint()
        {
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;131\n" +
                $"{Firefox};Firefox\n" +
                $"{Chrome};Edge;Windows;131\n");

            Assert.Equal(new[] { "Chrome", "Edge" }, database.Find(Chrome).Select(e => e.Name));
            Assert.Equal(new[] { "Firefox" }, database.Find(Firefox).Select(e => e.Name));
            Assert.Empty(database.Find(Unknown));
            Assert.Empty(database.Find("not a fingerprint"));
        }

        [Fact]
        public void Find_Does_Not_Depend_On_The_Case_Of_The_Fingerprint()
        {
            var database = TlsClientDatabase.Parse($"{Chrome.ToUpperInvariant()};Chrome");

            Assert.Single(database.Find(Chrome));
            Assert.Single(database.Find($" {Chrome.ToUpperInvariant()} "));
        }

        [Fact]
        public void Find_With_An_Http2_Fingerprint_Leaves_Out_The_Clients_Seen_With_Another_One()
        {
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;139;{ChromiumH2.Replace(';', ',')}\n" +
                $"{Chrome};Some client\n" +
                $"{Chrome};Other;;;{CurlH2.Replace(';', ',')}\n" +
                $"{Firefox};Firefox;;;{FirefoxH2.Replace(';', ',')}\n");

            Assert.Equal(new[] { "Chrome", "Some client", "Other" }, database.Find(Chrome).Select(e => e.Name));

            Assert.Equal(new[] { "Chrome", "Some client" }, database.Find(Chrome, ChromiumH2).Select(e => e.Name));
            Assert.Equal(new[] { "Some client", "Other" }, database.Find(Chrome, CurlH2).Select(e => e.Name));

            // The TLS stack of a known client under the HTTP/2 stack of another
            Assert.Equal(new[] { "Some client" }, database.Find(Chrome, FirefoxH2).Select(e => e.Name));
            Assert.Empty(database.Find(Firefox, ChromiumH2));
            Assert.Empty(database.Find(Firefox, "not a fingerprint"));

            Assert.Empty(database.Find(Unknown, ChromiumH2));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData(" ")]
        public void Find_Without_An_Http2_Fingerprint_Is_Find_On_The_Ja4_Alone(string? h2Fingerprint)
        {
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;139;{ChromiumH2.Replace(';', ',')}\n{Chrome};Some client\n");

            Assert.Equal(database.Find(Chrome), database.Find(Chrome, h2Fingerprint));
            Assert.Equal(2, database.Find(Chrome, h2Fingerprint).Count);
        }

        [Theory]
        [InlineData("1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        [InlineData(" 1:65536;2:0;4:6291456;6:262144|15663105|0|m,a,s,p ")]
        [InlineData("1:65536;2:0;4:6291456;6:262144;47658:2955684353|15663105|0|m,a,s,p")]
        public void Find_Reads_The_Http2_Fingerprint_As_An_Entry_Does(string h2Fingerprint)
        {
            var database = TlsClientDatabase.Parse($"{Chrome};Chrome;Windows;139;{ChromiumH2.Replace(';', ',')}");

            Assert.Single(database.Find(Chrome, h2Fingerprint));
        }

        [Fact]
        public void The_Same_Client_With_And_Without_Http2_Fingerprint_Is_Two_Entries()
        {
            // The second line names the client on its JA4 alone, which the first does not.
            var database = TlsClientDatabase.Parse(
                $"{Chrome};Chrome;Windows;139;{ChromiumH2.Replace(';', ',')}\n{Chrome};Chrome;Windows;139\n");

            Assert.Equal(2, database.Entries.Count);
            Assert.Single(database.Find(Chrome, CurlH2));
        }

        [Fact]
        public void An_Entry_Given_Twice_Is_Kept_Once()
        {
            var database = TlsClientDatabase.Parse($"{Chrome};Chrome\n{Chrome};chrome\n{Chrome};Chrome;Windows\n");

            Assert.Equal(2, database.Entries.Count);
            Assert.Equal(2, database.Find(Chrome).Count);
        }

        [Fact]
        public void With_Adds_Entries_And_Leaves_The_Original_Untouched()
        {
            var first = TlsClientDatabase.Parse($"{Chrome};Chrome");
            var second = TlsClientDatabase.Parse($"{Chrome};Edge\n{Firefox};Firefox\n{Chrome};Chrome");

            var both = first.With(second);
            var withEntry = first.With(new TlsClientEntry(Unknown, "Mine"));

            Assert.Equal(new[] { "Chrome", "Edge", "Firefox" }, both.Entries.Select(e => e.Name));
            Assert.Equal(new[] { "Chrome", "Edge" }, both.Find(Chrome).Select(e => e.Name));
            Assert.Equal(new[] { "Chrome", "Mine" }, withEntry.Entries.Select(e => e.Name));

            Assert.Single(first.Entries);
            Assert.Equal(3, second.Entries.Count);
        }

        // ----- Answer kept on the fingerprint -----

        [Fact]
        public void The_Answer_For_A_Fingerprint_Is_Computed_Once_For_A_Database()
        {
            var fingerprint = Captured("chrome");
            var database = TlsClientDatabase.Parse($"{fingerprint.Ja4};Chrome;Linux;158\n{fingerprint.Ja4};Chromium");

            var answer = database.Find(fingerprint);

            Assert.Same(answer, database.Find(fingerprint));
            Assert.Equal(new[] { "Chrome", "Chromium", "Chrome Linux 158" }, answer.Names);
            Assert.Equal(2, answer.Entries.Count);
        }

        [Fact]
        public void Another_Database_Gives_Its_Own_Answer_For_The_Same_Fingerprint()
        {
            var fingerprint = Captured("chrome");
            var first = TlsClientDatabase.Parse($"{fingerprint.Ja4};Chrome");
            var second = TlsClientDatabase.Parse($"{fingerprint.Ja4};Something else");

            Assert.Equal(new[] { "Chrome" }, first.Find(fingerprint).Names);
            Assert.Equal(new[] { "Something else" }, second.Find(fingerprint).Names);
            Assert.Equal(new[] { "Chrome" }, first.Find(fingerprint).Names);
            Assert.Empty(TlsClientDatabase.Empty.Find(fingerprint).Names);
        }

        // ----- The database shipped with fluxzy -----

        [Fact]
        public void BuiltIn_Is_Read_Once_And_Is_Not_Empty()
        {
            Assert.NotEmpty(TlsClientDatabase.BuiltIn.Entries);
            Assert.Same(TlsClientDatabase.BuiltIn, TlsClientDatabase.BuiltIn);
        }

        [Theory]
        [InlineData("chrome", "Chrome")]
        [InlineData("firefox", "Firefox")]
        [InlineData("curl-openssl", "curl")]
        [InlineData("openssl-s-client", "OpenSSL")]
        [InlineData("python-ssl", "Python")]
        [InlineData("node-tls", "Node.js")]
        [InlineData("java-jsse", "Java")]
        [InlineData("gnutls-cli", "GnuTLS")]
        public void BuiltIn_Names_The_Client_Of_Each_Capture(string capture, string name)
        {
            var answer = TlsClientDatabase.BuiltIn.Find(Captured(capture));

            Assert.Contains(name, answer.Names);
        }

        /// <summary>
        ///     One browser version, three ClientHello: started as it is, with its field trials
        ///     turned off, and its headless shell. The values are the ones a third-party
        ///     service gave for each.
        /// </summary>
        [Theory]
        [InlineData("t13d1518h2_8daaf6152771_4980c97edce0", "Chrome Linux 158")]
        [InlineData("t13d1517h2_8daaf6152771_cb7bf5808d99", "Chrome Linux 158")]
        [InlineData("t13d1516h2_8daaf6152771_806a8c22fdea", "Chrome Linux 158 (headless shell)")]
        public void BuiltIn_Names_Each_ClientHello_Of_Chrome_158(string ja4, string label)
        {
            // Among the clients of the fingerprint: the same Chrome on another platform can share it
            Assert.Contains(TlsClientDatabase.BuiltIn.Find(ja4), e => e.Name == "Chrome" && e.Label == label);
        }

        [Fact]
        public void BuiltIn_Gives_Both_Clients_That_Share_The_Fingerprint_Of_OpenSSL()
        {
            // Python's ssl module is OpenSSL with its defaults: the two cannot be told apart.
            var names = TlsClientDatabase.BuiltIn.Find(Captured("python-ssl")).Entries.Select(e => e.Name);

            Assert.Equal(new[] { "OpenSSL", "Python" }, names);
        }

        [Fact]
        public void BuiltIn_Does_Not_Name_A_Client_Run_With_Options_That_Are_Not_Its_Defaults()
        {
            // curl --tls-max 1.2 --http1.1
            Assert.Empty(TlsClientDatabase.BuiltIn.Find(Captured("curl-tls12-http11")).Entries);
        }

        public static TheoryData<string> ImpersonateProfiles
        {
            get
            {
                var data = new TheoryData<string>();

                foreach (var (profile, _) in ImpersonateConfigurationManager.Instance.GetConfigurations()) {
                    data.Add(profile.ToFlatName());
                }

                return data;
            }
        }

        [Theory]
        [MemberData(nameof(ImpersonateProfiles))]
        public void BuiltIn_Names_Every_Impersonation_Profile(string flatName)
        {
            var profile = ImpersonateProfile.Parse(flatName);
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(flatName)!;

            var ja4 = Ja4Of(configuration.NetworkSettings);
            var named = new TlsClientEntry(ja4, profile.Name, profile.Platform, profile.Version);

            var entry = Assert.Single(TlsClientDatabase.BuiltIn.Find(ja4), e => e.NamesTheClientOf(named));

            // What the database saw of the browser is what the profile sends
            if (entry.H2Fingerprint != null)
                Assert.Equal(entry.H2Fingerprint, configuration.H2Settings.ToH2Fingerprint().AkamaiText);
        }

        [Theory]
        [InlineData("Chrome_Windows_139", ChromiumH2)]
        [InlineData("Firefox_Windows_133", FirefoxH2)]
        [InlineData("Firefox_Windows_142", FirefoxH2)]
        public void BuiltIn_Names_An_Impersonation_Profile_On_Its_Http2_Fingerprint_Too(string flatName, string h2Fingerprint)
        {
            var profile = ImpersonateProfile.Parse(flatName);
            var configuration = ImpersonateConfigurationManager.Instance.LoadConfiguration(flatName)!;

            var ja4 = Ja4Of(configuration.NetworkSettings);
            var sent = configuration.H2Settings.ToH2Fingerprint().AkamaiText;

            Assert.Equal(h2Fingerprint, sent);

            Assert.Contains(
                new TlsClientEntry(ja4, profile.Name, profile.Platform, profile.Version, h2Fingerprint),
                TlsClientDatabase.BuiltIn.Find(ja4, sent));
        }

        /// <summary>
        ///     The values are the ones a third-party service gave for each client, with its JA4.
        /// </summary>
        [Theory]
        [InlineData("t13d1518h2_8daaf6152771_4980c97edce0", ChromiumH2, "Chrome Linux 158")]
        [InlineData("t13d1517h2_8daaf6152771_cb7bf5808d99", ChromiumH2, "Chrome Linux 158")]
        [InlineData("t13d1516h2_8daaf6152771_806a8c22fdea", ChromiumH2, "Chrome Linux 158 (headless shell)")]
        [InlineData("t13d1516h2_8daaf6152771_d8a2da3f94cd",
            "1:65536;2:0;4:6291456;6:262144;6794:1827553265|15663105|0|m,a,s,p", "Chrome Windows 139")]
        [InlineData("t13d1716h2_5b57614c22b0_eeeea6562960", FirefoxH2, "Firefox Windows 133")]
        [InlineData("t13d1717h2_5b57614c22b0_3cbfd9057e0d", FirefoxH2, "Firefox Windows 142")]
        [InlineData("t13d1517h2_8daaf6152771_3e9721a6796e", FirefoxH2, "Firefox Linux 160")]
        [InlineData("t13d3513h2_bfa337485184_8d7351bd871b", CurlH2, "curl Linux 8.21 (OpenSSL 4.0)")]
        public void BuiltIn_Names_A_Client_On_Both_Fingerprints(string ja4, string h2Fingerprint, string label)
        {
            Assert.Contains(
                TlsClientDatabase.BuiltIn.Find(ja4, h2Fingerprint),
                e => e.Label == label && e.H2Fingerprint != null);
        }

        [Theory]
        [InlineData("t13d1518h2_8daaf6152771_4980c97edce0", CurlH2)]
        [InlineData("t13d1518h2_8daaf6152771_4980c97edce0", FirefoxH2)]
        [InlineData("t13d1717h2_5b57614c22b0_3cbfd9057e0d", ChromiumH2)]
        [InlineData("t13d3513h2_bfa337485184_8d7351bd871b", ChromiumH2)]
        // What fluxzy sends when nothing else is asked
        [InlineData("t13d1518h2_8daaf6152771_4980c97edce0", "1:65536;2:0;4:6291456;6:262144|6225921|0|m,s,p,a")]
        public void BuiltIn_Does_Not_Name_The_Tls_Stack_Of_A_Client_Under_Another_Http2_Stack(
            string ja4, string h2Fingerprint)
        {
            Assert.NotEmpty(TlsClientDatabase.BuiltIn.Find(ja4));
            Assert.Empty(TlsClientDatabase.BuiltIn.Find(ja4, h2Fingerprint));
        }

        [Fact]
        public void BuiltIn_Gives_No_Http2_Fingerprint_To_A_Client_That_Does_Not_Offer_Http2()
        {
            // The ALPN part of a JA4 is "00" when the client offers no protocol, "h2" when HTTP/2 comes first.
            Assert.All(
                TlsClientDatabase.BuiltIn.Entries.Where(e => e.H2Fingerprint != null),
                e => Assert.Equal("h2", e.Ja4.Substring(8, 2)));
        }

        /// <summary>
        ///     JA4 of the ClientHello a profile describes, computed here from the specification and
        ///     not with the code under test. A profile lists the extensions without GREASE, and
        ///     the browsers they describe all send SNI, ALPN "h2" and TLS 1.3.
        /// </summary>
        private static string Ja4Of(ImpersonateNetworkSettings settings)
        {
            var parts = settings.Ja3FingerPrint.Split(',');
            var ciphers = parts[1].Split('-').Select(int.Parse).ToArray();
            var extensions = parts[2].Split('-').Select(int.Parse).ToArray();

            Assert.Contains(0, extensions);
            Assert.Contains(16, extensions);
            Assert.Contains(43, extensions);
            Assert.NotNull(settings.SignatureAlgorithms);

            var cipherList = string.Join(",", ciphers.Select(c => c.ToString("x4")).OrderBy(c => c, StringComparer.Ordinal));

            var extensionList = string.Join(",", extensions.Where(e => e != 0 && e != 16)
                                                           .Select(e => e.ToString("x4"))
                                                           .OrderBy(e => e, StringComparer.Ordinal));

            var signatureList = string.Join(",", settings.SignatureAlgorithms!.Select(s => s.ToString("x4")));

            return $"t13d{ciphers.Length:00}{extensions.Length:00}h2" +
                   $"_{Sha256Start(cipherList)}_{Sha256Start($"{extensionList}_{signatureList}")}";
        }

        private static string Sha256Start(string value)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value))).ToLowerInvariant()[..12];
        }

        private static TlsClientHelloFingerprint Captured(string name)
        {
            return ClientHelloCapturesTests.Fingerprint(ClientHelloCapturesTests.ReadCapture(name))!;
        }

        [Theory]
        [InlineData("Chrome", null, null, "t13d1516h2_8daaf6152771_02713d6af862;Chrome")]
        [InlineData("Chrome", "Windows", null, "t13d1516h2_8daaf6152771_02713d6af862;Chrome;Windows")]
        [InlineData("Chrome", "Windows", "131", "t13d1516h2_8daaf6152771_02713d6af862;Chrome;Windows;131")]
        [InlineData("curl", " ", "8.21 (OpenSSL 4.0)", "t13d1516h2_8daaf6152771_02713d6af862;curl;;8.21 (OpenSSL 4.0)")]
        public void An_Entry_Is_Written_As_The_Line_That_Reads_It_Back(
            string name, string? platform, string? version, string line)
        {
            var entry = new TlsClientEntry("t13d1516h2_8daaf6152771_02713d6af862", name, platform, version);

            Assert.Equal(line, entry.ToLine());
            Assert.Equal(entry, Assert.Single(TlsClientDatabase.Parse(entry.ToLine()).Entries));
        }

        [Theory]
        [InlineData("Chrome", "Windows", "139",
            "t13d1516h2_8daaf6152771_02713d6af862;Chrome;Windows;139;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        [InlineData("Chrome", "Windows", null,
            "t13d1516h2_8daaf6152771_02713d6af862;Chrome;Windows;;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        [InlineData("Chrome", null, null,
            "t13d1516h2_8daaf6152771_02713d6af862;Chrome;;;1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p")]
        public void An_Entry_With_An_Http2_Fingerprint_Is_Written_As_The_Line_That_Reads_It_Back(
            string name, string? platform, string? version, string line)
        {
            var entry = new TlsClientEntry("t13d1516h2_8daaf6152771_02713d6af862", name, platform, version, ChromiumH2);

            Assert.Equal(line, entry.ToLine());
            Assert.Equal(entry, Assert.Single(TlsClientDatabase.Parse(entry.ToLine()).Entries));
        }

        [Fact]
        public void BuiltIn_Entries_Are_Written_As_They_Are_Read()
        {
            var text = string.Join("\n", TlsClientDatabase.BuiltIn.Entries.Select(e => e.ToLine()));

            Assert.Equal(TlsClientDatabase.BuiltIn.Entries, TlsClientDatabase.Parse(text).Entries);
        }

        [Theory]
        [InlineData("Chrome;Edge", null, null)]
        [InlineData("Chrome", "Win\ndows", "131")]
        [InlineData("Chrome", "Windows", "131\r132")]
        [InlineData("Chrome", "Win;dows", null)]
        public void An_Entry_Cannot_Hold_What_A_Line_Cannot(string name, string? platform, string? version)
        {
            Assert.Throws<ArgumentException>(() =>
                new TlsClientEntry("t13d1516h2_8daaf6152771_02713d6af862", name, platform, version));
        }
    }
}
