# API Proxy Deployment Guide (Azure Functions)

This guide shows you how to deploy the secure API proxy backend using **Microsoft Azure Functions** directly from Visual Studio 2026.

Azure Functions consumption tier is **free for the first 1,000,000 requests per month**, meaning this setup will be completely free of cost for your app's users.

---

## Step 1: Create the Azure Functions Project in Visual Studio 2026
1. Open Visual Studio 2026 and select **Create a new project**.
2. Search for **Azure Functions** (C#) and click **Next**.
3. Name your project (e.g., `LumiereProxy`) and place it in a separate folder.
4. Select **.NET 10.0 - Isolated Worker**.
5. Set the trigger type to **Http trigger**.
6. Set the **Authorization level** to **Anonymous** (the proxy will verify the custom token in code) and click **Create**.

---

## Step 2: Implement the Proxy Code
Replace the default code in `Function1.cs` (or create a new file named `LumiereProxy.cs`) with the following C# implementation:

```csharp
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Lumiere.Proxy
{
    public class ApiProxyFunction
    {
        private readonly ILogger<ApiProxyFunction> _logger;
        private readonly HttpClient _httpClient;

        public ApiProxyFunction(ILogger<ApiProxyFunction> logger, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _httpClient = httpClientFactory.CreateClient();
        }

        [Function("Proxy")]
        public async Task<IActionResult> Run(
            [HttpTrigger(AuthorizationLevel.Anonymous, "get", "post", Route = "{service}/{*remainder}")] HttpRequest req,
            string service,
            string remainder)
        {
            // 1. Verify Secret App Token (prevents scrapers from abusing your proxy)
            if (!req.Headers.TryGetValue("X-Lumiere-App-Token", out var appToken) || 
                appToken != Environment.GetEnvironmentVariable("APP_TOKEN"))
            {
                return new UnauthorizedResult();
            }

            var query = req.QueryString.Value ?? "";
            string targetUrl = "";
            HttpResponseMessage response;

            try
            {
                switch (service.ToLower())
                {
                    case "tmdb":
                        string tmdbKey = Environment.GetEnvironmentVariable("TMDB_API_KEY") ?? "";
                        string connector = remainder.Contains("?") ? "&" : "?";
                        targetUrl = $"https://api.tmdb.org/3/{remainder}{query}{connector}api_key={tmdbKey}";
                        response = await _httpClient.GetAsync(targetUrl);
                        break;

                    case "watchmode":
                        string watchmodeKey = Environment.GetEnvironmentVariable("WATCHMODE_API_KEY") ?? "";
                        string wConnector = remainder.Contains("?") ? "&" : "?";
                        targetUrl = $"https://api.watchmode.com/v1/{remainder}{query}{wConnector}apiKey={watchmodeKey}";
                        response = await _httpClient.GetAsync(targetUrl);
                        break;

                    case "musicapi":
                        string musicClientId = Environment.GetEnvironmentVariable("MUSIC_CLIENT_ID") ?? "";
                        targetUrl = $"https://api.musicapi.com/public/{remainder}{query}";
                        var method = req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                            ? HttpMethod.Post
                            : HttpMethod.Get;
                        using (var musicReq = new HttpRequestMessage(method, targetUrl))
                        {
                            musicReq.Headers.Add("Authorization", $"Token {musicClientId}");
                            if (method == HttpMethod.Post)
                            {
                                using var reader = new StreamReader(req.Body);
                                musicReq.Content = new StringContent(await reader.ReadToEndAsync(), System.Text.Encoding.UTF8, "application/json");
                            }
                            response = await _httpClient.SendAsync(musicReq);
                        }
                        break;

                    case "gemini":
                        string geminiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? "";
                        string gConnector = query.Contains("?") || remainder.Contains("?") ? "&" : "?";
                        targetUrl = $"https://generativelanguage.googleapis.com/{remainder}{query}{gConnector}key={geminiKey}";
                        if (req.Method.Equals("POST", StringComparison.OrdinalIgnoreCase))
                        {
                            using var reader = new StreamReader(req.Body);
                            using var gContent = new StringContent(await reader.ReadToEndAsync(), System.Text.Encoding.UTF8, "application/json");
                            response = await _httpClient.PostAsync(targetUrl, gContent);
                        }
                        else
                        {
                            response = await _httpClient.GetAsync(targetUrl);
                        }
                        break;

                    default:
                        return new NotFoundObjectResult("Service Route Not Found");
                }

                var content = await response.Content.ReadAsStringAsync();
                var result = new ContentResult
                {
                    Content = content,
                    ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json",
                    StatusCode = (int)response.StatusCode
                };
                return result;
            }
            catch (Exception ex)
            {
                return new BadRequestObjectResult($"Proxy Error: {ex.Message}");
            }
        }
    }
}
```

> [!TIP]
> Ensure you add the HTTP Client Factory dependency in `Program.cs`:
> ```csharp
> var host = new HostBuilder()
>     .ConfigureFunctionsWebApplication()
>     .ConfigureServices(services => {
>         services.AddHttpClient();
>     })
>     .Build();
> ```

---

## Step 3: Publish to Azure
1. Right-click the `LumiereProxy` project in Visual Studio.
2. Select **Publish...**
3. Select **Azure** $\rightarrow$ **Azure Function App (Windows)**.
4. Sign in to your Azure account and select/create a free-tier App Service Plan.
5. Click **Publish**.

> [!IMPORTANT]
> The Function App must use **.NET 10 isolated worker** on **Functions runtime 4.x**. For a Windows Function App, set the stack version to `.NET 10` (equivalent site setting: `netFrameworkVersion=v10.0`) before publishing. Linux Consumption does not support .NET 10; use Windows or a Flex Consumption plan instead.

---

## Step 4: Configure App Settings on Azure Portal
Open the [Azure Portal](https://portal.azure.com/), find your Function App, and go to **Settings** $\rightarrow$ **Configuration** $\rightarrow$ **Application Settings**. Add the following key-value pairs:

* `FUNCTIONS_WORKER_RUNTIME`: `dotnet-isolated`
* `APP_TOKEN`: `<YOUR_RANDOM_APP_TOKEN>` *(generate a fresh random token and store it only in Azure App Settings and local/CI secrets — never commit it to Git)*
* `TMDB_API_KEY`: *Your Key*
* `WATCHMODE_API_KEY`: *Your Key*
* `GEMINI_API_KEY`: *Your Key*
* `MUSIC_CLIENT_ID`: *Your MusicAPI Client ID (for `/public/*` Token auth)*
* `MUSIC_KEY_ID` / `MUSIC_PRIVATE_KEY_PEM`: *(Optional — only needed for ES256 user-scoped `/api/*` routes)*
* `SPOTIFY_CLIENT_ID` / `SPOTIFY_CLIENT_SECRET`: *Spotify Developer app credentials (powers `spotify/*` ISRC & catalog deep-link resolution; note Spotify requires an active **Spotify Premium** subscription on the developer app owner's account for Web API requests, otherwise `api.spotify.com` returns `403` and Lumiere falls back cleanly to MusicBrainz ISRC + Wikidata + web search)*
* `YOUTUBE_API_KEY`: *Free Google Cloud YouTube Data API v3 key (powers `youtube/*` official Music video/channel/playlist deep links)*
* `TIDAL_CLIENT_ID` / `TIDAL_CLIENT_SECRET`: *Free TIDAL Developer app credentials (powers `tidal/*` ISRC & catalog deep links)*
* `DISCOGS_TOKEN`: *Free Discogs personal access token (powers `discogs/*` production & studio credits)*
* `GENIUS_ACCESS_TOKEN`: *Free Genius **Client Access Token** generated via **Generate Access Token** at `genius.com/api-clients` (do **not** paste Client ID or Client Secret, which yields `401 invalid_token`)*

> [!NOTE]
> Use [LumiereProxy.cs](file:///V:/Projects/Lumiere/LumiereProxy/LumiereProxy.cs) as the canonical proxy implementation (which includes SSRF guards, header forwarding, semantic `502`/`504` status handling, `412` missing-key fast-skip responses, MusicAPI `Token` + ES256 `Bearer` support, and Music deep-link/credits OAuth2/API routes for `spotify`, `youtube`, `tidal`, `discogs`, and `genius`). Keep all provider keys strictly inside `LumiereProxy` Application Settings—never embed them in the desktop client or Settings UI.

---

## Step 5: Update the Client App
1. Copy the Function App's base URL (e.g., `https://lumiere-proxy.azurewebsites.net/api`).
2. Open your local `appsettings.json` file.
3. Paste the URL under `"ProxyBaseUrl"`:
   ```json
   "UseProxy": true,
   "ProxyBaseUrl": "https://lumiere-proxy.azurewebsites.net/api"
   ```

---

## Security & Threat Model (`X-Lumiere-App-Token`)

- **What `X-Lumiere-App-Token` protects against:** Stops unauthenticated internet scanners, random bots, and accidental cross-origin requests from hitting upstream quotas. Verified with constant-time comparison (`CryptographicOperations.FixedTimeEquals`) and fails closed (`401`) when `APP_TOKEN` is unset.
- **What it does *not* protect against:** Any shared secret shipped inside a desktop client binary can be extracted by a determined reverse-engineer. Treat `X-Lumiere-App-Token` as an **abuse-friction token**, not cryptographic user authentication.
- **Mitigations already enforced in [LumiereProxy.cs](file:///V:/Projects/Lumiere/LumiereProxy/LumiereProxy.cs):**
  - All third-party API keys (`TMDB_API_KEY`, `WATCHMODE_API_KEY`, `GEMINI_API_KEY`, `MUSIC_CLIENT_ID`, `SPOTIFY_*`, `YOUTUBE_API_KEY`, `TIDAL_*`, `DISCOGS_TOKEN`, `GENIUS_ACCESS_TOKEN`) stay strictly server-side in Azure App Settings.
  - Client-supplied `api_key`, `apiKey`, and `key` query parameters are stripped before forwarding.
  - Strict route allowlists (`musicapi` public `search`/`isrc/*`, `gemini` `:generateContent`, `youtube` `search`/`videos`), path-traversal / backslash / control-char / scheme-injection (`://`, `//`) blocking (`400`), `1 MB` request body cap (`413`), and `8 MB` response body cap (`502`).
  - Per-IP fixed-window rate limiting (`gemini`: 20/min, `lumex_pair`: 20/min, `lumex_ice`: 30/min, general: 180/min → `429`).
  - Optional unconfigured providers fast-skip with `412 Precondition Failed` instead of leaking stack traces or hitting upstream APIs.
- **Scale-out caveat (Phase 4 trigger):** `_rateBuckets` and OAuth token caches live in-memory per Function App instance. On a single Consumption/Flex instance this is sufficient; when scaling across multiple instances or handling higher public traffic, move rate-limit counters to Azure Table Storage / Redis or place Azure API Management / Cloudflare WAF rules in front of the Function App.
