using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;

namespace ScraperCheck.AspNetCore;

/// <summary>Nobody is asked at this controller, action or Razor page: it is for programs.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class NoScraperCheckAttribute : Attribute;

/// <summary>Sends the check in place of the page, to who gets it.</summary>
internal sealed partial class ScraperCheckMiddleware(RequestDelegate next, HumanCheck check)
{
    internal static readonly object Asking = new();
    private static readonly PathString[] Frameworks = ["/_framework", "/_content", "/_blazor"]; // Blazor's own files and its connection

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsForPrograms(context) || await check.CheckAsync(VisitOf(context)).ConfigureAwait(false) is not { } answer) await next(context).ConfigureAwait(false);
        else if (answer.IsAsking && IsBlazorClick(context.Request)) context.Response.Headers.CacheControl = "no-store";
        else await Send(context, answer).ConfigureAwait(false);
    }

    /// <summary>A click inside a Blazor site: Blazor would put the check in the open page, where its box never appears. On an empty answer
    /// that isn't its own, it loads the whole page instead, and that gets the check.</summary>
    private static bool IsBlazorClick(HttpRequest request) =>
        HttpMethods.IsGet(request.Method) && request.Headers.Accept.ToString().Contains("blazor-enhanced-nav=on", StringComparison.Ordinal);

    /// <summary>What isn't a page, as far as ASP.NET Core can tell.</summary>
    private static bool IsForPrograms(HttpContext context)
    {
        if (Frameworks.Any(start => context.Request.Path.StartsWithSegments(start))) return true;
        if (context.WebSockets.IsWebSocketRequest) return true;
        return context.GetEndpoint()?.Metadata is { } known && (known.GetMetadata<NoScraperCheckAttribute>() is not null
            || known.GetMetadata<IApiBehaviorMetadata>() is not null // [ApiController]
            || known.GetMetadata<HubMetadata>() is not null
            || known.Any(one => one.GetType().FullName == "Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor")); // MapStaticAssets, .NET 9
    }

    private static Visit VisitOf(HttpContext context)
    {
        var request = context.Request;
        return new Visit
        {
            Method = request.Method,
            Target = request.PathBase.ToUriComponent() + request.Path.ToUriComponent() + request.QueryString.ToUriComponent(),
            IsHttps = request.IsHttps,
            RemoteAddress = context.Connection.RemoteIpAddress?.ToString() ?? "",
            Headers = request.Headers.SelectMany(header => header.Value.Select(value => new KeyValuePair<string, string>(header.Key, value ?? ""))),
            Prefix = request.PathBase.ToUriComponent(),
            Route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText,
            ReadBody = most => Body(context, most),
            Native = context,
            WillComeAgain = IsBlazorClick(request),
            Nonce = Nonce().Match(context.Response.Headers.ContentSecurityPolicy.ToString()).Groups[1].Value,
        };
    }

    [GeneratedRegex("'nonce-([A-Za-z0-9+/_=-]+)'")]
    private static partial Regex Nonce();

    private static async Task<byte[]> Body(HttpContext context, int most)
    {
        if (context.Features.Get<IFormFeature>()?.Form is { } form) // something before this has read it
        {
            return Encoding.UTF8.GetBytes(string.Join('&', form.Select(one => $"{Uri.EscapeDataString(one.Key)}={Uri.EscapeDataString(one.Value.ToString())}")));
        }
        var bytes = new byte[most];
        return bytes[..await context.Request.Body.ReadAtLeastAsync(bytes, most, throwOnEndOfStream: false, context.RequestAborted).ConfigureAwait(false)];
    }

    private async Task Send(HttpContext context, Answer answer)
    {
        var response = context.Response;
        response.StatusCode = answer.Status;
        foreach (var (name, value) in answer.Headers)
        {
            if (name is "Set-Cookie" or "Vary") response.Headers.Append(name, value);
            else response.Headers[name] = value;
        }
        if (answer.IsAsking)
        {
            context.Items[Asking] = true;
            LetTheBoxIn(response);
            response.OnStarting(() => // for a policy that is only added at the end
            {
                LetTheBoxIn(response);
                return Task.CompletedTask;
            });
        }
        await response.WriteAsync(answer.Body, context.RequestAborted).ConfigureAwait(false);
    }

    private void LetTheBoxIn(HttpResponse response)
    {
        foreach (var name in new[] { "Content-Security-Policy", "Content-Security-Policy-Report-Only" })
        {
            if (response.Headers.TryGetValue(name, out var policies)) response.Headers[name] = policies.Select(one => check.ContentSecurityPolicy(one ?? "")).ToArray();
        }
    }
}
