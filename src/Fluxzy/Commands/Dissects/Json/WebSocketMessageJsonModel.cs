// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Fluxzy.Clients.H11;
using Fluxzy.Readers;

namespace Fluxzy.Cli.Commands.Dissects.Json
{
    internal class WebSocketMessageJsonModel
    {
        public int Id { get; init; }

        /// <summary>sent (client to server) or received</summary>
        public string Direction { get; init; } = string.Empty;

        public string OpCode { get; init; } = string.Empty;

        public long Length { get; init; }

        public DateTime? Time { get; init; }

        /// <summary>The payload of a text message</summary>
        public string? Text { get; init; }

        /// <summary>The payload of any other message</summary>
        public string? Base64 { get; init; }

        /// <summary>Set when the payload is cut by --max-body-bytes</summary>
        public bool? Truncated { get; init; }

        public static List<WebSocketMessageJsonModel> CreateAll(
            ExchangeInfo exchange, IArchiveReader? reader, int? maxBytes)
        {
            if (exchange.WebSocketMessages == null) {
                return new List<WebSocketMessageJsonModel>();
            }

            return exchange.WebSocketMessages
                           // A message without instant (the closing one may have none) comes last
                           .OrderBy(m => m.MessageStart == default ? DateTime.MaxValue : m.MessageStart)
                           .ThenBy(m => m.Id)
                           .Select(m => Create(exchange.Id, m, reader, maxBytes))
                           .ToList();
        }

        private static WebSocketMessageJsonModel Create(
            int exchangeId, WsMessage message, IArchiveReader? reader, int? maxBytes)
        {
            var payload = ReadPayload(exchangeId, message, reader, maxBytes, out var truncated);
            var isText = message.OpCode.HasFlag(WsOpCode.Text) && !message.OpCode.HasFlag(WsOpCode.Binary);

            return new WebSocketMessageJsonModel {
                Id = message.Id,
                Direction = message.Direction == WsMessageDirection.Sent ? "sent" : "received",
                OpCode = message.OpCode.ToString(),
                Length = message.Length,
                Time = ExchangeTimings.Instant(message.MessageStart),
                Text = payload != null && isText ? Encoding.UTF8.GetString(payload) : null,
                Base64 = payload != null && !isText && payload.Length > 0 ? Convert.ToBase64String(payload) : null,
                Truncated = truncated ? true : null
            };
        }

        /// <summary>
        /// A short payload is held by the message, a long one is a file of the archive
        /// </summary>
        private static byte[]? ReadPayload(
            int exchangeId, WsMessage message, IArchiveReader? reader, int? maxBytes, out bool truncated)
        {
            truncated = false;

            var payload = message.Data;

            if (payload == null && reader != null) {
                using var stream = message.Direction == WsMessageDirection.Sent
                    ? reader.GetRequestWebsocketContent(exchangeId, message.Id)
                    : reader.GetResponseWebsocketContent(exchangeId, message.Id);

                if (stream != null) {
                    using var buffer = new MemoryStream();
                    var chunk = new byte[16 * 1024];
                    int read;

                    // One byte more than the limit tells that something was cut
                    while ((maxBytes == null || buffer.Length <= maxBytes)
                           && (read = stream.Read(chunk, 0, chunk.Length)) > 0) {
                        buffer.Write(chunk, 0, read);
                    }

                    payload = buffer.ToArray();
                }
            }

            if (payload != null && maxBytes != null && payload.Length > maxBytes) {
                truncated = true;
                payload = payload.AsSpan(0, maxBytes.Value).ToArray();
            }

            return payload;
        }
    }
}
