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
    /// Virtual key display for cars that can never pair one: Tesla reports old Model S/X
    /// (e.g. a 2015 85D) in skipped_vehicles.unsupported_hardware AND missing_key. Since
    /// 1.65.0 TelemetryParser stores the "unsupported_hardware" fatal error marker and
    /// cars.fleetTelemetryUnsupported = 1 for them.
    ///
    /// The dashboard test mocks the resulting currentjson: red error box with a link to the
    /// Owners API credentials page (password.php), not the tesla.com/_ak virtual key setup.
    /// The credentials page test needs a prepared car row with vin 5YJSA7H23FF083440 and
    /// fleetTelemetryUnsupported = 1 in the local database; without that row the test
    /// reports Inconclusive.
    /// </summary>
    [TestClass]
    public class PlaywrightVirtualKeyTests
    {
        // Stefan's 2015 Model S 85D — Tesla: unsupported_hardware + missing_key
        private const string UnsupportedHardwareVin = "5YJSA7H23FF083440";
        // Virtual Key column: ID, Name, Model, VIN, Tasker Token, Aktiv, Free SUC, Fleet API, Virtual Key
        private const int VirtualKeyColumnIndex = 8;

        private static readonly string AdminUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_ADMIN_URL") ?? "http://localhost:8888/admin/").TrimEnd('/') + "/";
        private static readonly string ApiUrl = (Environment.GetEnvironmentVariable("TESLALOGGER_API_URL") ?? "http://localhost:5010/").TrimEnd('/') + "/";
        private static readonly string ScreenshotDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "TestResults", "PlaywrightScreenshots"));

        public TestContext TestContext { get; set; }

        private IPlaywright playwright;
        private IBrowser browser;
        private IBrowserContext context;
        private IPage page;

        [TestInitialize]
        public async Task InitAsync()
        {
            using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) })
            {
                try
                {
                    await client.GetAsync(AdminUrl + "index.php");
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

        [TestCleanup]
        public async Task CleanupAsync()
        {
            if (page != null)
            {
                try
                {
                    Directory.CreateDirectory(ScreenshotDirectory);
                    string screenshotPath = Path.Combine(ScreenshotDirectory, TestContext.TestName + ".png");
                    await page.ScreenshotAsync(new PageScreenshotOptions { Path = screenshotPath, FullPage = true });
                    TestContext.WriteLine("Screenshot: " + screenshotPath);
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
        public async Task CredentialsPage_UnsupportedHardware_ShowsDashInsteadOfVirtualKeyCheckbox()
        {
            JArray cars = await GetAllCarsAsync();
            JToken demoCar = cars.FirstOrDefault(c => c["vin"]?.ToString() == UnsupportedHardwareVin);
            if (demoCar == null)
                Assert.Inconclusive("No car with VIN " + UnsupportedHardwareVin + " in the local database — add it with cars.fleetTelemetryUnsupported = 1 to test the credentials page display.");

            // a car that can pair a virtual key, for comparison (first car with another VIN)
            JToken normalCar = cars.FirstOrDefault(c => c["vin"] != null && c["vin"].ToString() != UnsupportedHardwareVin && !string.IsNullOrEmpty(c["vin"].ToString()));

            await page.GotoAsync(AdminUrl + "password.php", new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

            ILocator demoRow = page.Locator("table#cars tbody tr").Filter(new LocatorFilterOptions { HasText = UnsupportedHardwareVin }).First;
            await Expect(demoRow).ToBeVisibleAsync();

            // flag set -> no checkbox, just a dash: the car can never have a virtual key
            if (demoCar["fleetTelemetryUnsupported"]?.ToString() == "1")
            {
                ILocator vkCell = demoRow.Locator("td").Nth(VirtualKeyColumnIndex);
                await Expect(vkCell).ToHaveTextAsync("\u2013");
                await Expect(vkCell.Locator("input[type='checkbox']")).ToHaveCountAsync(0);
            }
            else
            {
                Assert.Inconclusive("cars.fleetTelemetryUnsupported is not 1 for VIN " + UnsupportedHardwareVin + " — the fix did not mark the car (no telemetry login yet?).");
            }

            // cars that can pair a key keep the regular checkbox
            if (normalCar != null)
            {
                ILocator otherRow = page.Locator("table#cars tbody tr").Filter(new LocatorFilterOptions { HasText = normalCar["vin"].ToString() }).First;
                await Expect(otherRow.Locator("td").Nth(VirtualKeyColumnIndex).Locator("input[type='checkbox']")).ToHaveCountAsync(1);
            }
        }

        [TestMethod]
        public async Task Dashboard_UnsupportedHardware_ShowsOwnersApiLink()
        {
            JArray cars = await GetAllCarsAsync();
            JToken activeCar = cars.FirstOrDefault(c => c["inactive"]?.ToString() != "1");
            if (activeCar == null)
                Assert.Inconclusive("No active car found.");
            int carId = activeCar["id"].Value<int>();
            string carVin = activeCar["vin"].ToString();

            // what the app stores after a telemetry login answers unsupported_hardware
            string realJson = await GetCarCurrentJsonAsync(carId);
            JObject current = JObject.Parse(realJson);
            current["FatalError"] = "unsupported_hardware";
            string mockedJson = current.ToString();

            await page.RouteAsync("**/current_json.php*", route => route.FulfillAsync(new RouteFulfillOptions
            {
                Status = 200,
                ContentType = "application/json",
                Body = mockedJson
            }));

            await page.GotoAsync(AdminUrl + "index.php?carid=" + carId, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            await PlaywrightTestSetup.WaitForMapTilesAsync(page);

            // red error box, translated, with the link to the Owners API credentials page
            await Expect(page.Locator("#car_statusLabel")).ToHaveAttributeAsync("data-state", "error");

            ILocator details = page.Locator("#car_status");
            await Expect(details).ToContainTextAsync(new Regex("Owners API", RegexOptions.IgnoreCase));
            await Expect(details).Not.ToContainTextAsync("unsupported_hardware");
            await Expect(details.Locator($"a[href='password.php?id={carId}&vin={carVin}']")).ToBeVisibleAsync();
        }

        private static async Task<JArray> GetAllCarsAsync()
        {
            using (HttpClient client = new HttpClient())
            {
                string json = await client.GetStringAsync(ApiUrl + "getallcars");
                return JArray.Parse(json);
            }
        }

        private static async Task<string> GetCarCurrentJsonAsync(int carId)
        {
            using (HttpClient client = new HttpClient())
            {
                return await client.GetStringAsync(AdminUrl + "current_json.php?carid=" + carId);
            }
        }
    }
}