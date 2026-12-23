// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System;
using System.Collections.Generic;
using Fluxzy.Core;

namespace Fluxzy.Tests._Fixtures
{
    /// <summary>
    ///     The environment of the process, with a few variables overridden
    /// </summary>
    internal class OverlayEnvironmentProvider : EnvironmentProvider
    {
        private readonly Dictionary<string, string> _overrides;

        public OverlayEnvironmentProvider(Dictionary<string, string> overrides)
        {
            _overrides = overrides;
        }

        public override string? GetEnvironmentVariable(string variable)
        {
            return _overrides.TryGetValue(variable, out var value)
                ? value
                : Environment.GetEnvironmentVariable(variable);
        }
    }
}
