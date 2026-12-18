// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using Fluxzy.Misc;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Fluxzy.Tests
{
    /// <summary>
    ///     Tests that need privileges (raw packet capture) are skipped when the environment
    ///     variable FLUXZY_NO_ELEVATION is set, see test/no-elevation.runsettings.
    /// </summary>
    internal static class ElevationRequirement
    {
        public const string Category = "RequiresElevation";

        public static string? SkipReason =>
            ProcessUtils.IsElevationDisabled()
                ? $"Needs elevated privileges ({ProcessUtils.NoElevationEnvironmentVariable} is set)"
                : null;
    }

    /// <summary>
    ///     A fact that needs elevated privileges. Carries the trait Category=RequiresElevation.
    /// </summary>
    [TraitDiscoverer("Fluxzy.Tests.RequiresElevationTraitDiscoverer", "Fluxzy.Tests")]
    public class RequiresElevationFactAttribute : FactAttribute, ITraitAttribute
    {
        public override string? Skip {
            get => ElevationRequirement.SkipReason ?? base.Skip;
            set => base.Skip = value;
        }
    }

    /// <summary>
    ///     A theory that needs elevated privileges. Carries the trait Category=RequiresElevation.
    /// </summary>
    [TraitDiscoverer("Fluxzy.Tests.RequiresElevationTraitDiscoverer", "Fluxzy.Tests")]
    public class RequiresElevationTheoryAttribute : TheoryAttribute, ITraitAttribute
    {
        public override string? Skip {
            get => ElevationRequirement.SkipReason ?? base.Skip;
            set => base.Skip = value;
        }
    }

    public class RequiresElevationTraitDiscoverer : ITraitDiscoverer
    {
        public IEnumerable<KeyValuePair<string, string>> GetTraits(IAttributeInfo traitAttribute)
        {
            yield return new KeyValuePair<string, string>("Category", ElevationRequirement.Category);
        }
    }
}
