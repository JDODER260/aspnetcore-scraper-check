using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Configuration;
using ScraperCheck.Testing;
using Xunit;
using static ScraperCheck.Testing.TestVisitors;

namespace ScraperCheck.AspNetCore.Tests;

public class SiteTests
{
    private const string Human = "/are-you-human/";

    private sealed class Running(WebApplication app) : IAsyncDisposable
    {
        public WebApplication App => app;
        public string Url => app.Urls.First();
        public HttpClient Client { get; } = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

        public static async Task<Running> Start(Action<ScraperCheckOptions>? change = null, Action<WebApplication>? before = null, Action<WebApplicationBuilder>? build = null)
        {
            var app = Site.Make(change, before, build);
            await app.StartAsync();
            return new Running(app);
        }

        public async Task<HttpResponseMessage> Get(string path, string address = Home, HttpMethod? method = null, HttpContent? body = null, params (string, string)[] headers)
        {
            var request = new HttpRequestMessage(method ?? HttpMethod.Get, Url + path) { Content = body };
            foreach (var (name, value) in Browser) request.Headers.TryAddWithoutValidation(name, value);
            request.Headers.Add("X-Real-IP", address);
            foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
            return await Client.SendAsync(request);
        }

        public Task<HttpResponseMessage> Pass(string next = "/", string prefix = "") => Get(prefix + Human, Cloud, HttpMethod.Post, new FormUrlEncodedContent(GoodForm(next, "cloud")));
        public async Task<int> Status(string path, string address = Cloud) => (int)(await Get(path, address)).StatusCode;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Every_kind_of_page()
    {
        await using var site = await Running.Start();
        foreach (var (path, words) in new[] { ("/", "First page"), ("/second", "Second page"), ("/shop", "The shop"), ("/About", "About us"), ("/minimal/5", "item 5") })
        {
            Assert.Contains(words, await (await site.Get(path)).Content.ReadAsStringAsync());
            var asked = await site.Get(path, Cloud);
            var body = await asked.Content.ReadAsStringAsync();
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, asked.StatusCode));
            Assert.Contains($"name=\"next\" value=\"{path}\"", body);
            Assert.DoesNotContain(words, body);
            Assert.True(asked.Headers.CacheControl!.NoStore);
        }
        Assert.Equal(200, await site.Status($"{Human}style.css"));
    }

    [Fact]
    public async Task Passing()
    {
        await using var site = await Running.Start();
        var passed = await site.Pass("/shop?a=caf\u00e9&b=1");
        Assert.Equal((HttpStatusCode.SeeOther, "/shop?a=caf%C3%A9&b=1"), (passed.StatusCode, passed.Headers.Location!.OriginalString));
        var cookie = passed.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Assert.Equal(HttpStatusCode.OK, (await site.Get("/shop", Cloud, headers: ("Cookie", cookie))).StatusCode);
        Assert.Equal(403, await site.Status("/shop"));
    }

    [Fact]
    public async Task A_click_inside_a_Blazor_site()
    {
        await using var site = await Running.Start();
        var accept = ("Accept", "text/html; blazor-enhanced-nav=on");
        Assert.Contains("Second page", await (await site.Get("/second", headers: accept)).Content.ReadAsStringAsync());
        var asked = await site.Get("/second", Cloud, headers: accept);
        Assert.Equal((HttpStatusCode.OK, "", false), (asked.StatusCode, await asked.Content.ReadAsStringAsync(), asked.Headers.Contains("blazor-enhanced-nav")));
        Assert.Equal(403, await site.Status("/second"));
        Assert.Equal(1, (await site.App.Services.GetRequiredService<HumanCheck>().TotalsAsync(1)).Single().Value["cloud"]);
    }

    [Fact]
    public async Task What_programs_use()
    {
        await using var site = await Running.Start(build: builder => builder.Services.AddSingleton<Microsoft.AspNetCore.Hosting.IStartupFilter, WebSocketsFirst>());
        foreach (var path in new[] { "/api/things", "/hook", "/shop/feed", "/_framework/blazor.web.js" }) Assert.NotEqual((path, 403), (path, await site.Status(path)));
        Assert.Equal("posted", await (await site.Get("/minimal", Cloud, HttpMethod.Post)).Content.ReadAsStringAsync());
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("X-Real-IP", Cloud);
        await socket.ConnectAsync(new Uri(site.Url.Replace("http", "ws") + "/chat"), CancellationToken.None);
        Assert.Equal(WebSocketState.Open, socket.State);
    }

    private sealed class WebSocketsFirst : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => { app.UseWebSockets(); next(app); };
    }

    [Fact]
    public async Task Signed_in_people_are_never_asked()
    {
        await using var site = await Running.Start();
        var cookie = (await site.Get("/signin")).Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        Assert.Equal(HttpStatusCode.OK, (await site.Get("/shop", Cloud, headers: ("Cookie", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.Get("/shop", Cloud, headers: ("Cookie", cookie[..^9] + "forgedxyz"))).StatusCode);
    }

    [Fact]
    public async Task Under_a_path_and_behind_a_proxy()
    {
        await using var site = await Running.Start(options => options.AddressHeader = "", app =>
        {
            app.UsePathBase("/sub");
            app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto });
        });
        var asked = await site.Get("/sub/shop", headers: ("X-Forwarded-For", Cloud));
        var body = await asked.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Forbidden, asked.StatusCode);
        Assert.Contains("action=\"/sub/are-you-human/\"", body);
        Assert.Contains("value=\"/sub/shop\"", body);
        Assert.Equal(HttpStatusCode.SeeOther, (await site.Pass("/sub/shop", "/sub")).StatusCode);
    }

    [Fact]
    public async Task A_policy_lets_the_box_in_on_the_check_only()
    {
        await using var site = await Running.Start(before: app => app.Use((context, next) =>
        {
            context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'nonce-abc123'";
            return next(context);
        }));
        async Task<string> Policy(string address) => (await site.Get("/shop", address)).Headers.GetValues("Content-Security-Policy").Single();
        Assert.Equal("default-src 'self'; script-src 'self' 'nonce-abc123'", await Policy(Home));
        Assert.Contains("frame-src 'self' https://challenges.cloudflare.com", await Policy(Cloud));
        Assert.Contains("nonce=\"abc123\"", await (await site.Get("/shop", Cloud)).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_form_that_was_read_before()
    {
        await using var site = await Running.Start(before: app => app.Use(async (context, next) =>
        {
            if (context.Request.HasFormContentType) await context.Request.ReadFormAsync();
            await next(context);
        }));
        Assert.Equal("/shop?a=1&b=2", (await site.Pass("/shop?a=1&b=2")).Headers.Location!.OriginalString);
    }

    [Fact]
    public async Task Settings_from_the_configuration()
    {
        static Action<WebApplicationBuilder> With(params (string, string?)[] rows) => builder =>
            builder.Configuration.AddInMemoryCollection(rows.Select(row => new KeyValuePair<string, string?>($"ScraperCheck:{row.Item1}", row.Item2)));
        await using var site = await Running.Start(build: With(("ExemptPaths:0", "/minimal/"), ("PassHours", "3"), ("Provider", "HCaptcha"), ("HomeCountries:0", "CA"), ("ExtraLists:mine:Group", "vpn"), ("ExtraLists:mine:Url", "https://x.example")));
        Assert.Equal(200, await site.Status("/minimal/5"));
        var options = site.App.Services.GetRequiredService<HumanCheck>().Options;
        Assert.Equal((3, CheckProvider.HCaptcha, "CA", "vpn"), (options.PassHours, options.Provider, options.HomeCountries!.Single(), options.ExtraLists["mine"].Group));
        Assert.ThrowsAny<InvalidOperationException>(() => Site.Make(build: With(("ExemptPath:0", "/api/"))));
        Assert.Throws<ScraperCheckOptionsException>(() => Site.Make(build: With(("ExemptPaths:0", "api"))));
    }

    [Fact]
    public async Task Commands()
    {
        await using var app = Site.Make();
        Assert.False(await app.RunScraperCheckCommandAsync(["something"]));
        Assert.True(await app.RunScraperCheckCommandAsync(["scraper-check", "explain", Cloud]));
        Assert.Equal(0, Environment.ExitCode);
    }
}
