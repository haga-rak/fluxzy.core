// Copyright 2021 - Haga Rakotoharivelo - https://github.com/haga-rak

using System.Collections.Generic;
using System.Threading.Tasks;
using Fluxzy.Clients.Headers;
using Fluxzy.Core;
using Fluxzy.Core.Breakpoints;

namespace Fluxzy.Rules.Actions
{
    /// <summary>
    ///     Set the Authorization header of the request to a Bearer token. An Authorization header sent by the
    ///     client is replaced. The token accepts variables, as <c>${env.API_TOKEN}</c>.
    /// </summary>
    [ActionMetadata(
        "Set the Authorization header of the request to a Bearer token. " +
        "An Authorization header sent by the client is replaced. " +
        "The token accepts variables, as `${env.API_TOKEN}`.")]
    public class AddAuthorizationBearerAction : Action
    {
        public AddAuthorizationBearerAction(string token)
        {
            Token = token;
        }

        /// <summary>
        ///    Bearer token
        /// </summary>
        [ActionDistinctive(Description = "The token, without the `Bearer` prefix. Accepts variables.")]
        public string Token { get; set; }

        public override FilterScope ActionScope => FilterScope.RequestHeaderReceivedFromClient;

        public override string DefaultDescription => "Add bearer auth.";
        
        public override ValueTask InternalAlter(
            ExchangeContext context, Exchange? exchange, Connection? connection, FilterScope scope,
            BreakPointManager breakPointManager)
        {
            context.RequestHeaderAlterations.Add(new HeaderAlterationReplace(
                "Authorization",
                $"Bearer {Token.EvaluateVariable(context)}", true));

            return default;
        }

        public override IEnumerable<ActionExample> GetExamples()
        {
            yield return new ActionExample("Add Authorization Bearer token to the request header",
                new AddAuthorizationBearerAction("your_token_here"));

            yield return new ActionExample(
                "Take the token from an environment variable of the fluxzy process, so that the rule file holds no secret",
                new AddAuthorizationBearerAction("${env.API_TOKEN}"));
        }
    }
}
