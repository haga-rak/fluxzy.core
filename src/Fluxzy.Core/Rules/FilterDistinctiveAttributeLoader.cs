// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Reflection;
using Fluxzy.Misc;
using Fluxzy.Rules.Filters;

namespace Fluxzy.Rules
{
    public static class FilterDistinctiveAttributeLoader
    {
        // Read by every thread that serializes a filter: the identifier is computed at each read
        private static readonly ConcurrentDictionary<Type, PropertyInfo[]> ExistingProperties = new();

        public static Guid BuildDistinctiveIdentifier(this Filter filter)
        {
            var filterType = filter.GetType();

            // Two threads may both build the list of a type seen for the first time: it is the same list
            var properties = ExistingProperties.GetOrAdd(filterType, static type =>
                type.GetProperties()
                    .Where(p => p.GetCustomAttribute<FilterDistinctiveAttribute>(true) != null)
                    .OrderBy(p => p.Name)
                    .ToArray());

            var identifier = filterType.Name + string.Join("",
                properties.Select(p => p.GetValue(filter)?.ToString() ?? string.Empty));

            return identifier.GetMd5Guid();
        }
    }
}
