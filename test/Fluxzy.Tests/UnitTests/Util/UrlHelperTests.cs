// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using Fluxzy.Core;
using Fluxzy.Utils;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Util
{
    /// <summary>
    ///     The URL of a request, and the one case that has none: the CONNECT that opens a tunnel
    /// </summary>
    public class UrlHelperTests
    {
        [Theory]
        [InlineData("GET", "https", "www.example.com", "/", "https://www.example.com/")]
        [InlineData("GET", "http", "www.example.com:8080", "/a?b=c", "http://www.example.com:8080/a?b=c")]
        [InlineData("GET", "http", "www.example.com", "http://www.example.com/a", "http://www.example.com/a")]
        [InlineData("CONNECT", "http", "www.example.com:443", "www.example.com:443", "www.example.com:443")]
        [InlineData("connect", "http", "www.example.com:443", "www.example.com:443", "www.example.com:443")]
        [InlineData("CONNECT", "http", "httpbin.org:443", "httpbin.org:443", "httpbin.org:443")]
        [InlineData("CONNECT", "http", "[::1]:8443", "[::1]:8443", "[::1]:8443")]
        [InlineData("CONNECT", "http", "10.0.0.1:443", "10.0.0.1:443", "10.0.0.1:443")]
        // The CONNECT of a websocket over HTTP/2 (RFC 8441) has a path
        [InlineData("CONNECT", "https", "www.example.com", "/chat", "https://www.example.com/chat")]
        public void Full_Url(string method, string scheme, string authority, string path, string expected)
        {
            Assert.Equal(expected, UrlHelper.GetFullUrl(method, scheme, authority, path));
        }

        [Theory]
        [InlineData("CONNECT", "www.example.com:443", true)]
        [InlineData("connect", "www.example.com:443", true)]
        [InlineData("CONNECT", "/chat", false)]
        [InlineData("CONNECT", "https://www.example.com/", false)]
        [InlineData("GET", "/", false)]
        [InlineData("GET", "www.example.com:443", false)]
        public void Tunnel_Target(string method, string path, bool expected)
        {
            Assert.Equal(expected, UrlHelper.IsTunnelTarget(method, path));
        }

        [Fact]
        public void The_Full_Url_Of_A_Tunnel_Request_Is_Its_Target()
        {
            var header = new RequestHeader(
                "CONNECT www.example.com:443 HTTP/1.1\r\nHost: www.example.com:443\r\n\r\n".AsMemory(), false);

            Assert.Equal("www.example.com:443", header.GetFullUrl());
        }

        [Fact]
        public void The_Full_Url_Of_An_Archived_Tunnel_Request_Is_Its_Target()
        {
            var header = new RequestHeaderInfo("CONNECT", "http", "www.example.com:443", "www.example.com:443",
                Enumerable.Empty<HeaderFieldInfo>());

            Assert.Equal("www.example.com:443", header.GetFullUrl());
        }
    }
}
