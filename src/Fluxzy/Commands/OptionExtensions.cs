// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.CommandLine;
using System.CommandLine.Invocation;
using System.Linq;

namespace Fluxzy.Cli.Commands
{
    public static class OptionExtensions
    {
        public static Option<T> Get<T>(this IEnumerable<Option> options, string name)
        {
            return options.OfType<Option<T>>().First(t => t.Name == name);
        }

        public static T Value<T>(this InvocationContext context, string name)
        {
            var command = context.ParseResult.CommandResult.Command;

            var option = command.Options.Get<T>(name);

            return (T) context.ParseResult.GetValueForOption(option)!;
        }

        /// <summary>
        /// Same as <see cref="Value{T}" /> but yields default(T) when the invoked command does not
        /// declare the option
        /// </summary>
        public static T ValueOrDefault<T>(this InvocationContext context, string name)
        {
            var command = context.ParseResult.CommandResult.Command;

            var option = command.Options.OfType<Option<T>>().FirstOrDefault(t => t.Name == name);

            if (option == null) {
                return default!;
            }

            return (T) context.ParseResult.GetValueForOption(option)!;
        }
    }
}
