using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ScraperCheck;
using ScraperCheck.AspNetCore;

namespace Microsoft.AspNetCore.Builder;

/// <summary>Setting scraper-check up.</summary>
public static class ScraperCheckExtensions
{
    /// <summary>Adds the check. It reads the section "ScraperCheck" of your configuration (appsettings.json, user secrets, the
    /// environment), and then calls configure.
    ///
    /// Whoever is signed in is never asked, unless you set SignedIn yourself. The functions get the HttpContext.</summary>
    public static IServiceCollection AddScraperCheck(this IServiceCollection services, Action<ScraperCheckOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(provider => Make(provider, configure));
        services.AddHostedService<ListsWorker>();
        return services;
    }

    private static HumanCheck Make(IServiceProvider provider, Action<ScraperCheckOptions>? configure)
    {
        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("ScraperCheck");
        var options = new ScraperCheckOptions
        {
            Warn = text => logger.LogWarning("{Message}", text),
            Error = (text, error) => logger.LogError(error, "{Message}", text),
            SignedIn = context => IsSignedIn((HttpContext)context!),
            Store = provider.GetService<IStore>(),
        };
        // A misspelt setting is an error, not a surprise.
        provider.GetService<IConfiguration>()?.GetSection("ScraperCheck").Bind(options, binder => binder.ErrorOnUnknownConfiguration = true);
        configure?.Invoke(options);
        if (options.ListsFile.Length > 0 && provider.GetService<IHostEnvironment>() is { } site) options.ListsFile = Path.Combine(site.ContentRootPath, options.ListsFile);
        return new HumanCheck(options, provider.GetService<HumanCheckParts>());
    }

    /// <summary>Asked only about somebody who is about to get the check, so it may take a moment.</summary>
    private static async Task<bool> IsSignedIn(HttpContext context)
    {
        if (context.User.Identities.Any(one => one.IsAuthenticated)) return true;
        // UseAuthentication comes later, or isn't there.
        if (context.RequestServices.GetService<IAuthenticationSchemeProvider>() is not { } schemes) return false;
        if (await schemes.GetDefaultAuthenticateSchemeAsync().ConfigureAwait(false) is not { } scheme) return false;
        return (await context.AuthenticateAsync(scheme.Name).ConfigureAwait(false)).Succeeded;
    }

    /// <summary>Puts the check before what comes after this: your pages. It goes after UseStaticFiles, UseForwardedHeaders and
    /// UseAuthentication, if you have those.</summary>
    public static IApplicationBuilder UseScraperCheck(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var check = app.ApplicationServices.GetService<HumanCheck>() ?? throw new InvalidOperationException("Call builder.Services.AddScraperCheck() first.");
        return app.UseMiddleware<ScraperCheckMiddleware>(check);
    }

    /// <summary>Never asks anybody at these addresses: an API, a webhook, a download. For a controller or a Razor page there is
    /// [NoScraperCheck].</summary>
    public static T WithoutScraperCheck<T>(this T endpoints) where T : IEndpointConventionBuilder
    {
        endpoints.Add(endpoint => endpoint.Metadata.Add(new NoScraperCheckAttribute()));
        return endpoints;
    }

    /// <summary>Whether the answer to this request is the check's own page.</summary>
    public static bool IsScraperCheckPage(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.ContainsKey(ScraperCheckMiddleware.Asking);
    }

    /// <summary>Does "scraper-check update-lists", explain, report or kept-about, if that is what the program was started with, and
    /// says whether it was: <code>if (await app.RunScraperCheckCommandAsync(args)) return;</code></summary>
    public static async Task<bool> RunScraperCheckCommandAsync(this IHost app, string[] args)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (args is not ["scraper-check", ..]) return false;
        Environment.ExitCode = await app.Services.GetRequiredService<HumanCheck>().RunCommandAsync(args[1..]).ConfigureAwait(false);
        return true;
    }
}

/// <summary>Reads the lists as the site starts, and with AutoUpdate keeps them new, visitors or not.</summary>
internal sealed class ListsWorker(HumanCheck check) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var hourly = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do await check.IsOnAsync().ConfigureAwait(false);
            while (await hourly.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // The site is stopping.
        }
    }
}
