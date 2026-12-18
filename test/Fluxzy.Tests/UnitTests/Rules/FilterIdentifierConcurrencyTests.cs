// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Fluxzy.Core;
using Fluxzy.Rules;
using Fluxzy.Rules.Filters;
using Xunit;

namespace Fluxzy.Tests.UnitTests.Rules
{
    public class FilterIdentifierConcurrencyTests
    {
        /// <summary>
        ///     The identifier of a filter is read from several threads at once (a filter is serialized by
        ///     each request that returns it). The properties that make the identifier are cached per type
        ///     of filter: the first reads of many types, all at the same time, must not corrupt that cache.
        /// </summary>
        [Fact]
        public void Identifier_Of_Types_Never_Seen_Read_From_Several_Threads()
        {
            // One closed generic type per argument: as many types of filter the cache has never seen
            var filters = typeof(object).Assembly.GetExportedTypes()
                                        .Where(t => t.IsClass && !t.IsGenericTypeDefinition
                                                              && !(t.IsAbstract && t.IsSealed))
                                        .Select(t => (Filter) Activator.CreateInstance(
                                            typeof(ProbeFilter<>).MakeGenericType(t))!)
                                        .ToList();

            const int threadCount = 16;

            using var barrier = new Barrier(threadCount);
            var results = new Guid[threadCount][];
            var errors = new List<Exception>();

            var threads = Enumerable.Range(0, threadCount).Select(index => new Thread(() => {
                try {
                    barrier.SignalAndWait();
                    // Each thread starts elsewhere in the list, so that different types are added together
                    var offset = index * filters.Count / threadCount;
                    var result = new Guid[filters.Count];

                    for (var i = 0; i < filters.Count; i++) {
                        var position = (i + offset) % filters.Count;
                        result[position] = filters[position].Identifier;
                    }

                    results[index] = result;
                }
                catch (Exception ex) {
                    lock (errors) {
                        errors.Add(ex);
                    }
                }
            })).ToList();

            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            Assert.Empty(errors);

            var expected = filters.Select(f => f.Identifier).ToArray();

            Assert.All(results, result => Assert.Equal(expected, result));
        }

        private sealed class ProbeFilter<T> : Filter
        {
            [FilterDistinctive]
            public string Value { get; set; } = "value";

            public override FilterScope FilterScope => FilterScope.OnAuthorityReceived;

            protected override bool InternalApply(
                ExchangeContext? exchangeContext, IAuthority authority, IExchange? exchange,
                IFilteringContext? filteringContext)
            {
                return true;
            }

            public override IEnumerable<FilterExample> GetExamples()
            {
                yield break;
            }
        }
    }
}
