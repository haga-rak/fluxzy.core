// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
#if NET11_0_OR_GREATER
using System.IO.Compression;
#endif
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Extensions;
using Fluxzy.Misc.Streams;
using Xunit;
#if !NET11_0_OR_GREATER
using ZstdSharp;
#endif

namespace Fluxzy.Tests.UnitTests.Misc
{
    /// <summary>
    ///     Before .NET 11, the CLI plugs a zstd decoder into <see cref="ContentDecoderRegistry" /> at startup;
    ///     from .NET 11, Fluxzy.Core decodes zstd natively. These tests check the registration happens and that the body-decode path
    ///     used by injection/substitution now handles a <c>Content-Encoding: zstd</c> body — closing the gap
    ///     described in <see cref="InjectHtmlTagZstdDiagnosisTests" />.
    /// </summary>
    public class ZstdContentDecoderCliTests
    {
        private const string Html =
            "<html lang=\"fr\">\n<head><script>var x = 1;</script></head>\n<body>hello</body></html>";

#if NET11_0_OR_GREATER
        [Fact]
        public void Zstd_is_decoded_without_a_registered_decoder()
        {
            Assert.False(ContentDecoderRegistry.Contains("zstd"));

            using var decoded = CompressionHelper.GetDecodedStream("zstd",
                new MemoryStream(Zstd(Encoding.UTF8.GetBytes(Html))));
            using var reader = new StreamReader(decoded);

            Assert.Equal(Html, reader.ReadToEnd());
        }
#else
        [Fact]
        public async Task Run_registers_zstd_decoder()
        {
            await FluxzyStartup.Run(new[] { "--version" }, OutputConsole.CreateEmpty(), CancellationToken.None);

            Assert.True(ContentDecoderRegistry.Contains("zstd"));
        }
#endif

        [Fact]
        public async Task Zstd_body_round_trips()
        {
            await FluxzyStartup.Run(new[] { "--version" }, OutputConsole.CreateEmpty(), CancellationToken.None);

            var raw = Encoding.UTF8.GetBytes(Html);

            using var decoded = CompressionHelper.GetDecodedStream("zstd", new MemoryStream(Zstd(raw)));
            using var output = new MemoryStream();
            decoded.CopyTo(output);

            Assert.Equal(Html, Encoding.UTF8.GetString(output.ToArray()));
        }

        [Fact]
        public async Task Injection_succeeds_on_zstd_encoded_body()
        {
            await FluxzyStartup.Run(new[] { "--version" }, OutputConsole.CreateEmpty(), CancellationToken.None);

            var compressed = Zstd(Encoding.UTF8.GetBytes(Html));

            // The substitution path decodes the body first, then scans for <head>.
            using var decoded = CompressionHelper.GetDecodedStream("zstd", new MemoryStream(compressed));
            var injected = Inject(decoded);

            Assert.Contains("<head><!--INJECTED-->", injected, StringComparison.Ordinal);
        }

        private static string Inject(Stream body)
        {
            var matcher = new SimpleHtmlTagOpeningMatcher(Encoding.UTF8, StringComparison.OrdinalIgnoreCase, false);

            using var stream = new InjectStreamOnStream(
                body,
                matcher,
                Encoding.UTF8.GetBytes("head"),
                new MemoryStream(Encoding.UTF8.GetBytes("<!--INJECTED-->")));

            using var output = new MemoryStream();
            stream.CopyTo(output);

            return Encoding.UTF8.GetString(output.ToArray());
        }

        private static byte[] Zstd(byte[] data)
        {
            using var memory = new MemoryStream();

#if NET11_0_OR_GREATER
            using (var zstd = new ZstandardStream(memory, CompressionMode.Compress, true)) {
#else
            using (var zstd = new CompressionStream(memory, leaveOpen: true)) {
#endif
                zstd.Write(data, 0, data.Length);
            }

            return memory.ToArray();
        }
    }
}
