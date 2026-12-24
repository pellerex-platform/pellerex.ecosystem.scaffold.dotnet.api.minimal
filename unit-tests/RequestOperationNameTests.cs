using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using RepoUniquePascalIdentifier.Configuration;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace RepoUniquePascalIdentifier.UnitTests
{
    /// <summary>
    /// The name <see cref="RequestOperationName"/> gives a request, for the kinds of route the
    /// template has none of and a developer may add. The names of the template's own calls, with
    /// their version, are read from what the app sends, in <see cref="NodeCollectorTraceTests"/>.
    /// </summary>
    public class RequestOperationNameTests
    {
        [Test]
        [Arguments("GET", "/", "GET /")]
        [Arguments("get", "/orders", "GET /orders")]
        [Arguments("POST", "orders/{id:int:min(1)}/lines/{line?}", "POST /orders/{id}/lines/{line}")]
        [Arguments("GET", "files/{name}.{extension?}", "GET /files/{name}.{extension}")]
        [Arguments("GET", "orders/{id:guid}", "GET /orders/{id}")]
        [Arguments("GET", "files/{*path}", "GET /files/{path}")]
        [Arguments("GET", "files/{**path}", "GET /files/{path}")]
        [Arguments("GET", "reports/{year=2026}", "GET /reports/{year}")]
        public async Task Name_IsTheMethodAndTheRouteWithEachValueByItsNameAlone_WhateverRulesTheRouteSets(string method, string route, string expected)
        {
            var context = new DefaultHttpContext();

            context.Request.Method = method;

            context.SetEndpoint(new RouteEndpoint(_ => Task.CompletedTask, RoutePatternFactory.Parse(route), 0, null, null));

            await Assert.That(RequestOperationName.Build(context)).IsEqualTo(expected);
        }
    }
}
