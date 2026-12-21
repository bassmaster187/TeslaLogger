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
    /// Drives the dashboard with a mocked currentjson in the "charging" state
    /// (150 kW / +34 kWh, done in 1h 12m, done at 18:14 / 80%) and saves a
    /// screenshot per theme for visual review.
    ///
    /// The clock is frozen at 17:02 local time so the app-computed "done at"
    /// time (now + time_to_full_charge) is deterministically 18:14, and the
    /// browser locale is de-DE so the time renders in 24-hour format.
    ///
    /// Requires a running Teslalogger (Admin http://localhost:8888/admin/, API http://localhost:5010/),
    /// otherwise the test reports Inconclusive. Set PLAYWRIGHT_HEADLESS=1 to run without a visible window.
    /// Screenshots are written to TestResults/PlaywrightScreenshots/.
    /// </summary>
    [TestClass]
    public class PlaywrightChargingTests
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
        private string frozenDateScript;

        // currentjson of a car charging at 150 kW with 34 kWh added so far and a
        // full charge in 1.2 h (=> "1h 12m"). Limit is 80% (not 100%) so the
        // charge-limit marker line is visible on the battery bar. ts is 3 min
        // before the frozen clock so the age line reads "(vor 3 Minuten)".
        private const string ChargingJson = @"{
            ""online"": true,
            ""driving"": false,
            ""charging"": true,
            ""sleeping"": false,
            ""falling_asleep"": false,
            ""plugged_in"": true,
            ""speed"": 0,
            ""battery_level"": 68,
            ""ideal_battery_range_km"": 300.4,
            ""battery_range_km"": 285.0,
            ""odometer"": 12345.6,
            ""charge_limit_soc"": 80,
            ""charger_power"": 150,
            ""charge_energy_added"": 34,
            ""time_to_full_charge"": 1.2,
            ""inside_temperature"": 21.0,
            ""outside_temp"": 2.0,
            ""is_preconditioning"": false,
            ""battery_heater"": false,
            ""sentry_mode"": false,
            ""open_windows"": 0,
            ""open_doors"": 0,
            ""frunk"": 0,
            ""trunk"": 0,
            ""locked"": false,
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
            ""ts"": ""2026-12-04T16:59:00"",
            ""trip_start_dt"": ""2026-12-04T11:40:00"",
            ""trip_kwh"": 5.2,
            ""trip_duration_sec"": 1200,
            ""trip_distance"": 12.3,
            ""trip_max_speed"": 95,
            ""trip_avg_kwh"": 165.0,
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
            context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = 1400, Height = 900 },
                Locale = "de-DE"
            });
            page = await context.NewPageAsync();

            // Freeze the clock at 17:02 local time: the app adds time_to_full_charge
            // (1.2 h) to "now", so the dashboard must show "Fertig um: 18:14".
            // A pure JS Date override is used instead of page.Clock.SetFixedTimeAsync:
            // the Playwright clock freeze also stalls the renderer's network
            // scheduling, so the map tiles never finish loading (grey map in the
            // screenshot). The Date override only affects the app's time math.
            DateTime frozenLocal = new DateTime(2026, 12, 4, 17, 2, 0);
            DateTimeOffset frozen = new DateTimeOffset(frozenLocal, TimeZoneInfo.Local.GetUtcOffset(frozenLocal));
            long frozenMs = frozen.ToUnixTimeMilliseconds();

            frozenDateScript = "(() => { const FIXED = " + frozenMs + @";
                const NativeDate = Date;
                function FakeDate(a, b, c, d, e, f, g) {
                    if (arguments.length === 0) return new NativeDate(FIXED);
                    if (arguments.length === 1) return new NativeDate(a);
                    return new NativeDate(a, b, c, d || 0, e || 0, f || 0, g || 0);
                }
                FakeDate.now = function () { return FIXED; };
                FakeDate.parse = NativeDate.parse.bind(NativeDate);
                FakeDate.UTC = NativeDate.UTC.bind(NativeDate);
                FakeDate.prototype = NativeDate.prototype;
                window.Date = FakeDate;
            })();";
            await page.AddInitScriptAsync(frozenDateScript);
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
                        locale: "de-DE",
                        preparePage: async p =>
                        {
                            await p.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
                            {
                                Status = 200,
                                ContentType = "application/json",
                                Body = ChargingJson
                            }));
                            await p.AddInitScriptAsync(frozenDateScript);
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
        public async Task Charging_ShowsPowerEnergyAndCompletionTime(string theme)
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
                Body = ChargingJson
            }));

            await OpenDashboardAsync();

            await Expect(page.Locator("#car_statusLabel")).ToHaveAttributeAsync("data-state", "charging");

            ILocator details = page.Locator("#car_status");
            await Expect(details).ToContainTextAsync("150 kW / +34 kWh");
            await Expect(details).ToContainTextAsync("1h 12m");
            await Expect(details).ToContainTextAsync("18:14 / 80%");
        }

        private async Task OpenDashboardAsync()
        {
            await page.GotoAsync(AdminUrl + "index.php?carid=" + carId, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        }
    }
}