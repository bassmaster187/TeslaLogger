using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static Microsoft.Playwright.Assertions;

namespace UnitTestsTeslalogger
{
    /// <summary>
    /// Verifies the dashboard's calculated 100% range display with a mocked
    /// current_json response and saves desktop and mobile screenshots per theme.
    /// Screenshots are written to TestResults/PlaywrightScreenshots/.
    /// </summary>
    [TestClass]
    public class PlaywrightCalculatedRangeTests
    {
        private static readonly string AdminUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_ADMIN_URL") ?? "http://localhost:8888/admin/").TrimEnd('/') + "/";
        private static readonly string ApiUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_API_URL") ?? "http://localhost:5010/").TrimEnd('/') + "/";
        private static readonly string ScreenshotDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestResults", "PlaywrightScreenshots"));

        private const string CurrentJson = @"{
            ""online"": true,
            ""driving"": false,
            ""charging"": false,
            ""sleeping"": false,
            ""battery_level"": 60,
            ""ideal_battery_range_km"": 300.0,
            ""battery_range_km"": 300.0,
            ""odometer"": 12345.6,
            ""latitude"": 48.3,
            ""longitude"": 10.0,
            ""heading"": 90,
            ""car_version"": ""2026.44.1"",
            ""ts"": ""2026-12-04T12:00:00"",
            ""TLGeofence"": ""-""
        }";

        public TestContext TestContext { get; set; }
        private IPlaywright playwright;
        private IBrowser browser;
        private IBrowserContext context;
        private IPage page;
        private int carId;
        private string theme;

        [TestInitialize]
        public async Task InitAsync()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                try
                {
                    carId = await GetActiveCarIdAsync(client);
                    await PlaywrightTestSetup.EnsureRenamedAsync(client);
                }
                catch (Exception)
                {
                    Assert.Inconclusive("Teslalogger API is not reachable at " + ApiUrl);
                }
            }

            bool headless = Environment.GetEnvironmentVariable("PLAYWRIGHT_HEADLESS") == "1";
            playwright = await Microsoft.Playwright.Playwright.CreateAsync();
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = headless, Channel = "chrome" });
            context = await browser.NewContextAsync(new BrowserNewContextOptions { ViewportSize = new ViewportSize { Width = 1400, Height = 900 } });
            page = await context.NewPageAsync();
        }

        private static async Task<int> GetActiveCarIdAsync(HttpClient client)
        {
            string json = await client.GetStringAsync(ApiUrl + "getallcars");
            JArray cars = JArray.Parse(json);
            JToken activeCar = cars.FirstOrDefault(c => c["inactive"]?.ToString() != "1");
            if (activeCar == null)
                throw new InvalidOperationException("No active car found.");

            return activeCar["id"].Value<int>();
        }

        [TestCleanup]
        public async Task CleanupAsync()
        {
            if (page != null)
            {
                try
                {
                    await PlaywrightTestSetup.WaitForMapTilesAsync(page);
                    await PlaywrightTestSetup.FinishLeafletTileFadeAsync(page);

                    Directory.CreateDirectory(ScreenshotDirectory);
                    string screenshotName = TestContext.TestName + "_" + theme;
                    await page.ScreenshotAsync(new PageScreenshotOptions
                    {
                        Path = Path.Combine(ScreenshotDirectory, screenshotName + ".png"),
                        FullPage = true
                    });
                    TestContext.WriteLine("Screenshot: " + Path.Combine(ScreenshotDirectory, screenshotName + ".png"));

                    await PlaywrightTestSetup.CaptureMobileScreenshotAsync(browser,
                        AdminUrl + "index.php?carid=" + carId,
                        Path.Combine(ScreenshotDirectory, screenshotName + "_s25plus.png"),
                        theme,
                        locale: "de-DE",
                        preparePage: async mobilePage =>
                        {
                            await EnableCalculatedRangeAsync(mobilePage);
                            await mobilePage.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
                            {
                                Status = 200,
                                ContentType = "application/json",
                                Body = CurrentJson
                            }));
                        });
                }
                catch (Exception ex)
                {
                    TestContext.WriteLine("Screenshot failed: " + ex.Message);
                }
            }

            if (context != null)
                await context.CloseAsync();
            if (browser != null)
                await browser.CloseAsync();
            playwright?.Dispose();
        }

        [TestMethod]
        [DataRow("light")]
        [DataRow("dark")]
        public async Task Dashboard_ShowsCalculatedRangeAt100Percent(string theme)
        {
            this.theme = theme;
            await page.EmulateMediaAsync(new PageEmulateMediaOptions
            {
                ColorScheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light
            });

            await EnableCalculatedRangeAsync(page);
            await page.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = CurrentJson
            }));

            await page.GotoAsync(AdminUrl + "index.php?carid=" + carId,
                new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

            ILocator calculatedRange = page.Locator("#full_battery_range_km_span");
            await Expect(calculatedRange).ToBeVisibleAsync();
            await Expect(page.Locator("#full_battery_range_km")).ToContainTextAsync("500");
            await Expect(calculatedRange).ToContainTextAsync("100 %");
        }

        private static async Task EnableCalculatedRangeAsync(IPage targetPage)
        {
            await targetPage.RouteAsync("**/index.php?carid=*", async route =>
            {
                IAPIResponse response = await route.FetchAsync();
                string body = await response.TextAsync();
                string settingPattern = @"var Display100pctEnable = ""[^""]*"";";
                if (!Regex.IsMatch(body, settingPattern))
                    throw new InvalidOperationException("Could not find the calculated 100% range setting in the dashboard response.");

                string enabledBody = Regex.Replace(body, settingPattern, @"var Display100pctEnable = ""true"";");
                enabledBody = Regex.Replace(enabledBody,
                    @"var LengthUnit = ""[^""]*"";",
                    @"var LengthUnit = ""km"";");

                await route.FulfillAsync(new RouteFulfillOptions { Response = response, Body = enabledBody });
            });
        }
    }
}





