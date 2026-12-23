// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Fluxzy.Cli;
using Fluxzy.Cli.Commands;
using Fluxzy.Cli.Commands.Rules;
using Fluxzy.Rules;
using Fluxzy.Rules.Documentation;
using Fluxzy.Tests.Cli.Scaffolding;
using Xunit;

namespace Fluxzy.Tests.Cli
{
    public class RuleCommandTests : IDisposable
    {
        private const string Archive = "_Files/Archives/pink-floyd.fxzy";

        private const string ValidRules = """
                                          rules:
                                          - filter:
                                              typeKind: HostFilter
                                              pattern: upload.wikimedia.org
                                            actions:
                                            - typeKind: ApplyCommentAction
                                              comment: images
                                          - filter:
                                              typeKind: FilterCollection
                                              operation: and
                                              children:
                                              - typeKind: StatusCodeSuccessFilter
                                              - typeKind: PathFilter
                                                pattern: load.php
                                                operation: contains
                                            action:
                                              typeKind: AddResponseHeaderAction
                                              headerName: x-a
                                              headerValue: b
                                          """;

        private const string InvalidRules = "rules: [ {filter: {typeKind: Nope}} ]";

        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("fluxzy-rule-");

        public void Dispose()
        {
            _directory.Delete(true);
        }

        private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Rule(
            string? standardInput, params string[] args)
        {
            var standardOutput = new OutputWriterNotifier(true);
            var standardError = new OutputWriterNotifier(true);
            var console = new OutputConsole(standardOutput, standardError, standardInput);

            var exitCode = await FluxzyStartup.Run(new[] { "rule" }.Concat(args).ToArray(), console,
                CancellationToken.None);

            return (exitCode, standardOutput.GetOutput(), standardError.GetOutput());
        }

        private string RuleFile(string content)
        {
            var path = Path.Combine(_directory.FullName, $"{Guid.NewGuid()}.yaml");

            File.WriteAllText(path, content);

            return path;
        }

        [Fact]
        public async Task List_Holds_Filters_And_Actions()
        {
            var (exitCode, standardOutput, _) = await Rule(null, "list");

            Assert.Equal(0, exitCode);
            Assert.Matches(new Regex(@"^filter  hostFilter\s+Select exchanges according to hostname", RegexOptions.Multiline),
                standardOutput);
            Assert.Matches(new Regex(@"^action  addResponseHeaderAction\s+", RegexOptions.Multiline), standardOutput);
        }

        [Fact]
        public async Task List_Can_Be_Narrowed()
        {
            var (_, filters, _) = await Rule(null, "list", "--filters", "--json");
            var (_, cookies, _) = await Rule(null, "list", "--actions", "--search", "COOKIE", "--json");

            using var filterDocument = JsonDocument.Parse(filters);
            using var cookieDocument = JsonDocument.Parse(cookies);

            Assert.All(filterDocument.RootElement.EnumerateArray(),
                e => Assert.Equal("filter", e.GetProperty("kind").GetString()));

            Assert.Equal(RuleCatalog.GetFilterTypes().Count, filterDocument.RootElement.GetArrayLength());

            var cookieNames = cookieDocument.RootElement.EnumerateArray()
                                            .Select(e => e.GetProperty("name").GetString()).ToList();

            Assert.Contains("setRequestCookieAction", cookieNames);
            Assert.DoesNotContain("addResponseHeaderAction", cookieNames);
        }

        [Fact]
        public async Task Describe_Gives_Properties_And_Examples()
        {
            var (exitCode, standardOutput, _) = await Rule(null, "describe", "HOSTFILTER", "--json");

            Assert.Equal(0, exitCode);

            using var document = JsonDocument.Parse(standardOutput);
            var root = document.RootElement;

            Assert.Equal("hostFilter", root.GetProperty("name").GetString());
            Assert.Equal("filter", root.GetProperty("kind").GetString());

            // Tags of the web documentation are not for a terminal
            Assert.DoesNotContain("<goto>", root.GetProperty("description").GetString());

            var operation = root.GetProperty("properties").EnumerateArray()
                                .Single(p => p.GetProperty("name").GetString() == "operation");

            Assert.Equal("exact | contains | startsWith | endsWith | regex", operation.GetProperty("type").GetString());
            Assert.Equal("exact", operation.GetProperty("defaultValue").GetString());

            // Each example is a rule file that fluxzy reads
            foreach (var example in root.GetProperty("examples").EnumerateArray()) {
                var ruleSet = new RuleConfigParser().TryGetRuleSetFromYaml(example.GetProperty("yaml").GetString()!,
                    out _);

                Assert.NotNull(ruleSet);
            }
        }

        [Fact]
        public async Task Describe_As_Text()
        {
            var (exitCode, standardOutput, _) = await Rule(null, "describe", "addResponseHeaderAction");

            Assert.Equal(0, exitCode);
            Assert.StartsWith("addResponseHeaderAction (action, scope responseHeaderReceivedFromRemote)",
                standardOutput);
            Assert.Contains("  headerName (string", standardOutput);
            Assert.Contains("typeKind: AddResponseHeaderAction", standardOutput);
        }

        [Fact]
        public async Task Describe_Unknown_Name_Suggests()
        {
            var (exitCode, _, standardError) = await Rule(null, "describe", "host");

            Assert.Equal(1, exitCode);
            Assert.Contains("hostFilter", standardError);
        }

        [Fact]
        public async Task Validate_Accepts_A_Valid_File()
        {
            var (exitCode, standardOutput, _) = await Rule(null, "validate", RuleFile(ValidRules));

            Assert.Equal(0, exitCode);
            Assert.Equal("Valid, 2 rule(s)", standardOutput.Trim());
        }

        [Fact]
        public async Task Validate_Rejects_An_Invalid_File_Read_From_Stdin()
        {
            var (exitCode, standardOutput, _) = await Rule(InvalidRules, "validate", "-", "--json");

            Assert.Equal(1, exitCode);

            using var document = JsonDocument.Parse(standardOutput);
            var message = document.RootElement.GetProperty("messages").EnumerateArray().Single();

            Assert.False(document.RootElement.GetProperty("valid").GetBoolean());
            Assert.Equal("error", message.GetProperty("level").GetString());
            Assert.Contains("Nope", message.GetProperty("message").GetString());
            Assert.Contains("line 1", message.GetProperty("message").GetString());
        }

        [Fact]
        public async Task Validate_Reports_A_Rule_That_Cannot_Apply_As_Warning()
        {
            // The filter reads the response, the action applies before the request is sent
            var (exitCode, standardOutput, _) = await Rule("""
                                                           rules:
                                                           - filter:
                                                               typeKind: StatusCodeSuccessFilter
                                                             action:
                                                               typeKind: AddRequestHeaderAction
                                                               headerName: x-a
                                                               headerValue: b
                                                           """, "validate", "-");

            Assert.Equal(0, exitCode);
            Assert.Contains("warning: 1 action(s) will be ignored because they are out of scope", standardOutput);
        }

        [Fact]
        public async Task Validate_Reports_An_Environment_Variable_That_Is_Not_Set_As_Warning()
        {
            var (exitCode, standardOutput, _) = await Rule("""
                                                           rules:
                                                           - filter:
                                                               typeKind: AnyFilter
                                                             action:
                                                               typeKind: AddAuthorizationBearerAction
                                                               token: ${env.FLUXZY_TEST_UNSET_VARIABLE}
                                                           """, "validate", "-");

            Assert.Equal(0, exitCode);

            Assert.Contains(
                "warning: The environment variable `FLUXZY_TEST_UNSET_VARIABLE` is not set: " +
                "`${env.FLUXZY_TEST_UNSET_VARIABLE}` is replaced by an empty text", standardOutput);

            Assert.Contains("Valid, 1 rule(s)", standardOutput);
        }

        [Fact]
        public async Task Validate_Missing_File_Fails()
        {
            var (exitCode, _, _) = await Rule(null, "validate", Path.Combine(_directory.FullName, "none.yaml"));

            Assert.Equal(1, exitCode);
        }

        [Fact]
        public async Task Test_Tells_What_Each_Rule_Matches()
        {
            var (exitCode, standardOutput, standardError) = await Rule(null, "test", RuleFile(ValidRules), Archive,
                "--json");

            Assert.True(exitCode == 0, standardError);

            using var document = JsonDocument.Parse(standardOutput);
            var rules = document.RootElement.GetProperty("rules").EnumerateArray().ToList();

            Assert.Equal(18, document.RootElement.GetProperty("exchangeCount").GetInt32());
            Assert.Equal(2, rules.Count);

            Assert.Equal(new[] { 90, 91, 92, 93, 94, 95, 96, 97 },
                rules[0].GetProperty("exchangeIds").EnumerateArray().Select(i => i.GetInt32()));

            Assert.Equal(new[] { 45, 47, 56, 57, 98 },
                rules[1].GetProperty("exchangeIds").EnumerateArray().Select(i => i.GetInt32()));
        }

        [Fact]
        public async Task Test_As_Text()
        {
            var (exitCode, standardOutput, _) = await Rule(ValidRules, "test", "-", Archive);

            Assert.Equal(0, exitCode);
            Assert.Contains("rule 0: Hostname `upload.wikimedia.org` -> Apply comment images", standardOutput);
            Assert.Contains("  8 of 18 exchange(s): 90,91,92,93,94,95,96,97", standardOutput);
        }

        [Fact]
        public async Task Test_With_An_Invalid_File_Fails()
        {
            var (exitCode, _, standardError) = await Rule(InvalidRules, "test", "-", Archive);

            Assert.Equal(1, exitCode);
            Assert.Contains("Nope", standardError);
        }

        [Fact]
        public async Task Schema_Names_Every_Filter_And_Action_In_Any_Case()
        {
            var (exitCode, standardOutput, _) = await Rule(null, "schema");

            Assert.Equal(0, exitCode);

            using var document = JsonDocument.Parse(standardOutput);
            var definitions = document.RootElement.GetProperty("definitions");

            foreach (var entry in RuleCatalog.GetEntries()) {
                var pattern = new Regex(definitions.GetProperty(entry.Name).GetProperty("properties")
                                                   .GetProperty("typeKind").GetProperty("pattern").GetString()!);

                var suffix = entry.Kind == RuleCatalog.FilterKind ? "Filter" : "Action";

                Assert.Matches(pattern, entry.Type.Name);
                Assert.Matches(pattern, entry.Name);
                Assert.Matches(pattern, entry.Type.Name.ToUpperInvariant());

                // The suffix can be left out, when the name has one (FilterCollection has none)
                if (entry.Type.Name.EndsWith(suffix)) {
                    Assert.Matches(pattern, entry.Type.Name[..^suffix.Length]);
                }

                Assert.DoesNotMatch(pattern, entry.Type.Name + "x");
            }

            // One alternative per described type, plus the types that fluxzy reads without describing them
            Assert.Equal(RuleCatalog.GetFilterTypes().Count + 1,
                definitions.GetProperty("filter").GetProperty("oneOf").GetArrayLength());

            Assert.Equal(RuleCatalog.GetActionTypes().Count + 1,
                definitions.GetProperty("action").GetProperty("oneOf").GetArrayLength());

            Assert.Matches(
                new Regex(definitions.GetProperty("undocumentedFilter").GetProperty("properties")
                                     .GetProperty("typeKind").GetProperty("pattern").GetString()!),
                "IsSelfFilter");

            // Nested properties become nested objects
            Assert.Equal("integer",
                definitions.GetProperty("mockedResponseAction").GetProperty("properties")
                           .GetProperty("response").GetProperty("properties")
                           .GetProperty("statusCode").GetProperty("type").GetString());
        }
    }
}
