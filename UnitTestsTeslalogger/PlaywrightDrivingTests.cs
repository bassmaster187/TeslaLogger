using Microsoft.Playwright;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using static Microsoft.Playwright.Assertions;

namespace UnitTestsTeslalogger
{
    /// <summary>
    /// Drives the dashboard with a mocked currentjson in the "driving to a destination" state
    /// (Ulmer Münster, 31 min / 29% SOC, battery heater on) and saves a screenshot per theme
    /// for visual review.
    ///
    /// Requires a running Teslalogger (Admin http://localhost:8888/admin/, API http://localhost:5010/),
    /// otherwise the test reports Inconclusive. Set PLAYWRIGHT_HEADLESS=1 to run without a visible window.
    /// Screenshots are written to TestResults/PlaywrightScreenshots/.
    /// </summary>
    [TestClass]
    public class PlaywrightDrivingTests
    {
        private static readonly string AdminUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_ADMIN_URL") ?? "http://localhost:8888/admin/").TrimEnd('/') + "/";
        private static readonly string ApiUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_API_URL") ?? "http://localhost:5010/").TrimEnd('/') + "/";
        private static readonly string ScreenshotDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestResults", "PlaywrightScreenshots"));

        public TestContext TestContext { get; set; }

        private IPlaywright playwright;
        private IBrowser browser;
        private IBrowserContext context;
        private IPage page;
        private int carId;
        private string theme;

        // currentjson of a car driving to its destination: Ulmer Münster, 31 min away with
        // 29% SOC on arrival, battery heater on. active_route_traffic_minutes_delay must be
        // present (0), otherwise index.php appends a "Delay:undefined min" line.
        private const string DrivingJson = @"{
            ""online"": true,
            ""driving"": true,
            ""charging"": false,
            ""sleeping"": false,
            ""falling_asleep"": false,
            ""plugged_in"": false,
            ""speed"": 87,
            ""battery_level"": 34,
            ""ideal_battery_range_km"": 150.2,
            ""battery_range_km"": 140.0,
            ""odometer"": 12345.6,
            ""charge_limit_soc"": 80,
            ""inside_temperature"": 21.0,
            ""outside_temp"": 2.0,
            ""is_preconditioning"": false,
            ""battery_heater"": true,
            ""sentry_mode"": false,
            ""open_windows"": 0,
            ""open_doors"": 0,
            ""frunk"": 0,
            ""trunk"": 0,
            ""locked"": true,
            ""tpms_pressure_fl"": 2.9,
            ""tpms_pressure_fr"": 2.9,
            ""tpms_pressure_rl"": 2.9,
            ""tpms_pressure_rr"": 2.9,
            ""latitude"": 48.3,
            ""longitude"": 10.0,
            ""heading"": 90,
            ""car_version"": ""2026.44.1 abcdef0123"",
            ""software_update_status"": """",
            ""software_update_version"": """",
            ""ts"": ""2026-12-04T12:00:00"",
            ""trip_start_dt"": ""2026-12-04T11:40:00"",
            ""trip_kwh"": 5.2,
            ""trip_duration_sec"": 1200,
            ""trip_distance"": 12.3,
            ""trip_max_speed"": 95,
            ""trip_avg_kwh"": 165.0,
            ""active_route_destination"": ""Ulmer Münster"",
            ""active_route_minutes_to_arrival"": 31,
            ""active_route_energy_at_arrival"": 29,
            ""active_route_traffic_minutes_delay"": 0,
            ""TLGeofence"": ""-""
        }";

        [TestInitialize]
        public async Task InitAsync()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                try
                {
                    carId = await GetActiveCarIdAsync(client);
                    await PlaywrightTestSetup.EnsureRenamedAsync(client);
                    await client.GetAsync(AdminUrl + "index.php?carid=" + carId);
                }
                catch (Exception)
                {
                    Assert.Inconclusive("Teslalogger admin panel is not reachable at " + AdminUrl + " (API: " + ApiUrl + ")");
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

                    Directory.CreateDirectory(ScreenshotDirectory);
                    string screenshotName = TestContext.TestName;
                    if (!string.IsNullOrEmpty(theme))
                        screenshotName += "_" + theme;
                    string screenshotPath = Path.Combine(ScreenshotDirectory, screenshotName + ".png");
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshotPath, FullPage = true });
                    TestContext.WriteLine("Screenshot: " + screenshotPath);

                    // additional Galaxy S25+ shot of the same mocked state
                    await PlaywrightTestSetup.CaptureMobileScreenshotAsync(browser,
                        AdminUrl + "index.php?carid=" + carId,
                        Path.Combine(ScreenshotDirectory, screenshotName + "_s25plus.png"),
                        theme,
                        preparePage: async p => await p.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
                        {
                            Status = 200,
                            ContentType = "application/json",
                            Body = DrivingJson
                        })));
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
        public async Task DrivingToDestination_ShowsRouteAndBatteryHeaterIcon(string theme)
        {
            this.theme = theme;
            await page.EmulateMediaAsync(new PageEmulateMediaOptions
            {
                ColorScheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light
            });

            await page.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = DrivingJson
            }));

            await OpenDashboardAsync();

            await Expect(page.Locator("#car_statusLabel")).ToHaveAttributeAsync("data-state", "driving");

            ILocator details = page.Locator("#car_status");
            await Expect(details).ToContainTextAsync("Ulmer Münster");
            await Expect(details).ToContainTextAsync("31 min / 29% SOC");
            await Expect(page.Locator("#battery_heater")).ToBeVisibleAsync();
        }

        private async Task OpenDashboardAsync()
        {
            await page.GotoAsync(AdminUrl + "index.php?carid=" + carId, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        }
    }
}