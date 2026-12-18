// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.IO;
using System.Threading.Tasks;
using Fluxzy.Formatters;
using Fluxzy.Formatters.Producers.Grpc;

namespace Fluxzy.Cli.Commands.Dissects.Formatters
{
    /// <summary>
    /// A gRPC body in readable form, as numbered protobuf fields with their wire type.
    /// Empty for any other body.
    /// </summary>
    internal class ProtobufBodyFormatter : IDissectionFormatter<EntryInfo>
    {
        private readonly bool _request;

        public ProtobufBodyFormatter(string indicator, bool request)
        {
            Indicator = indicator;
            _request = request;
        }

        public string Indicator { get; }

        public Task Write(EntryInfo payload, StreamWriter stdOutWriter)
        {
            using var context = new ProducerContext(payload.Exchange, payload.ArchiveReader, new FormatSettings());

            var result = _request
                ? new RequestProtobufProducer().Build(payload.Exchange, context)
                : new ResponseProtobufProducer().Build(payload.Exchange, context);

            if (result == null) {
                return Task.CompletedTask;
            }

            return stdOutWriter.WriteAsync(result.ErrorMessage ?? result.FormattedContent);
        }
    }
}
