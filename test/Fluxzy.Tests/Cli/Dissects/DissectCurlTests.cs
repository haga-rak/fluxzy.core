// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Threading.Tasks;
using Fluxzy.Misc.Streams;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli.Dissects
{
    public class DissectCurlTests : CommandBase
    {
        private const string Archive = "_Files/Archives/with-request-payload.fxzy";

        public DissectCurlTests()
            : base("dissect")
        {
        }

        [Fact]
        public async Task Curl_Holds_Url_Method_Headers_And_Body()
        {
            var runResult = await InternalRun(Archive, "-i", "103", "-f", "{curl}");

            Assert.Equal(0, runResult.ExitCode);

            var command = runResult.StandardOutput.ReadAsString();

            Assert.StartsWith("curl 'https://reqbin.com/echo/post/json' \\\n", command);
            Assert.Contains("-X 'POST'", command);
            Assert.Contains("-H 'User-Agent: Mozilla/5.0", command);
            Assert.EndsWith("--data 'key=valuezozozozozozoz4566'", command);

            // Pseudo headers are for the protocol, not for curl
            Assert.DoesNotContain("-H ':", command);
        }

        [Fact]
        public async Task Curl_Cmd_Uses_The_Quoting_Of_Cmd()
        {
            var runResult = await InternalRun(Archive, "-i", "103", "-f", "{curl-cmd}");

            Assert.Equal(0, runResult.ExitCode);

            var command = runResult.StandardOutput.ReadAsString();

            Assert.StartsWith("curl \"https://reqbin.com/echo/post/json\" ^\r\n", command);
            Assert.EndsWith("--data \"key=valuezozozozozozoz4566\"", command);
        }

        [Fact]
        public async Task Curl_Without_Body_Has_No_Data_Option()
        {
            var runResult = await InternalRun("_Files/Archives/pink-floyd.fxzy", "-i", "99", "-f", "{curl}");

            Assert.Equal(0, runResult.ExitCode);

            var command = runResult.StandardOutput.ReadAsString();

            Assert.StartsWith("curl 'https://en.wikipedia.org/static/favicon/wikipedia.ico'", command);
            Assert.DoesNotContain("--data", command);
        }
    }
}
