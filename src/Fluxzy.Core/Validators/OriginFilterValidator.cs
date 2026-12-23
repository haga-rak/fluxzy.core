// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Rules.Filters.RequestFilters;

namespace Fluxzy.Validators
{
    /// <summary>
    ///     Warns about what an <see cref="OriginFilter" /> cannot select with: a text that is not an
    ///     origin, typically a host written without its scheme, and a filter that lists no origin.
    /// </summary>
    internal class OriginFilterValidator : ISettingAnalyzer
    {
        public IEnumerable<ValidationResult> Validate(FluxzySetting setting)
        {
            foreach (var rule in setting.AlterationRules) {
                foreach (var filter in TlsClientFilterValidator.Flatten(rule.Filter)) {
                    if (filter is not OriginFilter originFilter)
                        continue;

                    var origins = originFilter.Origins;

                    if (origins == null || origins.Count == 0) {
                        yield return new ValidationResult(ValidationRuleLevel.Warning,
                            $"{nameof(OriginFilter)} lists no origin: the filter selects no exchange",
                            GetType().Name);

                        continue;
                    }

                    foreach (var origin in origins) {
                        // The value of a variable is known when the filter runs
                        if (origin != null && origin.Contains("${", StringComparison.Ordinal))
                            continue;

                        if (OriginFilter.TryParse(origin, out _))
                            continue;

                        yield return new ValidationResult(ValidationRuleLevel.Warning,
                            $"`{origin}` is not an origin ({nameof(OriginFilter)}): it selects no exchange. " +
                            "An origin is a scheme, a host and an optional port, like " +
                            "`https://api.example.com` or `http://localhost:5001`",
                            GetType().Name);
                    }
                }
            }
        }
    }
}
