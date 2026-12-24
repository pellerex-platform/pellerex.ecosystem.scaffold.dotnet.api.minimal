using CommonLibrary.Extensions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using System.Diagnostics;
using System.Linq;

namespace RepoUniquePascalIdentifier.Configuration
{
    /// <summary>
    /// Names the request the app is serving, such as GET /v1/orders/{id}, on what the app sends to
    /// its shard's node collector. On Azure the log store itself writes the name of a request on
    /// every record made while it is served. On AWS nothing does, so the app writes it on the
    /// request's own span, on each log line and on the span of each outgoing call.
    /// <code>
    ///   routing finds the route of a request
    ///        |
    ///   Startup.Traces writes the name (Build) on the request's span
    ///        |
    ///   a log line (NodeCollectorLogSink) or an outgoing call (Startup.Traces) is recorded
    ///        |
    ///   it takes the name from the request's span (Find), and none when there is no request, or
    ///   its route is not known yet
    /// </code>
    /// The span holds the name because it is what every step of a request can reach, whichever
    /// thread it runs on, so a line has the name of the request whose trace id it carries.
    /// </summary>
    public static class RequestOperationName
    {
        /// <summary>
        /// The attribute that holds the name. The Logs page finds and groups the records of an app
        /// on AWS by it, so every API template writes it with this spelling.
        /// </summary>
        public const string Attribute = "RequestOperation";

        // The word that marks the part of a route that holds the version of a call, as in the
        // prefix of every route: /v{version:apiVersion} (Startup.ConfigureVersioning).
        private const string VersionConstraint = "apiVersion";

        /// <summary>
        /// The name of a request whose route has been looked for: the method, a space, and the
        /// route with its slash in front and the version of the call filled in. It is never the
        /// address as it was called, which can hold an id or a person's details. A call that
        /// matches no route is named by its method alone.
        /// </summary>
        public static string Build(HttpContext context)
        {
            var method = HttpMethods.GetCanonicalizedValue(context.Request.Method);

            if (context.GetEndpoint() is not RouteEndpoint endpoint)
            {
                return method;
            }

            var segments = endpoint.RoutePattern.PathSegments.Select(segment =>
                string.Concat(segment.Parts.Select(part => WritePart(part, context)))
            );

            return $"{method} /{string.Join('/', segments)}";
        }

        /// <summary>
        /// The name written on the span of the request the given span belongs to, itself included.
        /// Null outside a request, before the route is known, and once the request is over.
        /// </summary>
        public static string Find(Activity span)
        {
            for (var current = span; current.IsFull(); current = current.Parent)
            {
                if (!current.IsStopped && current.GetTagItem(Attribute) is string name)
                {
                    return name;
                }
            }

            return null;
        }

        // A part of the route as the name writes it: its own text, the version of the call, or the
        // name of a value between braces, without the rule the value must meet ({id:int} is {id}).
        private static string WritePart(RoutePatternPart part, HttpContext context)
        {
            return part switch
            {
                RoutePatternParameterPart parameter when HoldsTheVersion(parameter) => context.GetRequestedApiVersion()?.ToString(),
                RoutePatternParameterPart parameter => $"{{{parameter.Name}}}",
                RoutePatternLiteralPart literal => literal.Content,

                // The dot between two values, as in {name}.{extension?}: the one kind of part left.
                _ => ((RoutePatternSeparatorPart)part).Content,
            };
        }

        private static bool HoldsTheVersion(RoutePatternParameterPart parameter)
        {
            return parameter.ParameterPolicies.Any(policy => policy.Content == VersionConstraint);
        }
    }
}
