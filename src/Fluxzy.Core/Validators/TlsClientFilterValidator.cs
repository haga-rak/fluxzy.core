// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Clients.H2;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Validators
{
    /// <summary>
    ///     Warns about the filters on the TLS fingerprint of the client that can select
    ///     nothing: a name that no known client has, typically misspelled, and a fingerprint to
    ///     match exactly that is not a JA4. The same for the filter on the HTTP/2 fingerprint,
    ///     when what it has to match exactly is not a fingerprint as fluxzy writes it.
    /// </summary>
    internal class TlsClientFilterValidator : ISettingAnalyzer
    {
        public IEnumerable<ValidationResult> Validate(FluxzySetting setting)
        {
            foreach (var rule in setting.AlterationRules) {
                foreach (var filter in Flatten(rule.Filter)) {
                    var message = filter switch {
                        TlsClientNameFilter nameFilter => Check(nameFilter, setting.TlsClientDatabase),
                        TlsClientFingerprintFilter fingerprintFilter => Check(fingerprintFilter),
                        H2ClientFingerprintFilter h2Filter => Check(h2Filter),
                        _ => null
                    };

                    if (message != null)
                        yield return new ValidationResult(ValidationRuleLevel.Warning, message, GetType().Name);
                }
            }
        }

        private static string? Check(TlsClientNameFilter filter, TlsClientDatabase database)
        {
            if (!IsLiteral(filter.Pattern))
                return null;

            try {
                if (filter.NamesAClientOf(database))
                    return null;
            }
            catch (ArgumentException) {
                // A pattern that is not a regular expression is not the business of this check
                return null;
            }

            return $"No known TLS client matches `{filter.Pattern}` ({nameof(TlsClientNameFilter)}, " +
                   $"{filter.Operation}): the filter selects no exchange. The known clients are the ones " +
                   "shipped with fluxzy and the ones added to FluxzySetting.TlsClientDatabase";
        }

        private static string? Check(TlsClientFingerprintFilter filter)
        {
            if (filter.Operation != StringSelectorOperation.Exact || !IsLiteral(filter.Pattern))
                return null;

            // The fingerprint of a client is in lower case, and the filter ignores the case unless told
            var pattern = filter.CaseSensitive ? filter.Pattern : filter.Pattern.ToLowerInvariant();

            if (Ja4Syntax.IsValid(pattern))
                return null;

            return $"`{filter.Pattern}` is not a JA4 fingerprint ({nameof(TlsClientFingerprintFilter)}, " +
                   $"{filter.Operation}): the filter selects no exchange";
        }

        private static string? Check(H2ClientFingerprintFilter filter)
        {
            if (filter.Operation != StringSelectorOperation.Exact || !IsLiteral(filter.Pattern))
                return null;

            // What the filter compares with is the text fluxzy writes: `;` between the settings.
            if (H2Fingerprint.TryParse(filter.Pattern, out var fingerprint)
                && string.Equals(fingerprint.AkamaiText, filter.Pattern,
                    filter.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                return null;

            return $"`{filter.Pattern}` is not an HTTP/2 fingerprint as fluxzy writes it, like " +
                   $"`{H2Fingerprint.Default.AkamaiText}` ({nameof(H2ClientFingerprintFilter)}, " +
                   $"{filter.Operation}): the filter selects no exchange";
        }

        /// <summary>
        ///     False for a pattern that holds a variable, whose value is known when the filter runs
        /// </summary>
        private static bool IsLiteral(string? pattern)
        {
            return pattern != null && !pattern.Contains("${", StringComparison.Ordinal);
        }

        internal static IEnumerable<Filter> Flatten(Filter? filter)
        {
            if (filter == null)
                yield break;

            yield return filter;

            if (filter is not FilterCollection collection)
                yield break;

            foreach (var child in collection.Children) {
                foreach (var nested in Flatten(child))
                    yield return nested;
            }
        }
    }
}
