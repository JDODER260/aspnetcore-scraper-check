using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using ScraperCheck.Testing;

namespace ScraperCheck.AspNetCore.Tests;

/// <summary>A small site with a bit of everything. "dotnet run" starts it by itself: everybody is asked on every page but the first.</summary>
public static class Site
{
    public static async Task Main(string[] args)
    {
        var app = Make(alone: true, args: args);
        if (await app.RunScraperCheckCommandAsync(args)) return;
        await app.RunAsync();
    }

    public static WebApplication Make(Action<ScraperCheckOptions>? change = null, Action<WebApplication>? before = null, Action<WebApplicationBuilder>? build = null, bool alone = false, string[]? args = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, ApplicationName = typeof(Site).Assembly.GetName().Name, Args = args });
        if (!alone) builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.SetMinimumLevel(LogLevel.Error);
        builder.Services.AddControllersWithViews();
        builder.Services.AddRazorPages();
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddSignalR();
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddSingleton(TestVisitors.Parts);
        builder.Services.AddScraperCheck(options =>
        {
            TestVisitors.SetUp(options);
            if (alone) (options.SiteKey, options.AddressHeader) = ("1x00000000000000000000AA", "X-Test-Address"); // Cloudflare's own key for tests
            change?.Invoke(options);
        });
        build?.Invoke(builder);
        var app = builder.Build();
        before?.Invoke(app);
        app.UseRouting();
        if (alone) app.Use((context, next) =>
        {
            context.Request.Headers["X-Test-Address"] = context.Request.Path == "/" ? TestVisitors.Home : TestVisitors.Cloud;
            return next(context);
        });
        app.UseScraperCheck();
        app.UseAuthentication(); // too late, on purpose
        app.UseAuthorization();
        app.UseAntiforgery();
        app.MapControllers();
        app.MapRazorPages();
        app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        app.MapHub<Chat>("/chat");
        app.MapGet("/minimal/{id}", (string id) => $"item {id}");
        app.MapGet("/hook", () => "hook").WithoutScraperCheck();
        app.MapPost("/minimal", () => "posted");
        app.MapGet("/signin", (HttpContext context) => context.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "me")], "test"))));
        return app;
    }
}

public sealed class Chat : Hub;

[Route("shop")]
public sealed class ShopController : Controller
{
    [HttpGet] public IActionResult Index() => View();
    [HttpGet("feed"), NoScraperCheck] public string Feed() => "feed";
}

[ApiController, Route("api/things")]
public sealed class ThingsController : ControllerBase
{
    [HttpGet] public string[] Get() => ["thing"];
}
