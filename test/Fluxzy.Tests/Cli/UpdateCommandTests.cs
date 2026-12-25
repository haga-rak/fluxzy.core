// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands;
using Fluxzy.Cli.Commands.Updates;
using Fluxzy.Core;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class UpdateCommandTests : IDisposable
    {
        private const string Rid = "test-x64";

        private const string ExecutableName = "fluxzy";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-update-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        [Theory]
        [InlineData("/usr/local/lib/node_modules/@fluxzy/cli/node_modules/@fluxzy/cli-linux-x64/bin/", "Npm")]
        [InlineData(@"C:\Users\me\AppData\Roaming\npm\node_modules\@fluxzy\cli-win32-x64\bin\", "Npm")]
        [InlineData(@"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Fluxzy.Fluxzy_Microsoft.Winget.Source_8wekyb3d8bbwe\", "Winget")]
        [InlineData("/opt/homebrew/Cellar/fluxzy/1.39.53.45682/libexec/", "Homebrew")]
        [InlineData("/home/linuxbrew/.linuxbrew/Cellar/fluxzy/1.39.53.45682/libexec/", "Homebrew")]
        [InlineData("/somewhere/else/", "Unknown")]
        public void Detect_Channel_From_Install_Directory(string baseDirectory, string expected)
        {
            var channel = InstallChannelDetector.Detect(baseDirectory, baseDirectory + "fluxzy", Environment());

            Assert.Equal(expected, channel.ToString());
        }

        [Fact]
        public void Detect_Standalone_When_App_Host_Is_In_Install_Directory()
        {
            var install = CreateInstall("1.0");

            Assert.Equal(InstallChannel.Standalone, InstallChannelDetector.Detect(
                install, Path.Combine(install, ExecutableName), Environment()));

            // dotnet fluxzy.dll
            Assert.Equal(InstallChannel.Unknown, InstallChannelDetector.Detect(
                install, "/usr/share/dotnet/dotnet", Environment()));
        }

        [Fact]
        public void Detect_Declared_Channel_And_Container_First()
        {
            var install = CreateInstall("1.0");
            var processPath = Path.Combine(install, ExecutableName);

            Assert.Equal(InstallChannel.Npm, InstallChannelDetector.Detect(
                install, processPath, Environment((InstallChannelDetector.ChannelVariable, "npm"))));

            Assert.Equal(InstallChannel.Standalone, InstallChannelDetector.Detect(
                install, processPath, Environment((InstallChannelDetector.ChannelVariable, "nonsense"))));

            Assert.Equal(InstallChannel.Container, InstallChannelDetector.Detect(
                install, processPath, Environment(
                    (InstallChannelDetector.ChannelVariable, "npm"), ("FLUXZY_CONTAINERIZED", "1"))));
        }

        [Theory]
        [InlineData("1.39.54.1", "1.39.53.45682", true)]
        [InlineData("1.39.53.45682", "1.39.53.45682", false)]
        [InlineData("1.39.53.45682", "1.40.0.1", false)]
        [InlineData("1.39.53", "1.39.53.45682", false)]
        [InlineData("1.39.54", "1.39.53.45682", true)]
        [InlineData("not-a-version", "1.39.53.45682", false)]
        public void Compare_On_The_Parts_The_Channel_Publishes(string latest, string current, bool expected)
        {
            Assert.Equal(expected, UpdateCommandBuilder.IsNewer(latest, Version.Parse(current)));
        }

        [Fact]
        public async Task Check_Standalone_Reports_Without_Touching_Files()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0"));

            var (exitCode, output, _) = await Update(StandaloneContext(install, handler), "--check", "--json");

            Assert.Equal(0, exitCode);

            using var json = JsonDocument.Parse(output);

            Assert.Equal("standalone", json.RootElement.GetProperty("channel").GetString());
            Assert.Equal("1.0.0.0", json.RootElement.GetProperty("currentVersion").GetString());
            Assert.Equal("2.0.0.0", json.RootElement.GetProperty("latestVersion").GetString());
            Assert.True(json.RootElement.GetProperty("updateAvailable").GetBoolean());
            Assert.False(json.RootElement.GetProperty("updated").GetBoolean());

            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
            Assert.DoesNotContain(handler.Requests, r => r.Contains("/download/"));
        }

        [Fact]
        public async Task Standalone_Up_To_Date_Does_Nothing()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("1.0.0.0", CreateArchive("2.0"));

            var (exitCode, output, _) = await Update(StandaloneContext(install, handler));

            Assert.Equal(0, exitCode);
            Assert.Contains("up to date", output);
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
        }

        [Fact]
        public async Task Standalone_Replaces_Files_And_Leaves_Nothing_Behind()
        {
            var install = CreateInstall("1.0");

            File.WriteAllText(Path.Combine(install, "user-file.txt"), "mine");

            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0", ("sub/added.dll", "added")));

            var (exitCode, output, error) = await Update(StandaloneContext(install, handler));

            Assert.True(exitCode == 0, error);
            Assert.Contains("Updated fluxzy 1.0.0.0 -> 2.0.0.0", output);

            Assert.Equal("2.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
            Assert.Equal("2.0", File.ReadAllText(Path.Combine(install, "fluxzy.dll")));
            Assert.Equal("added", File.ReadAllText(Path.Combine(install, "sub", "added.dll")));
            Assert.Equal("mine", File.ReadAllText(Path.Combine(install, "user-file.txt")));

            Assert.Empty(Directory.GetDirectories(install, ".fluxzy-*"));

            if (!OperatingSystem.IsWindows()) {
                Assert.True(File.GetUnixFileMode(Path.Combine(install, ExecutableName))
                                .HasFlag(UnixFileMode.UserExecute));
            }
        }

        [Fact]
        public async Task Standalone_Rejects_Archive_With_Wrong_Hash()
        {
            var install = CreateInstall("1.0");

            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0")) {
                Sha256 = new string('0', 64)
            };

            var (exitCode, _, error) = await Update(StandaloneContext(install, handler));

            Assert.Equal(1, exitCode);
            Assert.Contains("corrupted", error);
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
            Assert.Empty(Directory.GetDirectories(install, ".fluxzy-*"));
        }

        [Fact]
        public async Task Standalone_Restores_Previous_Version_When_New_One_Does_Not_Start()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0", ("added.dll", "added")));

            var context = StandaloneContext(install, handler, smokeTest: _ => false);

            var (exitCode, _, error) = await Update(context);

            Assert.Equal(1, exitCode);
            Assert.Contains("previous version was restored", error);

            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, "fluxzy.dll")));
            Assert.False(File.Exists(Path.Combine(install, "added.dll")));
            Assert.Empty(Directory.GetDirectories(install, ".fluxzy-*"));
        }

        [Fact]
        public async Task Standalone_Fails_When_Release_Is_Not_Reachable()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0")) { Fail = true };

            var (exitCode, _, error) = await Update(StandaloneContext(install, handler));

            Assert.Equal(1, exitCode);
            Assert.Contains("answered 500", error);
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
        }

        [Fact]
        public void Clean_Leftovers_Only_Removes_Committed_Backups()
        {
            var install = CreateInstall("1.0");
            var committed = Directory.CreateDirectory(Path.Combine(install, StandaloneUpdater.BackupPrefix + "a"));
            var pending = Directory.CreateDirectory(Path.Combine(install, StandaloneUpdater.BackupPrefix + "b"));

            File.WriteAllText(Path.Combine(committed.FullName, "fluxzy.dll"), "old");
            File.WriteAllText(Path.Combine(committed.FullName, StandaloneUpdater.CommittedMarker), "");
            File.WriteAllText(Path.Combine(pending.FullName, "fluxzy.dll"), "old");

            StandaloneUpdater.CleanLeftovers(install);

            Assert.False(Directory.Exists(committed.FullName));
            Assert.True(Directory.Exists(pending.FullName));
        }

        [Fact]
        public async Task Unknown_Install_Is_Left_Untouched()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0"));

            var context = new UpdateContext {
                BaseDirectory = install,
                ProcessPath = "/usr/share/dotnet/dotnet",
                CurrentVersion = new Version(1, 0, 0, 0),
                CreateHttpHandler = () => handler
            };

            var (exitCode, _, error) = await Update(context);

            Assert.Equal(1, exitCode);
            Assert.Contains("Cannot tell how this fluxzy was installed", error);
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));

            var (checkExitCode, checkOutput, _) = await Update(context, "--check");

            Assert.Equal(0, checkExitCode);
            Assert.Contains("fluxzy 2.0.0.0 is available", checkOutput);
        }

        [Fact]
        public async Task Npm_Compares_With_Registry_And_Never_Replaces_Files()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("9.9.9.9", CreateArchive("9.9")) { NpmVersion = "1.39.54" };

            var context = new UpdateContext {
                BaseDirectory = install,
                ProcessPath = Path.Combine(install, ExecutableName),
                CurrentVersion = new Version(1, 39, 53, 45682),
                CreateHttpHandler = () => handler
            };

            var environment = Environment((InstallChannelDetector.ChannelVariable, "npm"));

            var (checkExitCode, checkOutput, _) = await Update(context, environment, "--check", "-j");

            Assert.Equal(0, checkExitCode);

            using var json = JsonDocument.Parse(checkOutput);

            Assert.Equal("npm", json.RootElement.GetProperty("channel").GetString());
            Assert.Equal("1.39.54", json.RootElement.GetProperty("latestVersion").GetString());
            Assert.True(json.RootElement.GetProperty("updateAvailable").GetBoolean());

            var (exitCode, _, error) = await Update(context, environment);

            Assert.Equal(1, exitCode);
            Assert.Contains("npm install -g @fluxzy/cli@latest", error);
            Assert.Equal("1.0", File.ReadAllText(Path.Combine(install, ExecutableName)));
            Assert.DoesNotContain(handler.Requests, r => r.Contains("github.com"));
        }

        [Fact]
        public async Task Homebrew_Upgrades_Through_Brew_When_Outdated()
        {
            var commands = new List<string>();

            var context = new UpdateContext {
                BaseDirectory = "/nowhere/Cellar/fluxzy/1.0.0.0/libexec/",
                ProcessPath = "/nowhere/bin/fluxzy",
                CurrentVersion = new Version(1, 0, 0, 0),
                CreateHttpHandler = () => new FakeReleases("9.9.9.9", Array.Empty<byte>()) { Fail = true },
                Capture = (file, args) => {
                    commands.Add($"{file} {string.Join(' ', args)}");

                    return new CapturedRun(0, args[0] == "outdated"
                        ? """{"formulae":[{"name":"haga-rak/fluxzy/fluxzy","installed_versions":["1.0.0.0"],"current_version":"2.0.0.0"}],"casks":[]}"""
                        : string.Empty, string.Empty);
                },
                RunAttached = (file, args, _) => {
                    commands.Add($"{file} {string.Join(' ', args)}");

                    return 0;
                }
            };

            var (checkExitCode, checkOutput, _) = await Update(context, "--check");

            Assert.Equal(0, checkExitCode);
            Assert.Contains("fluxzy 2.0.0.0 is available", checkOutput);
            Assert.DoesNotContain(commands, c => c.Contains("upgrade"));

            var (exitCode, output, _) = await Update(context);

            Assert.Equal(0, exitCode);
            Assert.Contains("Updated fluxzy 1.0.0.0 -> 2.0.0.0", output);
            Assert.Equal("brew upgrade fluxzy", commands.Last());
        }

        [Fact]
        public async Task Homebrew_Up_To_Date_Does_Not_Upgrade()
        {
            var upgraded = false;

            var context = new UpdateContext {
                BaseDirectory = "/nowhere/Cellar/fluxzy/1.0.0.0/libexec/",
                ProcessPath = "/nowhere/bin/fluxzy",
                CurrentVersion = new Version(1, 0, 0, 0),
                Capture = (_, _) => new CapturedRun(0, """{"formulae":[],"casks":[]}""", string.Empty),
                RunAttached = (_, _, _) => {
                    upgraded = true;

                    return 0;
                }
            };

            var (exitCode, output, _) = await Update(context);

            Assert.Equal(0, exitCode);
            Assert.Contains("up to date (homebrew)", output);
            Assert.False(upgraded);
        }

        [Fact]
        public async Task Winget_Hands_Over_To_Winget_Once_Exited()
        {
            var detached = new List<string>();

            var context = new UpdateContext {
                BaseDirectory = @"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Fluxzy.Fluxzy_x\",
                ProcessPath = @"C:\Users\me\AppData\Local\Microsoft\WinGet\Packages\Fluxzy.Fluxzy_x\fluxzy.exe",
                ProcessId = 4242,
                CurrentVersion = new Version(1, 0, 0, 0),
                Capture = (_, _) => new CapturedRun(0, "localized table", string.Empty),
                StartDetached = (file, args) => detached.Add($"{file} {string.Join(' ', args)}")
            };

            var (checkExitCode, checkOutput, _) = await Update(context, "--check");

            Assert.Equal(0, checkExitCode);
            Assert.Contains("A newer fluxzy is available", checkOutput);
            Assert.Empty(detached);

            var (exitCode, output, _) = await Update(context, "--json");

            Assert.Equal(0, exitCode);

            using var json = JsonDocument.Parse(output);

            Assert.True(json.RootElement.GetProperty("handedOver").GetBoolean());
            Assert.False(json.RootElement.GetProperty("updated").GetBoolean());

            var command = Assert.Single(detached);

            Assert.Contains("Wait-Process -Id 4242", command);
            Assert.Contains("winget upgrade --id Fluxzy.Fluxzy --exact", command);
        }

        [Fact]
        public async Task Container_Is_Refused()
        {
            var install = CreateInstall("1.0");
            var handler = new FakeReleases("2.0.0.0", CreateArchive("2.0"));

            var (exitCode, _, error) = await Update(StandaloneContext(install, handler),
                Environment(("FLUXZY_CONTAINERIZED", "true")));

            Assert.Equal(1, exitCode);
            Assert.Contains("container", error);
            Assert.Empty(handler.Requests);
        }

        private static DictionaryEnvironmentProvider Environment(params (string Name, string Value)[] variables)
        {
            return new DictionaryEnvironmentProvider(variables.ToDictionary(v => v.Name, v => v.Value));
        }

        private static Task<(int ExitCode, string StandardOutput, string StandardError)> Update(
            UpdateContext context, params string[] args)
        {
            return Update(context, Environment(), args);
        }

        private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Update(
            UpdateContext context, EnvironmentProvider environment, params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, null);

            var command = new UpdateCommandBuilder(context).Build(environment, CancellationToken.None);
            var exitCode = await command.InvokeAsync(args, console);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        private UpdateContext StandaloneContext(
            string install, HttpMessageHandler handler, Func<string, bool>? smokeTest = null)
        {
            return new UpdateContext {
                BaseDirectory = install,
                ProcessPath = Path.Combine(install, ExecutableName),
                CurrentVersion = new Version(1, 0, 0, 0),
                RuntimeIdentifier = Rid,
                CreateHttpHandler = () => handler,
                SmokeTest = smokeTest ?? (path => File.ReadAllText(path) == "2.0")
            };
        }

        private string CreateInstall(string content)
        {
            var install = Directory.CreateDirectory(
                Path.Combine(_directory.FullName, Guid.NewGuid().ToString("N"))).FullName;

            File.WriteAllText(Path.Combine(install, ExecutableName), content);
            File.WriteAllText(Path.Combine(install, "fluxzy.dll"), content);

            if (!OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(Path.Combine(install, ExecutableName),
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            return install + Path.DirectorySeparatorChar;
        }

        private static byte[] CreateArchive(string content, params (string Path, string Content)[] extraFiles)
        {
            using var stream = new MemoryStream();

            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true)) {
                var files = new[] { (Path: ExecutableName, Content: content), (Path: "fluxzy.dll", Content: content) }
                    .Concat(extraFiles);

                foreach (var (path, fileContent) in files) {
                    using var writer = new StreamWriter(archive.CreateEntry(path).Open());

                    writer.Write(fileContent);
                }
            }

            return stream.ToArray();
        }

        /// <summary>
        /// Answers as github.com and the npm registry do for one release
        /// </summary>
        private sealed class FakeReleases : HttpMessageHandler
        {
            private readonly byte[] _archive;
            private readonly string _version;

            public FakeReleases(string version, byte[] archive)
            {
                _version = version;
                _archive = archive;
                Sha256 = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
            }

            public string Sha256 { get; init; }

            public string NpmVersion { get; init; } = "1.0.0";

            public bool Fail { get; init; }

            public List<string> Requests { get; } = new();

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var url = request.RequestUri!.ToString();

                Requests.Add(url);

                var tag = $"v{_version}";
                var asset = $"{ReleaseSource.RepositoryUrl}/releases/download/{tag}/fluxzy-cli-{_version}-{Rid}.zip";

                var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };

                if (Fail) {
                    response.StatusCode = HttpStatusCode.InternalServerError;
                }
                else if (url == $"{ReleaseSource.RepositoryUrl}/releases/latest") {
                    // As after the redirection to the tag of the latest release
                    response.RequestMessage = new HttpRequestMessage(HttpMethod.Head,
                        $"{ReleaseSource.RepositoryUrl}/releases/tag/{tag}");
                }
                else if (url == ReleaseSource.NpmLatestUrl) {
                    response.Content = new StringContent($$"""{"name":"@fluxzy/cli","version":"{{NpmVersion}}"}""");
                }
                else if (url == asset) {
                    response.Content = new ByteArrayContent(_archive);
                }
                else if (url == asset + ".sha256") {
                    response.Content = new StringContent(Sha256);
                }
                else {
                    response.StatusCode = HttpStatusCode.NotFound;
                }

                return Task.FromResult(response);
            }
        }
    }
}
