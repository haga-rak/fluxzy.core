// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using Fluxzy.Clients.H2.Encoder;

namespace Fluxzy.Clients.H2
{
    public readonly ref struct HeaderEncodingJob
    {
        public HeaderEncodingJob(ReadOnlyMemory<char> data, int streamIdentifier, int streamDependency)
        {
            Data = data;
            StreamIdentifier = streamIdentifier;
            StreamDependency = streamDependency;
        }

        internal HeaderEncodingJob(
            ReadOnlyMemory<char> data, int streamIdentifier, int streamDependency,
            HPackEncodingProfile? profile)
            : this(data, streamIdentifier, streamDependency)
        {
            EncodingProfile = profile;
        }

        public ReadOnlyMemory<char> Data { get; }

        public int StreamIdentifier { get; }

        public int StreamDependency { get; }

        /// <summary>
        ///     How the client that made the request indexes its header fields, when the request
        ///     is to be compressed as the client does.
        /// </summary>
        internal HPackEncodingProfile? EncodingProfile { get; }
    }
}
