using Microsoft.Playwright;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace UnitTestsTeslalogger
{
    /// <summary>
    /// Renames the active test car so that all Playwright UI tests display
    /// "Teslarossa" instead of whatever name the local instance uses.
    /// The rename goes through the same API the admin panel uses
    /// (POST carname/{id}/set), so it is reflected on the next page load.
    /// Idempotent; called from the TestInitialize of every Playwright test class
    /// (an AssemblyInitialize cannot be added because the assembly already has one).
    /// </summary>
    public static class PlaywrightTestSetup
    {
        public const string CarName = "Teslarossa";

        public static async Task EnsureRenamedAsync(HttpClient client)
        {
            string apiUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_API_URL") ?? "http://localhost:5010/").TrimEnd('/') + "/";

            string json = await client.GetStringAsync(apiUrl + "getallcars");
            JArray cars = JArray.Parse(json);

            JToken activeCar = cars.FirstOrDefault(c => c["inactive"]?.ToString() != "1");
            if (activeCar == null)
                return;

            int carId = activeCar["id"].Value<int>();
            using (StringContent content = new StringContent("{\"car_name\":\"" + CarName + "\"}", Encoding.UTF8, "application/json"))
            using (HttpResponseMessage response = await client.PostAsync(apiUrl + "carname/" + carId + "/set", content))
            {
                response.EnsureSuccessStatusCode();
            }
        }

        // Samsung Galaxy S25+ (SM-S936): 6.7" display, 1440 x 3120 px at
        // devicePixelRatio 3 -> CSS viewport 480 x 1040. All Playwright UI tests
        // run in this emulation, so the light/dark screenshots show the dashboard
        // at phone size and full-page captures come out at the panel's native
        // 1440 px width.
        public const int MobileViewportWidth = 480;
        public const int MobileViewportHeight = 1040;

        public static async Task<IBrowserContext> CreateMobileContextAsync(IBrowser browser, string locale = null, HttpCredentials credentials = null)
        {
            BrowserNewContextOptions options = new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = MobileViewportWidth, Height = MobileViewportHeight },
                DeviceScaleFactor = 3,
                IsMobile = true,
                HasTouch = true
            };

            if (!string.IsNullOrEmpty(locale))
                options.Locale = locale;
            if (credentials != null)
                options.HttpCredentials = credentials;

            return await browser.NewContextAsync(options);
        }

        // Captures one additional full-page screenshot of `url` at Samsung
        // Galaxy S25+ size, in addition to the desktop screenshot the test
        // itself takes. The page runs in a separate mobile context;
        // `preparePage` sets up routes/mocks/init scripts on it (before the
        // first load), `afterLoad` runs after the first load (e.g. to force
        // element states into place).
        public static async Task CaptureMobileScreenshotAsync(
            IBrowser browser,
            string url,
            string screenshotPath,
            string theme,
            string locale = null,
            HttpCredentials credentials = null,
            Func<IPage, Task> preparePage = null,
            Func<IPage, Task> afterLoad = null)
        {
            IBrowserContext mobileContext = await CreateMobileContextAsync(browser, locale, credentials);
            try
            {
                IPage mobilePage = await mobileContext.NewPageAsync();
                if (preparePage != null)
                    await preparePage(mobilePage);

                await mobilePage.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
                if (afterLoad != null)
                    await afterLoad(mobilePage);

                await mobilePage.EmulateMediaAsync(new PageEmulateMediaOptions
                {
                    ColorScheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light
                });
                await WaitForMapTilesAsync(mobilePage);
                await FinishLeafletTileFadeAsync(mobilePage);
                await mobilePage.ScreenshotAsync(new PageScreenshotOptions { Path = screenshotPath, FullPage = true });
            }
            finally
            {
                await mobileContext.CloseAsync();
            }
        }

        // Leaflet's tile fade-in computes the opacity as
        // (+new Date - tile.loaded) / 200. With a frozen Date override both
        // values are constant, so the fade is stuck at opacity 0 and the map
        // looks grey (and keeps re-scheduling its animation frame). The fade
        // is purely cosmetic — stop it and mark all tiles as shown. Harmless
        // on pages with a running clock.
        public static async Task FinishLeafletTileFadeAsync(IPage page)
        {
            await page.EvaluateAsync(
                @"() => {
                    var m = window.map;
                    if (!m) return;
                    m._fadeAnimated = false;
                    m.eachLayer(function (l) {
                        if (l._fadeFrame) { cancelAnimationFrame(l._fadeFrame); l._fadeFrame = null; }
                        var tiles = l._tiles;
                        if (!tiles) return;
                        Object.keys(tiles).forEach(function (k) {
                            var t = tiles[k];
                            if (t.el) { t.el.style.opacity = 1; t.active = true; }
                        });
                    });
                }");
        }

        // Leaflet loads the map tiles asynchronously via <img> requests after page load,
        // so an immediate screenshot shows a plain grey map or tiles caught mid fade-in.
        // Waits for the first loaded tile (graceful, with timeout) plus the fade-in
        // animation, so screenshots show the map. Returns false when no tile arrived
        // (e.g. no internet); the screenshot is then still taken.
        public static async Task<bool> WaitForMapTilesAsync(IPage page, int timeoutMs = 10000)
        {
            try
            {
                // Pages without a map (e.g. the fatal error overlay) have no
                // leaflet container — don't burn the whole timeout there.
                bool hasMap = await page.EvaluateAsync<bool>("() => document.querySelector('.leaflet-container') != null");
                if (!hasMap)
                    return false;

                await page.WaitForFunctionAsync(
                    "() => document.querySelectorAll('.leaflet-tile-loaded').length > 0",
                    null,
                    new PageWaitForFunctionOptions { Timeout = timeoutMs });

                // Leaflet fades the tiles in over ~200ms
                await page.WaitForTimeoutAsync(300);
                return true;
            }
            // Note: the Playwright transport surfaces wait timeouts as
            // System.TimeoutException, not Playwright.TimeoutException.
            catch (Exception ex) when (ex is PlaywrightException || ex is TimeoutException)
            {
                return false;
            }
        }
    }
}