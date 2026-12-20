// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using Fluxzy.Core.ClientHello;
using Fluxzy.Rules;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Core
{
    /// <summary>
    ///     Holds rules pre-partitioned by FilterScope for O(1) lookup in EnforceRules.
    ///     Immutable after construction; designed for atomic swap via volatile reference.
    /// </summary>
    internal sealed class PartitionedRules
    {
        private static readonly FilterScope[] PipelineScopes =
        {
            FilterScope.OnAuthorityReceived,
            FilterScope.RequestHeaderReceivedFromClient,
            FilterScope.DnsSolveDone,
            FilterScope.RequestBodyReceivedFromClient,
            FilterScope.ResponseHeaderReceivedFromRemote,
            FilterScope.ResponseBodyReceivedFromRemote
        };

        private readonly Dictionary<FilterScope, Rule[]> _byScope;

        public PartitionedRules(IReadOnlyList<Rule> allRules)
        {
            AllRules = allRules;
            _byScope = BuildPartitions(allRules);
            ClientHelloCapture = GetClientHelloCapture(allRules, GetRulesForScope(FilterScope.OnAuthorityReceived));
            ReadsClientH2Fingerprint = allRules.Any(ReadsH2Fingerprint);
        }

        /// <summary>
        ///     The complete ordered rule list. Used by GetCurrentAlterationRules().
        /// </summary>
        public IReadOnlyList<Rule> AllRules { get; }

        /// <summary>
        ///     The earliest point at which one of the rules needs the ClientHello of the client,
        ///     <see cref="ClientHelloCaptureMode.None" /> when none of them does.
        /// </summary>
        public ClientHelloCaptureMode ClientHelloCapture { get; }

        /// <summary>
        ///     Whether one of the rules reads the HTTP/2 fingerprint of the client.
        /// </summary>
        public bool ReadsClientH2Fingerprint { get; }

        /// <summary>
        ///     Returns the rules that should execute for the given scope.
        /// </summary>
        public Rule[] GetRulesForScope(FilterScope scope)
        {
            return _byScope.TryGetValue(scope, out var rules) ? rules : Array.Empty<Rule>();
        }

        private static ClientHelloCaptureMode GetClientHelloCapture(
            IReadOnlyList<Rule> allRules, Rule[] rulesOnAuthorityReceived)
        {
            var result = ClientHelloCaptureMode.None;

            foreach (var rule in allRules) {
                result = Max(result, (rule.Action as IClientHelloConsumer)?.ClientHelloCapture);

                var filterCapture = GetClientHelloCapture(rule.Filter);

                // A filter is evaluated when its rule runs. The fingerprint it reads has to be
                // there by then, so before the handshake for a rule that runs on the authority.
                if (filterCapture != ClientHelloCaptureMode.None
                    && Array.IndexOf(rulesOnAuthorityReceived, rule) >= 0) {
                    filterCapture = ClientHelloCaptureMode.BeforeAuthorityRules;
                }

                result = Max(result, filterCapture);
            }

            return result;
        }

        private static ClientHelloCaptureMode GetClientHelloCapture(Filter? filter)
        {
            var result = (filter as IClientHelloConsumer)?.ClientHelloCapture ?? ClientHelloCaptureMode.None;

            if (filter is FilterCollection collection) {
                foreach (var child in collection.Children) {
                    result = Max(result, GetClientHelloCapture(child));
                }
            }

            return result;
        }

        private static bool ReadsH2Fingerprint(Rule rule)
        {
            return rule.Action is IClientH2FingerprintConsumer || ReadsH2Fingerprint(rule.Filter);
        }

        private static bool ReadsH2Fingerprint(Filter? filter)
        {
            if (filter is IClientH2FingerprintConsumer)
                return true;

            return filter is FilterCollection collection && collection.Children.Any(ReadsH2Fingerprint);
        }

        private static ClientHelloCaptureMode Max(ClientHelloCaptureMode current, ClientHelloCaptureMode? candidate)
        {
            return candidate > current ? candidate.Value : current;
        }

        private static Dictionary<FilterScope, Rule[]> BuildPartitions(IReadOnlyList<Rule> allRules)
        {
            var buckets = new Dictionary<FilterScope, List<Rule>>();

            foreach (var scope in PipelineScopes) {
                buckets[scope] = new List<Rule>();
            }

            foreach (var rule in allRules) {
                var actionScope = rule.Action.ActionScope;

                if (actionScope == FilterScope.OutOfScope) {
                    // OutOfScope rules run at every pipeline scope
                    foreach (var scope in PipelineScopes) {
                        buckets[scope].Add(rule);
                    }
                }
                else if (actionScope == FilterScope.CopySibling) {
                    // CopySibling + MultipleScopeAction with non-null RunScope
                    if (rule.Action is MultipleScopeAction msa && msa.RunScope != null) {
                        if (buckets.TryGetValue(msa.RunScope.Value, out var bucket)) {
                            bucket.Add(rule);
                        }
                    }
                }
                else {
                    // Direct scope match
                    if (buckets.TryGetValue(actionScope, out var bucket)) {
                        bucket.Add(rule);
                    }
                }
            }

            var result = new Dictionary<FilterScope, Rule[]>(buckets.Count);

            foreach (var kvp in buckets) {
                result[kvp.Key] = kvp.Value.ToArray();
            }

            return result;
        }
    }
}
