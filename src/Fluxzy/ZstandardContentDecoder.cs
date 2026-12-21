// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

#if !NET11_0_OR_GREATER
using System.IO;
using ZstdSharp;

namespace Fluxzy.Cli
{
    /// <summary>
    ///     zstd content-encoding decoder for the CLI, backed by ZstdSharp. Fluxzy.Core only decodes zstd natively
    ///     from .NET 11; below that, the CLI plugs this in through <see cref="ContentDecoderRegistry" /> at startup.
    /// </summary>
    internal sealed class ZstandardContentDecoder : IContentDecoder
    {
        public string EncodingToken => "zstd";

        // leaveOpen:false to match Fluxzy's native gzip/deflate/brotli decoders.
        public Stream GetDecodedStream(Stream compressed)
            => new DecompressionStream(compressed, leaveOpen: false);
    }
}
#endif
