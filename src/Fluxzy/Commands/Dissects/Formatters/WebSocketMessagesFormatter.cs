// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Cli.Commands.Dissects.Json;

namespace Fluxzy.Cli.Commands.Dissects.Formatters
{
    /// <summary>
    /// The messages of a websocket exchange, one JSON object per line. A payload may hold
    /// anything, line breaks included, which a plain text layout could not carry.
    /// </summary>
    internal class WebSocketMessagesFormatter : IDissectionFormatter<EntryInfo>
    {
        public string Indicator => "ws-messages";

        public Task Write(EntryInfo payload, StreamWriter stdOutWriter)
        {
            var messages = WebSocketMessageJsonModel.CreateAll(payload.Exchange, payload.ArchiveReader,
                payload.MaxBodyBytes);

            return stdOutWriter.WriteAsync(string.Join("\n",
                messages.Select(m => JsonSerializer.Serialize(m, DissectJsonOptions.Compact))));
        }
    }
}
