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
    /// Combined dashboard view with all eight car icons, charging details,
    /// 100% state of charge, and the calculated 100% range enabled.
    /// </summary>
    [TestClass]
    public class PlaywrightCombinedDashboardTests
    {
        private static readonly string AdminUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_ADMIN_URL") ?? "http://localhost:8888/admin/").TrimEnd('/') + "/";
        private static readonly string ApiUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_API_URL") ?? "http://localhost:5010/").TrimEnd('/') + "/";
        private static readonly string ScreenshotDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestResults", "PlaywrightScreenshots"));

        private const string CombinedJson = @"{
            ""online"": true,
            ""driving"": false,
            ""charging"": true,
            ""sleeping"": false,
            ""falling_asleep"": false,
            ""plugged_in"": true,
            ""speed"": 0,
            ""battery_level"": 100,
            ""ideal_battery_range_km"": 300.0,
            ""battery_range_km"": 300.0,
            ""odometer"": 12345.6,
            ""charge_limit_soc"": 100,
            ""charger_power"": 11,
            ""charge_energy_added"": 62.3,
            ""time_to_full_charge"": 0.1,
            ""inside_temperature"": 21.0,
            ""outside_temp"": 2.0,
            ""is_preconditioning"": true,
            ""battery_heater"": true,
            ""sentry_mode"": false,
            ""open_windows"": 4,
            ""open_doors"": 1,
            ""frunk"": 1,
            ""trunk"": 1,
            ""locked"": false,
            ""tpms_pressure_fl"": 2.4,
            ""tpms_pressure_fr"": 2.9,
            ""tpms_pressure_rl"": 2.9,
            ""tpms_pressure_rr"": 2.9,
            ""latitude"": 48.3,
            ""longitude"": 10.0,
            ""heading"": 90,
            ""car_version"": ""2026.44.1 abcdef0123"",
            ""ts"": ""2026-12-04T16:59:00"",
            ""trip_start_dt"": ""2026-12-04T11:40:00"",
            ""trip_kwh"": 5.2,
            ""trip_duration_sec"": 1200,
            ""trip_distance"": 12.3,
            ""trip_max_speed"": 95,
            ""trip_avg_kwh"": 165.0,
            ""TLGeofence"": ""-""
        }";

        private static readonly string[] IconIds =
        {
            "#preconditioning",
            "#battery_heater",
            "#window_open",
            "#frunk_open",
            "#trunk_open",
            "#door_open",
            "#unlocked",
            "#flat_tire"
        };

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
            context = await browser.NewContextAsync(new BrowserNewContextOptions
            {
                ViewportSize = new ViewportSize { Width = 1400, Height = 900 },
                Locale = "de-DE"
            });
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
                    string desktopPath = Path.Combine(ScreenshotDirectory, screenshotName + ".png");
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = desktopPath, FullPage = true });
                    TestContext.WriteLine("Screenshot: " + desktopPath);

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
                                Body = CombinedJson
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
        public async Task CombinedDashboard_AllIconsChargingAt100Percent(string theme)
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
                Body = CombinedJson
            }));

            await page.GotoAsync(AdminUrl + "index.php?carid=" + carId,
                new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            bool heroRowsAreCorrect = await page.Locator(".tl-hero-head").EvaluateAsync<bool>(@"el => {
                const name = el.querySelector('.tl-hero-name').getBoundingClientRect();
                const iconsElement = el.querySelector('.tl-caricons');
                const icons = iconsElement.getBoundingClientRect();
                const status = el.querySelector('.tl-hero-status').getBoundingClientRect();
                const images = [...iconsElement.querySelectorAll('.caricons')];
                const iconRows = new Set(images.map(image => Math.round(image.getBoundingClientRect().top)));
                const rightmostIcon = Math.max(...images.map(image => image.getBoundingClientRect().right));
                const hero = el.closest('.tl-hero').getBoundingClientRect();
                const map = document.querySelector('.tl-map-card').getBoundingClientRect();
                return Math.abs(name.top - icons.top) < 1
                    && status.top >= icons.bottom - 1
                    && images.length === 8
                    && iconRows.size === 1
                    && icons.right - rightmostIcon < 10
                    && hero.width > map.width * 0.60;
            }");
            Assert.IsTrue(heroRowsAreCorrect, "The eight right-aligned icons should share the name row; the hero column should remain wider than before.");


            foreach (string iconId in IconIds)
                await Expect(page.Locator(iconId)).ToBeVisibleAsync();

            await Expect(page.Locator("#car_statusLabel")).ToHaveAttributeAsync("data-state", "charging");
            ILocator chargingDetails = page.Locator("#car_status");
            await Expect(chargingDetails).ToContainTextAsync("11 kW / +62.3 kWh");
            await Expect(chargingDetails).ToContainTextAsync("Done:");
            await Expect(chargingDetails).ToContainTextAsync("/ 100%");
            Assert.AreEqual(2, await chargingDetails.Locator("br").CountAsync(), "Charging details should render as three lines.");

            await Expect(page.Locator("#battery_level")).ToHaveTextAsync("100");
            await Expect(page.Locator("#full_battery_range_km_span")).ToBeHiddenAsync();
            await Expect(page.Locator("#full_battery_range_km")).ToContainTextAsync("300");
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

