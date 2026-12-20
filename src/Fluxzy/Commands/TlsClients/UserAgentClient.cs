// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Text.RegularExpressions;
using UAParser;

namespace Fluxzy.Cli.Commands.TlsClients
{
    /// <summary>
    /// The client a User-Agent header claims to be, with the fields of a TLS client entry.
    /// It is what the client says about itself, which nothing checks.
    /// </summary>
    internal sealed class UserAgentClient
    {
        private static readonly Parser Parser = Parser.GetDefault();

        // curl/8.21.0, python-requests/2.32.5, Java/25.0.1
        private static readonly Regex ProductToken = new(
            @"^(?<name>[A-Za-z][A-Za-z0-9._\-]*)/(?<version>[0-9]+(\.[0-9]+)?)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private UserAgentClient(string name, string? platform, string? version)
        {
            Name = name;
            Platform = platform;
            Version = version;
        }

        public string Name { get; }

        public string? Platform { get; }

        public string? Version { get; }

        /// <summary>
        /// Null when the header names no client
        /// </summary>
        public static UserAgentClient? TryRead(string userAgent)
        {
            if (string.IsNullOrWhiteSpace(userAgent)) {
                return null;
            }

            userAgent = userAgent.Trim();

            var clientInfo = Parser.Parse(userAgent);
            var platform = ReadPlatform(clientInfo.OS.Family);

            // What is not a browser starts with its name and its version, which says more
            // than the family it is filed under
            var productToken = userAgent.StartsWith("Mozilla/", StringComparison.OrdinalIgnoreCase)
                ? Match.Empty
                : ProductToken.Match(userAgent);

            if (productToken.Success) {
                return Create(productToken.Groups["name"].Value, platform, productToken.Groups["version"].Value);
            }

            return IsUnknown(clientInfo.UA.Family)
                ? null
                : Create(
                    clientInfo.UA.Family, platform,
                    string.IsNullOrWhiteSpace(clientInfo.UA.Major) ? null : clientInfo.UA.Major);
        }

        private static UserAgentClient? Create(string name, string? platform, string? version)
        {
            // What an entry cannot hold is not a name worth suggesting
            return name.AsSpan().IndexOfAny(';', '\r', '\n') >= 0 ? null : new UserAgentClient(name, platform, version);
        }

        private static bool IsUnknown(string? family)
        {
            return string.IsNullOrWhiteSpace(family) || string.Equals(family, "Other", StringComparison.Ordinal);
        }

        private static string? ReadPlatform(string? family)
        {
            if (IsUnknown(family)) {
                return null;
            }

            return family switch {
                "Mac OS X" => "macOS",
                "Ubuntu" or "Fedora" or "Debian" or "Red Hat" or "CentOS" or "SUSE" or "Arch Linux" => "Linux",
                _ => family
            };
        }
    }
}
