# ScraperCheck.AspNetCore

An **"Are you human?" page for the visitors of your ASP.NET Core or Blazor site who look like scrapers and AI crawlers**, and only for them.
For MVC, Razor Pages, Blazor and minimal APIs.

Most people never see it. A visitor who does ticks a box once and isn't asked again for 12 hours. **No address is ever blocked**:
everybody gets the check instead, so a real person behind a VPN can go on.

## Set it up

```
dotnet add package ScraperCheck.AspNetCore
```

1. Make two free keys for your site at [Cloudflare Turnstile](https://www.cloudflare.com/products/turnstile/) (or hCaptcha, or reCAPTCHA v2).
   Your site doesn't have to be behind Cloudflare.
2. In `appsettings.json`. Keep the secret key out of it: user secrets, or `ScraperCheck__SecretKey` in the environment.

```json
"ScraperCheck": {
  "SiteKey": "...",
  "ListsFile": "App_Data/addresses.bin",
  "AutoUpdate": true,
  "AddressHeader": "X-Real-IP",
  "ExemptPaths": ["/api/", "/webhooks/"],
  "Contact": "help@example.com"
}
```

   `AddressHeader` is what your own proxy writes the visitor's address in. Leave it out without a proxy, or if you use `UseForwardedHeaders`.

3. In `Program.cs`:

```csharp
builder.Services.AddScraperCheck();

var app = builder.Build();
app.UseStaticFiles();      // if you have it: before the check
app.UseAuthentication();   // the same
app.UseScraperCheck();
app.UseAuthorization();
// ... your pages
```

With `AutoUpdate` the site downloads the address lists as it starts, and every week. Until there are keys and lists, nobody is asked anything. To see who
would be asked first, set `"OnlyWatch": true`.

**An API isn't a page.** Programs are supposed to use it. Controllers with `[ApiController]` are never asked. For the rest there is `ExemptPaths`,
`[NoScraperCheck]` on a controller, action or Razor page, and `.WithoutScraperCheck()` on what you map:

```csharp
app.MapGet("/status", () => "fine").WithoutScraperCheck();
```

## Who is asked

Programs that say they are scrapers, addresses of known scrapers, rented servers, VPNs and Tor, browsers that don't send what a real one always
sends, whoever asks for hidden files like `/.env`, and anybody who opens more than 60 different pages in a minute.

**Never asked:** people who are signed in, whoever passed, the real crawlers of Google, Bing, Apple and DuckDuckGo, uptime monitors, your own server,
and anything but opening a page. When something breaks (the store, the lists, the provider), the visitor gets through.

## What it does by itself

* **Signed in:** whoever is signed in with your default scheme (Identity, cookies) is never asked. Something else: `options.SignedIn`.
* **Blazor:** its files, its connection and SignalR are left alone. A visitor who clicks a link inside the site gets the check as a whole page, and
  goes on from there.
* **Content-Security-Policy:** the check's box is let in on the check page, and only there, if your policy is set before `UseScraperCheck`. One that is only
  added as the answer is sent: change it with `HumanCheck.ContentSecurityPolicy(policy)` when `context.IsScraperCheckPage()`.
* **Antiforgery** doesn't get in the way of the check's form.
* **Under a path** (`UsePathBase`) it works too.

## Settings and the rest

[Every setting](https://github.com/JDODER260/scraper-check-dotnet#settings), and sharing the counts between servers with Redis, are explained at ScraperCheck, which holds all the rules. Functions are set in code, and get the `HttpContext`:

```csharp
builder.Services.AddScraperCheck(options =>
{
    options.OnAsked = (context, reason) => { ... };
});
```

With `if (await app.RunScraperCheckCommandAsync(args)) return;` before `app.Run()` your site has these commands:

```
dotnet MySite.dll scraper-check update-lists              download the address lists now
dotnet MySite.dll scraper-check explain 203.0.113.9       would this address be asked, and why?
dotnet MySite.dll scraper-check report                    who was asked, day by day (needs Redis)
dotnet MySite.dll scraper-check kept-about 203.0.113.9    what is kept about somebody, --delete takes it away
```

For robots.txt: `string.Join('\n', check.RobotsLines())`, with the `HumanCheck` from your services, asks the AI crawlers to stay out.

* Your server sends nothing about your visitors to anybody. Only who is asked meets the provider, who then sees their address and browser.
* It keeps no log of visits. It counts pages for an hour, and keeps the addresses it caught for `KeepDays`. Say so in your
  [privacy policy](https://jdoder260.github.io/django-scraper-check/legal/).
* **Not in this version**, but in [the one for Django](https://github.com/JDODER260/django-scraper-check): learning from your own visits, and admin pages.
* A scraper that runs a real browser on a home connection and reads slowly gets in. This makes copying a whole site slow and dear, not impossible.
* .NET 8 or newer.

## Use at your own risk

This comes as it is, with no warranty. You are responsible for your own site and for keeping to the laws that apply to it. As far as the law allows, the
authors aren't liable for anything that comes from using it. [The whole notice](https://github.com/JDODER260/aspnetcore-scraper-check/blob/main/DISCLAIMER.md).

[MIT](https://github.com/JDODER260/aspnetcore-scraper-check/blob/main/LICENSE). This project has nothing to do with Cloudflare, hCaptcha, Google, Microsoft or any other company named here.
