// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Rules;
using Fluxzy.Rules.Actions;
using Fluxzy.Rules.Filters;
using Fluxzy.Rules.Filters.RequestFilters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Validators
{
    /// <summary>
    ///     The warning about a <c>${env.NAME}</c> whose environment variable is not set
    /// </summary>
    public class UnsetEnvironmentVariableValidatorTests
    {
        // No test sets these
        private const string Unset = "FLUXZY_TEST_UNSET_VARIABLE";

        private const string OtherUnset = "FLUXZY_TEST_OTHER_UNSET_VARIABLE";

        private static List<string> Warnings(params Rule[] rules)
        {
            var setting = FluxzySetting.CreateDefault();

            setting.AddAlterationRules(rules);

            return AggregateFluxzySettingAnalyzer.Instance.Validate(setting)
                                                 .Where(r => r.Level == ValidationRuleLevel.Warning)
                                                 .Where(r => r.SenderName == "UnsetEnvironmentVariableValidator")
                                                 .Select(r => r.Message)
                                                 .ToList();
        }

        private static Rule Bearer(string token)
        {
            return new Rule(new AddAuthorizationBearerAction(token), AnyFilter.Default);
        }

        [Fact]
        public void A_Variable_That_Is_Not_Set_Is_Reported_With_Its_Action()
        {
            var warning = Assert.Single(Warnings(Bearer($"${{env.{Unset}}}")));

            Assert.Contains($"`{Unset}` is not set", warning);
            Assert.Contains($"`${{env.{Unset}}}` is replaced by an empty text", warning);
            Assert.Contains(nameof(AddAuthorizationBearerAction), warning);
        }

        [Fact]
        public void A_Variable_That_Is_Set_Is_Not_Reported()
        {
            const string name = "FLUXZY_TEST_SET_VARIABLE";

            Environment.SetEnvironmentVariable(name, "value");

            Assert.Empty(Warnings(Bearer($"${{env.{name}}}")));
        }

        [Fact]
        public void A_Variable_Of_A_Filter_Is_Reported()
        {
            var rule = new Rule(new ApplyCommentAction("selected"), new HostFilter($"${{env.{Unset}}}"));

            var warning = Assert.Single(Warnings(rule));

            Assert.Contains($"`{Unset}` is not set", warning);
        }

        [Fact]
        public void A_Variable_Of_A_Nested_Filter_Is_Reported()
        {
            var filter = new FilterCollection(AnyFilter.Default, new HostFilter($"${{env.{Unset}}}")) {
                Operation = SelectorCollectionOperation.And
            };

            var warning = Assert.Single(Warnings(new Rule(new ApplyCommentAction("selected"), filter)));

            Assert.Contains($"`{Unset}` is not set", warning);
        }

        [Fact]
        public void A_Variable_Used_By_Several_Rules_Is_Reported_Once()
        {
            var warning = Assert.Single(Warnings(
                Bearer($"${{env.{Unset}}}"),
                Bearer($"prefix-${{env.{Unset}}}"),
                new Rule(new AddRequestHeaderAction("x-token", $"${{env.{Unset}}}"), AnyFilter.Default)));

            Assert.Contains($"{nameof(AddAuthorizationBearerAction)}, {nameof(AddRequestHeaderAction)}", warning);
        }

        [Fact]
        public void Each_Variable_Has_Its_Warning()
        {
            var warnings = Warnings(Bearer($"${{env.{Unset}}}${{env.{OtherUnset}}}"));

            Assert.Equal(2, warnings.Count);
            Assert.Contains(warnings, w => w.Contains($"`{Unset}` is not set"));
            Assert.Contains(warnings, w => w.Contains($"`{OtherUnset}` is not set"));
        }

        [Theory]
        [InlineData("plain text")]
        [InlineData("${authority.host}")]
        [InlineData("${user.token}")]
        [InlineData("${unknown}")]
        [InlineData("${env.}")]
        [InlineData("$env.FLUXZY_TEST_UNSET_VARIABLE")]
        public void What_Is_Not_An_Environment_Variable_Is_Not_Reported(string token)
        {
            Assert.Empty(Warnings(Bearer(token)));
        }

        [Fact]
        public void A_Variable_That_A_Rule_Sets_Under_That_Name_Is_Not_Reported()
        {
            Assert.Empty(Warnings(
                new Rule(new SetVariableAction($"env.{Unset}", "value"), AnyFilter.Default),
                Bearer($"${{env.{Unset}}}")));
        }

        [Fact]
        public void A_Variable_Set_With_Another_Case_Is_Reported_With_The_Name_That_Is_Set()
        {
            const string name = "FLUXZY_TEST_CASE_VARIABLE";

            Environment.SetEnvironmentVariable(name, "value");

            var warning = Assert.Single(Warnings(Bearer($"${{env.{name.ToLowerInvariant()}}}")));

            Assert.Contains($"`{name.ToLowerInvariant()}` is not set", warning);
            Assert.Contains($"`{name}` is set", warning);
        }
    }
}
