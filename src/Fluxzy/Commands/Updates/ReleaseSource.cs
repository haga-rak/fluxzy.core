// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Fluxzy.Cli.Commands.Updates
{
    /// <summary>
    /// Where the releases of the fluxzy CLI are published.
    /// </summary>
    internal sealed class ReleaseSource
    {
        public const string RepositoryUrl = "https://github.com/haga-rak/fluxzy.core";

        public const string NpmLatestUrl = "https://registry.npmjs.org/@fluxzy/cli/latest";

        private readonly HttpClient _client;

        public ReleaseSource(HttpClient client)
        {
            _client = client;
        }

        public static string GetAssetName(string version, string runtimeIdentifier)
        {
            return $"fluxzy-cli-{version}-{runtimeIdentifier}.zip";
        }

        public static string GetAssetUrl(string tag, string assetName)
        {
            return $"{RepositoryUrl}/releases/download/{tag}/{assetName}";
        }

        /// <summary>
        /// The latest release on GitHub. Read from the redirection of releases/latest, which
        /// unlike the REST API is not rate limited per IP address.
        /// </summary>
        public async Task<(string Tag, string Version)> GetLatestRelease(CancellationToken token)
        {
            var url = $"{RepositoryUrl}/releases/latest";

            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Send(request, token);

            var finalUrl = response.RequestMessage?.RequestUri?.AbsolutePath ?? string.Empty;
            const string marker = "/releases/tag/";
            var index = finalUrl.IndexOf(marker, StringComparison.Ordinal);

            if (index < 0) {
                throw new UpdateException($"Could not read the latest release from {url}");
            }

            var tag = Uri.UnescapeDataString(finalUrl.Substring(index + marker.Length).Trim('/'));
            var version = tag.StartsWith('v') ? tag.Substring(1) : tag;

            if (version.EndsWith("-cli", StringComparison.Ordinal)) {
                version = version.Substring(0, version.Length - "-cli".Length);
            }

            if (!Version.TryParse(version, out _)) {
                throw new UpdateException($"The latest release `{tag}` does not carry a version");
            }

            return (tag, version);
        }

        public async Task<string> GetLatestNpmVersion(CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, NpmLatestUrl);
            using var response = await Send(request, token);

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);

            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("version", out var version)
                && version.ValueKind == JsonValueKind.String
                && Version.TryParse(version.GetString(), out _)) {
                return version.GetString()!;
            }

            throw new UpdateException($"Could not read the latest version from {NpmLatestUrl}");
        }

        /// <summary>
        /// The sha256 published next to a release asset, as lower or upper case hexadecimal.
        /// </summary>
        public async Task<string> GetSha256(string assetUrl, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, assetUrl + ".sha256");
            using var response = await Send(request, token);

            var content = await response.Content.ReadAsStringAsync(token);
            var hash = content.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();

            if (hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit)) {
                throw new UpdateException($"{assetUrl}.sha256 does not hold a sha256");
            }

            return hash;
        }

        public async Task Download(string url, string destinationPath, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await Send(request, token);

            await using var destination = File.Create(destinationPath);
            await response.Content.CopyToAsync(destination, token);
        }

        private async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken token)
        {
            var url = request.RequestUri!;
            HttpResponseMessage response;

            try {
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            }
            catch (HttpRequestException e) {
                throw new UpdateException($"Could not reach {url.Host}: {e.Message}");
            }

            if (!response.IsSuccessStatusCode) {
                var statusCode = (int) response.StatusCode;

                response.Dispose();

                throw new UpdateException($"{url} answered {statusCode}");
            }

            return response;
        }
    }
}
