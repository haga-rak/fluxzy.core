// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Threading.Tasks;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Tests._Fixtures;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Xunit;

namespace Fluxzy.Tests.Cases;

/// <summary>
///     A message without a body whose header block does not fit in one HTTP/2 frame must
///     still end its stream. END_STREAM was put on the last CONTINUATION frame, where it
///     does not exist, so the peer kept waiting for a body.
/// </summary>
public class H2SplitHeaderBlockTests
{
    private const int HeaderCount = 40;
    private const int HeaderValueLength = 1000;

    /// <summary>
    ///     The remote reads the request body to its end before it answers: it can only
    ///     answer when fluxzy has ended the stream.
    /// </summary>
    [Fact]
    public async Task Request_WithoutBody_LargeHeaders_EndsTheStream()
    {
        var values = CreateValues();

        await using var host = await InProcessHost.Create(app =>
        {
            app.MapGet("/drain", async (HttpContext ctx) =>
            {
                await ctx.Request.Body.CopyToAsync(Stream.Null);

                var received = Enumerable.Range(0, HeaderCount)
                                         .Count(i => ctx.Request.Headers[HeaderName(i)] == values[i]);

                return Results.Ok(received);
            });
        }, suppressLogging: true, protocols: HttpProtocols.Http2, configureKestrel: k =>
        {
            k.Limits.MaxRequestHeadersTotalSize = 256 * 1024;
            k.Limits.MaxRequestHeaderCount = 200;
        });

        var setting = FluxzySetting.CreateLocalRandomPort();
        setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

        await using var proxy = new Proxy(setting);
        var proxyEndPoint = proxy.Run().First();

        using var client = Socks5ClientFactory.Create(proxyEndPoint);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{host.BaseUrl}/drain");

        for (var i = 0; i < HeaderCount; i++) {
            request.Headers.TryAddWithoutValidation(HeaderName(i), values[i]);
        }

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HeaderCount.ToString(), body);
    }

    /// <summary>
    ///     The client reads the response to its end: it only returns when fluxzy has
    ///     ended the stream.
    /// </summary>
    [Fact]
    public async Task Response_WithoutBody_LargeHeaders_EndsTheStream()
    {
        var values = CreateValues();

        await using var host = await InProcessHost.Create(app =>
        {
            app.MapGet("/no-content", (HttpContext ctx) =>
            {
                for (var i = 0; i < HeaderCount; i++) {
                    ctx.Response.Headers[HeaderName(i)] = values[i];
                }

                return Results.NoContent();
            });
        }, suppressLogging: true);

        var setting = FluxzySetting.CreateLocalRandomPort();
        setting.SetReverseMode(true);
        setting.SetReverseModeForcedPort(host.Port);
        setting.SetServeH2(true);
        setting.AddAlterationRules(new SkipRemoteCertificateValidationAction(), AnyFilter.Default);

        await using var proxy = new Proxy(setting);
        var proxyPort = proxy.Run().First().Port;

        using var client = CreateH2Client(proxyPort);

        using var response = await client.GetAsync("/no-content");
        var body = await response.Content.ReadAsByteArrayAsync();

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(HttpVersion.Version20, response.Version);
        Assert.Empty(body);

        for (var i = 0; i < HeaderCount; i++) {
            Assert.True(response.Headers.TryGetValues(HeaderName(i), out var actual));
            Assert.Equal(values[i], actual!.First());
        }
    }

    private static string HeaderName(int index)
    {
        return $"X-Large-Header-{index:D3}";
    }

    /// <summary>
    ///     Values that HPACK cannot shrink much, so that the block is well above 16 KB.
    /// </summary>
    private static string[] CreateValues()
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
        var random = new Random(9);

        return Enumerable.Range(0, HeaderCount)
                         .Select(_ => new string(Enumerable.Range(0, HeaderValueLength)
                                                           .Select(_ => alphabet[random.Next(alphabet.Length)])
                                                           .ToArray()))
                         .ToArray();
    }

    private static HttpClient CreateH2Client(int proxyPort)
    {
        var handler = new SocketsHttpHandler {
            SslOptions = new SslClientAuthenticationOptions {
                TargetHost = "localhost",
                RemoteCertificateValidationCallback = (_, _, _, _) => true,
                ApplicationProtocols = new List<SslApplicationProtocol> { SslApplicationProtocol.Http2 }
            }
        };

        return new HttpClient(handler) {
            BaseAddress = new Uri($"https://localhost:{proxyPort}"),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Timeout = TimeSpan.FromSeconds(15)
        };
    }
}
