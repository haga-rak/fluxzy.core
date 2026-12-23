// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;

namespace Fluxzy.Utils
{
    internal static class UrlHelper
    {
        public static bool IsAbsoluteHttpUrl(ReadOnlySpan<char> rawUrl)
        {
            return rawUrl.StartsWith("http://".AsSpan(), StringComparison.OrdinalIgnoreCase) ||
                   rawUrl.StartsWith("https://".AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        ///     True when the target of a request is an authority and not a path: the <c>host:port</c> of a
        ///     CONNECT that opens a tunnel (RFC 9112, 3.2.3). A CONNECT of HTTP/2 that carries a protocol
        ///     (RFC 8441) has a path and is not one of these.
        /// </summary>
        public static bool IsTunnelTarget(ReadOnlySpan<char> method, ReadOnlySpan<char> path)
        {
            return method.Equals("CONNECT".AsSpan(), StringComparison.OrdinalIgnoreCase)
                   && !path.StartsWith("/".AsSpan(), StringComparison.Ordinal)
                   && !IsAbsoluteHttpUrl(path);
        }

        /// <summary>
        ///     The URL of a request from its method, scheme, authority and target. The target of a tunnel is
        ///     returned as it is, <c>host:port</c>: it has no scheme and no path to make a URL with.
        /// </summary>
        public static string GetFullUrl(
            ReadOnlySpan<char> method, ReadOnlySpan<char> scheme, ReadOnlySpan<char> authority,
            ReadOnlySpan<char> path)
        {
            var stringPath = path.ToString();

            if (Uri.TryCreate(stringPath, UriKind.Absolute, out var uri) &&
                uri.Scheme.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return stringPath;

            if (IsTunnelTarget(method, path))
                return stringPath;

            return $"{scheme.ToString()}://{authority.ToString()}{stringPath}";
        }
    }
}
