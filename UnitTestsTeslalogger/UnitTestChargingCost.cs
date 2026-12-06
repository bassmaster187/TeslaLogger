using Microsoft.VisualStudio.TestTools.UnitTesting;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Data;
using TeslaLogger;

namespace UnitTestsTeslalogger
{
    /// <summary>
    /// Laderechnungen werden von Tesla über die Charging-History-API geladen
    /// (GetChargingHistoryV2Service) und in chargingstate.cost_* geschrieben.
    /// User korrigieren diese Rechnungen im Admin-Panel (chargingcost.php -> /setcost),
    /// z.B. Währungsumrechnung auf EUR. Diese Korrekturen dürfen vom nächsten
    /// Download/Sync nicht überschrieben werden.
    /// </summary>
    [TestClass]
    public class UnitTestChargingCost
    {
        private const string TestVIN = "UNITTEST-COST-VIN";
        private const string TestSessionPrefix = "unittest-suc-";

        private static readonly DateTime TestStart = new DateTime(2026, 1, 10, 14, 0, 0);

        [ClassInitialize]
        public static void ClassInit(TestContext context)
        {
            Program.VERBOSE = true;

            // Schema-Stand auf den aktuellen Stand bringen (u.a. chargingstate.cost_edited)
            GetChargingHistoryV2Service.CheckSchema();
        }

        [TestInitialize]
        public void TestInit()
        {
            DBHelper.ExecuteSQLQuery($"DELETE FROM teslacharging WHERE VIN = '{TestVIN}'");
            DBHelper.ExecuteSQLQuery("DELETE FROM chargingstate WHERE CarID = 0");
            DBHelper.ExecuteSQLQuery("DELETE FROM pos WHERE CarID = 0 AND address LIKE 'UnitTest%'");
        }

        [TestMethod]
        public void TeslaCostDownload_WritesCosts_WhenUserHasNotEdited()
        {
            // Kontrollfall: ohne User-Edit dürfen die Tesla-Werte weiterhin geschrieben werden
            int chargingstateid = InsertTestChargingState("UnitTest Supercharger Control");
            Car c = CreateTestCar();

            string json = BuildTeslaSessionJson(TestSessionPrefix + "control", TestStart, "USD", 0.26, 45.5, 11.83, 2.00);
            GetChargingHistoryV2Service.UpdateChargingState(chargingstateid, json, c);

            DataRow row = GetChargingstateRow(chargingstateid);
            Assert.AreEqual("USD", row["cost_currency"].ToString());
            Assert.AreEqual(0.26, Convert.ToDouble(row["cost_per_kwh"]), 0.001);
            Assert.AreEqual(45.5, Convert.ToDouble(row["cost_kwh_meter_invoice"]), 0.001);
            Assert.AreEqual(2.00, Convert.ToDouble(row["cost_idle_fee_total"]), 0.001);
            Assert.AreEqual(13.83, Convert.ToDouble(row["cost_total"]), 0.001);
            Assert.AreEqual(TestSessionPrefix + "control", row["sessionId"].ToString());
            Assert.AreEqual(0, GetCostEdited(chargingstateid));
        }

        [TestMethod]
        public void TeslaCostDownload_DoesNotOverwrite_UserEditedCosts()
        {
            // 1. Tesla-Download schreibt die Original-Rechnung (USD)
            int chargingstateid = InsertTestChargingState("UnitTest Supercharger Edit");
            Car c = CreateTestCar();

            string json = BuildTeslaSessionJson(TestSessionPrefix + "edited", TestStart, "USD", 0.26, 45.5, 11.83, 2.00);
            GetChargingHistoryV2Service.UpdateChargingState(chargingstateid, json, c);
            Assert.AreEqual("USD", GetChargingstateRow(chargingstateid)["cost_currency"].ToString());

            // 2. User rechnet die Rechnung im Admin-Panel auf EUR um und speichert
            SimulateUserCostEdit(chargingstateid, "EUR", "0.40", "18.20");
            Assert.AreEqual(1, GetCostEdited(chargingstateid));

            // 3. Nächster Download/Sync: Tesla liefert dieselbe (unveränderte) USD-Rechnung erneut
            GetChargingHistoryV2Service.UpdateChargingState(chargingstateid, json, c);

            // Die User-Korrektur muss erhalten bleiben
            DataRow row = GetChargingstateRow(chargingstateid);
            Assert.AreEqual("EUR", row["cost_currency"].ToString());
            Assert.AreEqual(0.40, Convert.ToDouble(row["cost_per_kwh"]), 0.001);
            Assert.AreEqual(18.20, Convert.ToDouble(row["cost_total"]), 0.001);
        }

        [TestMethod]
        public void SyncAll_DoesNotOverwrite_UserEditedCosts()
        {
            // Realistischer Fall: Tesla liefert die Rechnung erst mit Verspätung.
            // Inzwischen hat der User die (geschätzten) Kosten korrigiert.
            // Wenn die echte Rechnung per SyncAll eintrifft, darf die Korrektur nicht überschrieben werden.
            int posid = InsertTestPos("UnitTest Supercharger SyncAll");
            int chargingstateid = InsertTestChargingState(posid, "UnitTest Supercharger SyncAll");
            Car c = CreateTestCar();

            string sessionId = TestSessionPrefix + "syncall";
            string json = BuildTeslaSessionJson(sessionId, TestStart.AddMinutes(2), "USD", 0.26, 45.5, 11.83, 2.00);
            InsertTeslaChargingSession(sessionId, TestStart.AddMinutes(2), "UnitTest Supercharger SyncAll", json);

            // User-Korrektur vor dem eigentlichen Sync
            SimulateUserCostEdit(chargingstateid, "EUR", "0.40", "18.20");

            int updated = GetChargingHistoryV2Service.SyncAll(c);
            Assert.AreEqual(1, updated);

            // Zuordnung muss trotzdem stattfinden
            DataRow row = GetChargingstateRow(chargingstateid);
            Assert.AreEqual(sessionId, row["sessionId"].ToString());

            // Kosten bleiben unverändert
            Assert.AreEqual("EUR", row["cost_currency"].ToString());
            Assert.AreEqual(0.40, Convert.ToDouble(row["cost_per_kwh"]), 0.001);
            Assert.AreEqual(18.20, Convert.ToDouble(row["cost_total"]), 0.001);
        }

        [TestMethod]
        public void UserCostEdit_MarksChargingStateAsEdited()
        {
            int chargingstateid = InsertTestChargingState("UnitTest Supercharger Flag");
            SimulateUserCostEdit(chargingstateid, "EUR", "0.55", "12.00");

            Assert.AreEqual(1, GetCostEdited(chargingstateid));
        }

        private static Car CreateTestCar()
        {
            return new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", TestVIN, "", null, false);
        }

        private static string BuildTeslaSessionJson(string sessionId, DateTime start, string currency,
            double costPerKwh, double kwhMeterInvoice, double chargingTotalDue, double idleTotalDue)
        {
            JObject session = new JObject
            {
                ["sessionId"] = sessionId,
                ["vin"] = TestVIN,
                ["siteLocationName"] = "UnitTest Supercharger Testville",
                ["chargeStartDateTime"] = start.ToString("yyyy-MM-dd HH:mm:ss"),
                ["chargeStopDateTime"] = start.AddMinutes(40).ToString("yyyy-MM-dd HH:mm:ss"),
                ["fees"] = new JArray
                {
                    new JObject
                    {
                        ["feeType"] = "CHARGING",
                        ["uom"] = "kWh",
                        ["rateBase"] = costPerKwh,
                        ["usageBase"] = kwhMeterInvoice,
                        ["pricingType"] = "PAYMENT",
                        ["totalDue"] = chargingTotalDue,
                        ["currencyCode"] = currency
                    },
                    new JObject
                    {
                        ["feeType"] = "PARKING",
                        ["pricingType"] = "PAYMENT",
                        ["totalDue"] = idleTotalDue,
                        ["currencyCode"] = currency
                    }
                }
            };
            return session.ToString(Formatting.None);
        }

        /// <summary>
        /// Simuliert den Save aus chargingcost.php (POST an /setcost, WebServer.Admin_Setcost).
        /// </summary>
        private static void SimulateUserCostEdit(int chargingstateid, string currency, string costPerKwh, string costTotal)
        {
            JObject jj = new JObject
            {
                ["id"] = chargingstateid,
                ["cost_currency"] = currency,
                ["cost_per_kwh"] = costPerKwh,
                ["cost_per_session"] = "",
                ["cost_per_minute"] = "",
                ["cost_idle_fee_total"] = "",
                ["cost_kwh_meter_invoice"] = "45.5",
                ["cost_total"] = costTotal
            };

            // derselbe Pfad wie chargingcost.php -> chargingcost_write.php -> /setcost
            DBHelper.SetChargingCosts(jj.ToString(Formatting.None));
        }

        private static int InsertTestPos(string address)
        {
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("INSERT INTO pos (Datum, lat, lng, address, CarID) VALUES (now(3), 0, 0, @address, 0)", con))
                {
                    cmd.Parameters.AddWithValue("@address", address);
                    cmd.ExecuteNonQuery();
                    return (int)cmd.LastInsertedId;
                }
            }
        }

        private static int InsertTestChargingState(string posAddress)
        {
            return InsertTestChargingState(InsertTestPos(posAddress), posAddress);
        }

        private static int InsertTestChargingState(int posid, string posAddress)
        {
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
INSERT INTO chargingstate (StartDate, EndDate, Pos, CarID, StartChargingID, EndChargingID, fast_charger_brand, fast_charger_type)
VALUES (@startDate, @endDate, @pos, 0, 1, 1, 'Tesla', 'Tesla')", con))
                {
                    cmd.Parameters.AddWithValue("@startDate", TestStart);
                    cmd.Parameters.AddWithValue("@endDate", TestStart.AddMinutes(40));
                    cmd.Parameters.AddWithValue("@pos", posid);
                    cmd.ExecuteNonQuery();
                    return (int)cmd.LastInsertedId;
                }
            }
        }

        private static void InsertTeslaChargingSession(string sessionId, DateTime chargeStartDateTime, string siteLocationName, string json)
        {
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
INSERT INTO teslacharging (sessionId, chargeStartDateTime, siteLocationName, VIN, json)
VALUES (@sessionId, @chargeStartDateTime, @siteLocationName, @VIN, @json)", con))
                {
                    cmd.Parameters.AddWithValue("@sessionId", sessionId);
                    cmd.Parameters.AddWithValue("@chargeStartDateTime", chargeStartDateTime);
                    cmd.Parameters.AddWithValue("@siteLocationName", siteLocationName);
                    cmd.Parameters.AddWithValue("@VIN", TestVIN);
                    cmd.Parameters.AddWithValue("@json", json);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static DataRow GetChargingstateRow(int chargingstateid)
        {
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("SELECT * FROM chargingstate WHERE id = @id", con))
                {
                    cmd.Parameters.AddWithValue("@id", chargingstateid);
                    using (MySqlDataAdapter da = new MySqlDataAdapter(cmd))
                    {
                        DataTable dt = new DataTable();
                        da.Fill(dt);
                        if (dt.Rows.Count != 1)
                        {
                            Assert.Fail($"chargingstate id {chargingstateid} not found");
                        }
                        return dt.Rows[0];
                    }
                }
            }
        }

        private static int GetCostEdited(int chargingstateid)
        {
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("SELECT cost_edited FROM chargingstate WHERE id = @id", con))
                {
                    cmd.Parameters.AddWithValue("@id", chargingstateid);
                    object val = cmd.ExecuteScalar();
                    return val == null || val == DBNull.Value ? 0 : Convert.ToInt32(val);
                }
            }
        }
    }
}
