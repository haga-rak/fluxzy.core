// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.TlsClients;
using Fluxzy.Core.ClientHello;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class TlsClientMergeTests : IDisposable
    {
        private const string Ja4A = "t13d1516h2_8daaf6152771_aaaaaaaaaaaa";
        private const string Ja4B = "t13d1516h2_8daaf6152771_bbbbbbbbbbbb";
        private const string Ja4C = "t13d1716h2_5b57614c22b0_cccccccccccc";

        private const string Chromium = "1:65536,2:0,4:6291456,6:262144|15663105|0|m,a,s,p";
        private const string Firefox = "1:65536,2:0,4:131072,5:16384|12517377|0|m,p,a,s";

        private static readonly string Content =
            "# Known clients\n" +
            "\n" +
            "# Chromium\n" +
            $"{Ja4A};Chrome;Windows;139;{Chromium}\n" +
            $"{Ja4A};Chrome;Linux;158;{Chromium}\n" +
            "\n" +
            "# Firefox\n" +
            $"{Ja4C};Firefox;Linux;160\n";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-tls-merge-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static TlsClientEntry Entry(string line)
        {
            return TlsClientDatabase.Parse(line).Entries.Single();
        }

        private static string Merge(string content, params string[] lines)
        {
            return TlsClientFileMerge.Merge(content, lines.Select(Entry), out _);
        }

        // ----- What is new -----

        [Theory]
        [InlineData("Chrome;Linux;159")]
        [InlineData("Chrome;Linux;171")]
        [InlineData("chrome;linux;158")]
        [InlineData("Chrome;Windows;140")]
        public void A_Later_Version_With_The_Fingerprints_Of_A_Line_Is_Not_Added(string client)
        {
            var result = TlsClientFileMerge.Merge(
                Content, new[] { Entry($"{Ja4A};{client};{Chromium}") }, out var merged);

            Assert.Empty(merged);
            Assert.Same(Content, result);
        }

        [Fact]
        public void A_Line_That_Tells_Less_Than_The_File_Is_Not_Added()
        {
            // A connection given up before its first request: the JA4 alone
            Assert.Same(Content, Merge(Content, $"{Ja4A};Chrome;Linux;159", $"{Ja4C};Firefox;Linux;161"));
        }

        [Fact]
        public void A_New_Ja4_Comes_After_The_Lines_Of_The_Same_Name_And_Platform()
        {
            var result = TlsClientFileMerge.Merge(
                Content, new[] { Entry($"{Ja4B};Chrome;Windows;143;{Chromium}") }, out var merged);

            Assert.Equal(
                "# Known clients\n" +
                "\n" +
                "# Chromium\n" +
                $"{Ja4A};Chrome;Windows;139;{Chromium}\n" +
                $"{Ja4B};Chrome;Windows;143;{Chromium}\n" +
                $"{Ja4A};Chrome;Linux;158;{Chromium}\n" +
                "\n" +
                "# Firefox\n" +
                $"{Ja4C};Firefox;Linux;160\n", result);

            var line = Assert.Single(merged);

            Assert.Equal("Chrome Windows 143", line.Entry.Label);
            Assert.Null(line.Completed);
        }

        [Fact]
        public void The_Ja4_Of_A_Line_With_Another_Http2_Fingerprint_Is_Another_Line()
        {
            var result = Merge(Content, $"{Ja4A};Chrome;Linux;159;{Firefox}");

            Assert.Contains(
                $"{Ja4A};Chrome;Linux;158;{Chromium}\n{Ja4A};Chrome;Linux;159;{Firefox}\n\n# Firefox\n", result);
        }

        [Fact]
        public void A_Platform_The_File_Does_Not_Have_Comes_After_The_Lines_Of_The_Same_Name()
        {
            var result = Merge(Content, $"{Ja4A};Chrome;macOS;158;{Chromium}");

            Assert.Contains(
                $"{Ja4A};Chrome;Linux;158;{Chromium}\n{Ja4A};Chrome;macOS;158;{Chromium}\n\n# Firefox\n", result);
        }

        [Theory]
        [InlineData("# clients\nLINE\n", "# clients\nLINE\nNEW\n")]
        [InlineData("# clients\nLINE", "# clients\nLINE\nNEW\n")]
        [InlineData("# clients\nLINE\n\n\n", "# clients\nLINE\nNEW\n\n\n")]
        [InlineData("# clients\r\nLINE\r\n", "# clients\r\nLINE\r\nNEW\r\n")]
        [InlineData("", "NEW\n")]
        [InlineData("\n", "NEW\n\n")]
        public void A_Name_The_File_Does_Not_Have_Comes_At_The_End_Which_Keeps_Its_Line_Endings(
            string content, string expected)
        {
            var line = $"{Ja4C};Firefox;Linux;160";
            var added = $"{Ja4A};Chrome;Linux;158;{Chromium}";

            Assert.Equal(
                expected.Replace("LINE", line).Replace("NEW", added),
                Merge(content.Replace("LINE", line), added));
        }

        [Fact]
        public void The_Fingerprints_Of_A_Client_Under_Another_Name_Are_Added()
        {
            var result = Merge(Content, $"{Ja4A};Edge;Windows;139;{Chromium}");

            Assert.EndsWith($"{Ja4C};Firefox;Linux;160\n{Ja4A};Edge;Windows;139;{Chromium}\n", result);
        }

        // ----- What completes a line -----

        [Fact]
        public void A_Line_Takes_The_Place_Of_The_One_Of_The_Same_Client_Without_Http2_Fingerprint()
        {
            var result = TlsClientFileMerge.Merge(
                Content, new[] { Entry($"{Ja4C};Firefox;Linux;160;{Firefox}") }, out var merged);

            Assert.Equal(Content.Replace($"{Ja4C};Firefox;Linux;160", $"{Ja4C};Firefox;Linux;160;{Firefox}"), result);

            var line = Assert.Single(merged);

            Assert.Equal(new TlsClientEntry(Ja4C, "Firefox", "Linux", "160"), line.Completed);
            Assert.NotNull(line.Entry.H2Fingerprint);
        }

        [Fact]
        public void The_Line_Of_Another_Version_Without_Http2_Fingerprint_Is_Left_As_It_Is()
        {
            // What Firefox 161 sends over HTTP/2 was not seen with Firefox 160
            var result = Merge(Content, $"{Ja4C};Firefox;Linux;161;{Firefox}");

            Assert.EndsWith($"{Ja4C};Firefox;Linux;160\n{Ja4C};Firefox;Linux;161;{Firefox}\n", result);
        }

        // ----- Several entries -----

        [Fact]
        public void Entries_Are_Compared_With_The_File_And_With_Each_Other()
        {
            var result = TlsClientFileMerge.Merge(Content, new[] {
                Entry($"{Ja4B};Chrome;Linux;159;{Chromium}"),
                Entry($"{Ja4B};Chrome;Linux;159;{Chromium}"),
                Entry($"{Ja4B};Chrome;Linux;160;{Chromium}"),
                Entry($"{Ja4A};Chrome;Linux;160;{Chromium}"),
                Entry($"{Ja4B};Firefox;Linux;161;{Firefox}")
            }, out var merged);

            Assert.Equal(new[] { "Chrome Linux 159", "Firefox Linux 161" }, merged.Select(m => m.Entry.Label));

            // What was added is read back, and adds nothing the second time
            Assert.Equal(TlsClientDatabase.Parse(Content).Entries.Count + 2, TlsClientDatabase.Parse(result).Entries.Count);
            Assert.Same(result, Merge(result, $"{Ja4B};Chrome;Linux;170;{Chromium}", $"{Ja4B};Firefox;Linux;170;{Firefox}"));
        }

        [Fact]
        public void The_File_Shipped_With_Fluxzy_Has_Nothing_To_Take_From_Itself()
        {
            using var stream = typeof(TlsClientDatabase).Assembly.GetManifestResourceStream(
                "Fluxzy.Resources.TlsClients.txt")!;

            using var reader = new StreamReader(stream);

            var content = reader.ReadToEnd();

            var result = TlsClientFileMerge.Merge(content, TlsClientDatabase.BuiltIn.Entries, out var merged);

            Assert.Empty(merged);
            Assert.Same(content, result);
        }

        [Fact]
        public void A_File_With_A_Line_That_Is_Not_An_Entry_Is_Refused_With_The_Line()
        {
            var exception = Assert.Throws<FormatException>(
                () => Merge("# clients\n\nnot an entry\n", $"{Ja4A};Chrome"));

            Assert.StartsWith("Line 3:", exception.Message);
        }

        // ----- The command -----

        private string WriteFile(string name, string content)
        {
            var path = Path.Combine(_directory.FullName, name);

            File.WriteAllText(path, content);

            return path;
        }

        [Fact]
        public async Task Merge_Adds_The_New_Lines_Of_Several_Files_And_Prints_Them()
        {
            var into = WriteFile("clients.txt", Content);

            var linux = WriteFile(
                "linux.txt", $"{Ja4A};Chrome;Linux;159;{Chromium}\n{Ja4C};Firefox;Linux;160;{Firefox}\n");

            var windows = WriteFile("windows.txt", $"# measured\n{Ja4B};Chrome;Windows;143;{Chromium}\n");

            var (exitCode, output, error) = await TlsClientCommand.Run("merge", linux, windows, "--into", into);

            Assert.Equal(0, exitCode);

            Assert.Equal(new[] {
                $"{Ja4C};Firefox;Linux;160;{Firefox}",
                $"{Ja4B};Chrome;Windows;143;{Chromium}"
            }, TlsClientCommand.Lines(output));

            Assert.Contains("1 line(s) added to clients.txt, 1 completed", error);

            Assert.Equal(
                Content.Replace($"{Ja4C};Firefox;Linux;160", $"{Ja4C};Firefox;Linux;160;{Firefox}")
                       .Replace(
                           $"{Ja4A};Chrome;Windows;139;{Chromium}\n",
                           $"{Ja4A};Chrome;Windows;139;{Chromium}\n{Ja4B};Chrome;Windows;143;{Chromium}\n"),
                await File.ReadAllTextAsync(into));

            // Nothing is left to add
            var writtenAt = File.GetLastWriteTimeUtc(into);

            var (again, nothing, said) = await TlsClientCommand.Run("merge", linux, windows, "--into", into);

            Assert.Equal(0, again);
            Assert.Equal(string.Empty, nothing);
            Assert.Contains("Nothing new for clients.txt", said);
            Assert.Equal(writtenAt, File.GetLastWriteTimeUtc(into));
        }

        [Fact]
        public async Task Merge_As_Json_Tells_What_A_Line_Completes()
        {
            var into = WriteFile("clients.txt", Content);

            var measured = WriteFile(
                "measured.txt", $"{Ja4C};Firefox;Linux;160;{Firefox}\n{Ja4B};Chrome;Linux;159;{Chromium}\n");

            var (_, output, _) = await TlsClientCommand.Run("merge", measured, "--into", into, "--json");

            var lines = JsonDocument.Parse(output).RootElement.EnumerateArray().ToList();

            Assert.Equal(2, lines.Count);

            Assert.Equal($"{Ja4C};Firefox;Linux;160;{Firefox}", lines[0].GetProperty("line").GetString());
            Assert.Equal($"{Ja4C};Firefox;Linux;160", lines[0].GetProperty("completes").GetString());
            // As the filter and a capture give it
            Assert.Equal(
                "1:65536;2:0;4:131072;5:16384|12517377|0|m,p,a,s", lines[0].GetProperty("h2Fingerprint").GetString());

            Assert.Equal("Chrome", lines[1].GetProperty("name").GetString());
            Assert.Equal("159", lines[1].GetProperty("version").GetString());
            Assert.False(lines[1].TryGetProperty("completes", out _));
        }

        [Fact]
        public async Task Merge_Creates_The_File_It_Adds_To()
        {
            var into = Path.Combine(_directory.FullName, "sub", "clients.txt");
            var measured = WriteFile("measured.txt", $"{Ja4A};Chrome;Linux;158;{Chromium}\n");

            var (exitCode, _, _) = await TlsClientCommand.Run("merge", measured, "--into", into);

            Assert.Equal(0, exitCode);
            Assert.Equal($"{Ja4A};Chrome;Linux;158;{Chromium}\n", await File.ReadAllTextAsync(into));
        }

        [Fact]
        public async Task Merge_Refuses_A_File_That_Is_Not_Valid_And_Leaves_The_Other_Untouched()
        {
            var into = WriteFile("clients.txt", Content);
            var good = WriteFile("good.txt", $"{Ja4B};Chrome;Linux;159;{Chromium}\n");
            var bad = WriteFile("bad.txt", $"{Ja4B};Chrome;Linux;159;1:65536;2:0|15663105|0|m,a,s,p\n");

            var (exitCode, output, error) = await TlsClientCommand.Run("merge", good, bad, "--into", into);

            Assert.Equal(1, exitCode);
            Assert.Equal(string.Empty, output);
            Assert.Contains("bad.txt, Line 1", error);
            Assert.Equal(Content, await File.ReadAllTextAsync(into));

            var (missingExitCode, _, missingError) = await TlsClientCommand.Run(
                "merge", Path.Combine(_directory.FullName, "missing.txt"), "--into", into);

            Assert.Equal(1, missingExitCode);
            Assert.Contains("missing.txt", missingError);

            var notValid = WriteFile("not-valid.txt", "# clients\nnot an entry\n");

            var (intoExitCode, _, intoError) = await TlsClientCommand.Run("merge", good, "--into", notValid);

            Assert.Equal(1, intoExitCode);
            Assert.Contains("Line 2", intoError);
        }
    }
}
