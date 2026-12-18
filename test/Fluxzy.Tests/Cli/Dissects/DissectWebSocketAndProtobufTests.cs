// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Fluxzy.Misc.Streams;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli.Dissects
{
    public class DissectWebSocketAndProtobufTests : CommandBase
    {
        private const string Archive = "_Files/Archives/pink-floyd.fxzy";
        private const string GrpcArchive = "_Files/Archives/grpc-samples.fxzy";

        public DissectWebSocketAndProtobufTests()
            : base("dissect")
        {
        }

        [Fact]
        public async Task Ws_Messages_Are_One_Json_Object_Per_Line()
        {
            var runResult = await InternalRun(Archive, "-i", "186", "-f", "{ws-messages}");

            Assert.Equal(0, runResult.ExitCode);

            var messages = runResult.StandardOutput.ReadAsString()
                                    .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                                    .Select(l => JsonDocument.Parse(l).RootElement)
                                    .ToList();

            Assert.Equal(2, messages.Count);

            Assert.Equal("received", messages[0].GetProperty("direction").GetString());
            Assert.Equal("Text", messages[0].GetProperty("opCode").GetString());
            Assert.Equal("{\"error\":\"Unknown api key\"}", messages[0].GetProperty("text").GetString());
            Assert.Equal(27, messages[0].GetProperty("length").GetInt64());

            // The close frame carries its status code, which is not text
            Assert.Equal("sent", messages[1].GetProperty("direction").GetString());
            Assert.Equal("ConnectionClose", messages[1].GetProperty("opCode").GetString());
            Assert.Equal("A+k=", messages[1].GetProperty("base64").GetString());
        }

        [Fact]
        public async Task With_Ws_Adds_The_Messages_To_Websocket_Exchanges_Only()
        {
            var runResult = await InternalRun(Archive, "-i", "99,186", "--json", "--with-ws",
                "--max-body-bytes", "10");

            Assert.Equal(0, runResult.ExitCode);

            using var doc = JsonDocument.Parse(runResult.StandardOutput.ReadAsString());
            var exchanges = doc.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("id").GetInt32());

            Assert.False(exchanges[99].TryGetProperty("webSocketMessages", out _));

            var text = exchanges[186].GetProperty("webSocketMessages").EnumerateArray()
                                     .Single(m => m.GetProperty("opCode").GetString() == "Text");

            Assert.Equal("{\"error\":\"", text.GetProperty("text").GetString());
            Assert.True(text.GetProperty("truncated").GetBoolean());
            Assert.Equal(27, text.GetProperty("length").GetInt64());
        }

        [Fact]
        public async Task Without_With_Ws_The_Json_Is_Unchanged()
        {
            var runResult = await InternalRun(Archive, "-i", "186", "--ndjson");

            using var doc = JsonDocument.Parse(runResult.StandardOutput.ReadAsString());

            Assert.False(doc.RootElement.TryGetProperty("webSocketMessages", out _));
        }

        [Fact]
        public async Task Grpc_Bodies_Are_Readable()
        {
            var runResult = await InternalRun(GrpcArchive, "-i", "26", "-f",
                "{request-body-proto}|{response-body-proto}");

            Assert.Equal(0, runResult.ExitCode);

            var parts = runResult.StandardOutput.ReadAsString().Split('|');

            Assert.Equal("field 1 (string): \"Hello from Node.js!\"", parts[0].Trim());
            Assert.Equal("field 1 (string): \"hello Hello from Node.js!\"", parts[1].Trim());
        }

        [Fact]
        public async Task Body_That_Is_Not_Grpc_Gives_Nothing()
        {
            var runResult = await InternalRun(Archive, "-i", "99", "-f", "[{response-body-proto}]");

            Assert.Equal(0, runResult.ExitCode);
            Assert.Equal("[]", runResult.StandardOutput.ReadAsString().Trim());
        }
    }
}
