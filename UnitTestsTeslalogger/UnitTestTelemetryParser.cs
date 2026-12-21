using Microsoft.VisualStudio.TestTools.UnitTesting;
using MySql.Data.MySqlClient;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ConstrainedExecution;
using System.Text;
using System.Threading.Tasks;
using TeslaLogger;

namespace UnitTestsTeslalogger
{
    [TestClass]
    public class UnitTestTelemetryParser
    {
        bool _expectedACCharge = false;
        bool _expectedDriving = false;
        bool _expectedDCCharge = false;

        public bool expectedACCharge
        {
            get => _expectedACCharge; 
            set
            {
                Console.WriteLine("### ExpectedACCharge: " + value);
                _expectedACCharge = value;
            }
        }

        public bool expectedDCCharge
        {
            get => _expectedDCCharge;
            set
            {
                Console.WriteLine("### ExpectedDCCharge: " + value);
                _expectedDCCharge = value;
            }
        }

        public bool expectedDriving
        {
            get => _expectedDriving;
            set
            {
                Console.WriteLine("### ExpectedDriving: " + value);
                _expectedDriving = value;
            }
        }

        [TestMethod]
        public void TelemetryPowerChains_CorrectsWholeTelemetryChain()
        {
            // issue #1790: about three quarter of the wrong values look like an API value by chance, so a
            // chain of datasets with the expected share of detected values is corrected completely
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder builder = new DBHelper.TelemetryPowerChainBuilder();

            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            // 20 datasets, 7 of them detected as no API value (35 %), two seconds apart
            for (int i = 0; i < 20; i++)
                ranges.AddRange(builder.Add(start.AddSeconds(i * 2), i % 3 == 0));
            ranges.AddRange(builder.Finish());

            Assert.AreEqual(1, builder.Chains);
            Assert.AreEqual(1, builder.CorrectedChains);
            Assert.AreEqual(1, ranges.Count);
            Assert.IsTrue(ranges[0].WholeChain);
            Assert.AreEqual(start.AddSeconds(-DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].From);
            Assert.AreEqual(start.AddSeconds(19 * 2 + DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].To);
        }

        [TestMethod]
        public void TelemetryPowerChains_KeepsApiAndMixedChains()
        {
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            // datasets of the Owner-/Fleet API are correct and stay untouched
            DBHelper.TelemetryPowerChainBuilder api = new DBHelper.TelemetryPowerChainBuilder();
            for (int i = 0; i < 30; i++)
                ranges.AddRange(api.Add(start.AddSeconds(i * 5), false));
            ranges.AddRange(api.Finish());
            Assert.AreEqual(1, api.Chains);
            Assert.AreEqual(0, api.CorrectedChains);
            Assert.AreEqual(0, ranges.Count);

            // written by the telemetry path and by the Owner-/Fleet API (4 of 40 datasets detected): only the
            // surroundings of the detected datasets are corrected, overlapping surroundings with one statement
            ranges = new List<DBHelper.TelemetryPowerRange>();
            DBHelper.TelemetryPowerChainBuilder mixed = new DBHelper.TelemetryPowerChainBuilder();
            for (int i = 0; i < 40; i++)
                ranges.AddRange(mixed.Add(start.AddSeconds(i * 2), i == 2 || i == 4 || i == 20 || i == 21));
            ranges.AddRange(mixed.Finish());

            Assert.AreEqual(0, mixed.CorrectedChains);
            Assert.AreEqual(2, ranges.Count);
            Assert.IsFalse(ranges[0].WholeChain);
            Assert.AreEqual(start.AddSeconds(2 * 2 - DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].From);
            Assert.AreEqual(start.AddSeconds(4 * 2 + DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].To);
            Assert.AreEqual(start.AddSeconds(20 * 2 - DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[1].From);
            Assert.AreEqual(start.AddSeconds(21 * 2 + DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[1].To);

            // a single dataset which is no API value is no telemetry chain
            ranges = new List<DBHelper.TelemetryPowerRange>();
            DBHelper.TelemetryPowerChainBuilder single = new DBHelper.TelemetryPowerChainBuilder();
            for (int i = 0; i < 20; i++)
                ranges.AddRange(single.Add(start.AddSeconds(i * 2), i == 10));
            ranges.AddRange(single.Finish());
            Assert.AreEqual(0, ranges.Count);
        }

        [TestMethod]
        public void TelemetryPowerChains_SplitByGapAndByTimeSlice()
        {
            // the Owner-/Fleet API writes datasets while the telemetry connection is down: the datasets of
            // both paths are separated by the gap and are not corrected together
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder builder = new DBHelper.TelemetryPowerChainBuilder();

            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();
            for (int i = 0; i < 6; i++)
                ranges.AddRange(builder.Add(start.AddSeconds(i), i % 2 == 0));
            Assert.AreEqual(0, ranges.Count); // the chain is not closed yet

            // nothing written between 5 and 25 seconds: a new chain, the first one is corrected now
            for (int i = 0; i < 6; i++)
                ranges.AddRange(builder.Add(start.AddSeconds(25 + i), i % 2 == 0));
            Assert.AreEqual(1, ranges.Count);
            Assert.AreEqual(1, builder.CorrectedChains);

            ranges.AddRange(builder.Finish());
            Assert.AreEqual(2, builder.Chains);
            Assert.AreEqual(2, ranges.Count);

            // a chain which is split by a month boundary of the migration is corrected once
            builder = new DBHelper.TelemetryPowerChainBuilder();
            ranges = new List<DBHelper.TelemetryPowerRange>();
            for (int i = 0; i < 5; i++)
                ranges.AddRange(builder.Add(start.AddSeconds(i), i % 2 == 0));
            Assert.AreEqual(0, ranges.Count); // not finished, the next time slice continues the chain

            for (int i = 0; i < 5; i++)
                ranges.AddRange(builder.Add(start.AddSeconds(200 + i * 2), i % 2 == 0));
            Assert.AreEqual(1, ranges.Count); // the previous chain was closed by the gap

            ranges.AddRange(builder.Finish());
            Assert.AreEqual(2, builder.Chains);
            Assert.AreEqual(2, ranges.Count);
        }

        [TestMethod]
        public void TelemetryPowerChains_TeslaTwentySecondDatasetsRemainUncorrected()
        {
            // issue #1794: a Lucid fix must not change the Tesla chain behavior. With the Tesla gap of 15 s,
            // 20 s datasets are still separate chains and must not be corrected.
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder tesla = new DBHelper.TelemetryPowerChainBuilder(false);
            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            for (int i = 0; i < 20; i++)
                ranges.AddRange(tesla.Add(start.AddSeconds(i * 20), i % 4 == 0));
            ranges.AddRange(tesla.Finish());

            Assert.AreEqual(20, tesla.Chains);
            Assert.AreEqual(0, tesla.CorrectedChains);
            Assert.AreEqual(0, ranges.Count);
        }

        [TestMethod]
        public void TelemetryPowerChains_LucidTwentySecondDatasetsAreCorrected()
        {
            // The Lucid path writes roughly one dataset every 20 s and does not mix Owner-/Fleet API
            // datasets into the same chain. A few detected non-API values are enough to correct the chain.
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder lucid = new DBHelper.TelemetryPowerChainBuilder(true);
            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            for (int i = 0; i < 20; i++)
                ranges.AddRange(lucid.Add(start.AddSeconds(i * 20), i % 4 == 0));
            ranges.AddRange(lucid.Finish());

            Assert.AreEqual(1, lucid.Chains);
            Assert.AreEqual(1, lucid.CorrectedChains);
            Assert.AreEqual(1, ranges.Count);
            Assert.IsTrue(ranges[0].WholeChain);
            Assert.AreEqual(start.AddSeconds(-DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].From);
            Assert.AreEqual(start.AddSeconds(19 * 20 + DBHelper.TelemetryPowerChainBuilder.PaddingSec), ranges[0].To);
        }

        [TestMethod]
        public void TelemetryPowerChains_LucidStillSplitsLongGaps()
        {
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder lucid = new DBHelper.TelemetryPowerChainBuilder(true);
            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            for (int i = 0; i < 4; i++)
                ranges.AddRange(lucid.Add(start.AddSeconds(i * 20), i == 0 || i == 3));

            // 90 s after the last dataset: a new chain even in Lucid mode
            ranges.AddRange(lucid.Add(start.AddSeconds(150), true));
            ranges.AddRange(lucid.Add(start.AddSeconds(170), false));
            ranges.AddRange(lucid.Finish());

            Assert.AreEqual(2, lucid.Chains);
            Assert.AreEqual(2, lucid.CorrectedChains);
            Assert.AreEqual(2, ranges.Count);
        }

        [TestMethod]
        public void TelemetryPowerChains_LucidLeavesChainWithoutDetectedDataset()
        {
            DateTime start = new DateTime(2026, 3, 1, 10, 0, 0);
            DBHelper.TelemetryPowerChainBuilder lucid = new DBHelper.TelemetryPowerChainBuilder(true);
            List<DBHelper.TelemetryPowerRange> ranges = new List<DBHelper.TelemetryPowerRange>();

            for (int i = 0; i < 20; i++)
                ranges.AddRange(lucid.Add(start.AddSeconds(i * 20), false));
            ranges.AddRange(lucid.Finish());

            Assert.AreEqual(1, lucid.Chains);
            Assert.AreEqual(0, lucid.CorrectedChains);
            Assert.AreEqual(0, ranges.Count);
        }

        [TestMethod]
        public void GetTPMSQueryRange_UsesTripEnd()
        {
            DateTime start = new DateTime(2026, 1, 1, 10, 0, 0);
            DateTime end = new DateTime(2026, 1, 1, 14, 0, 0);

            Tuple<string, string> range = DBHelper.GetTPMSQueryRange(start, end);

            Assert.AreEqual("2026-01-01 09:00:00", range.Item1);
            Assert.AreEqual("2026-01-01 15:00:00", range.Item2);
        }

        [TestMethod]
        public void TelemetryPowerCarNeedsCorrection_Thresholds()
        {
            // issue #1790: single datasets can look like a wrong value by chance, a car is only corrected
            // when a minimum number and share of its datasets cannot be an API value
            Assert.IsFalse(DBHelper.TelemetryPowerCarNeedsCorrection(0, 0));
            Assert.IsFalse(DBHelper.TelemetryPowerCarNeedsCorrection(19, 100));
            Assert.IsFalse(DBHelper.TelemetryPowerCarNeedsCorrection(20, 0));
            Assert.IsFalse(DBHelper.TelemetryPowerCarNeedsCorrection(20, 3000)); // share below 1 %
            Assert.IsTrue(DBHelper.TelemetryPowerCarNeedsCorrection(20, 2000));
            Assert.IsTrue(DBHelper.TelemetryPowerCarNeedsCorrection(45070, 45070));
        }

        /// <summary>
        /// the Teslalogger database is not available on every developer machine, the tests using it report
        /// Inconclusive instead of failing
        /// </summary>
        private static bool TelemetryPowerDatabaseAvailable()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    return true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("no Teslalogger database: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// pos datasets as written by the Lucid path since 1.63.12.0: LucidWebHelper hands over kW * 1.3596
        /// and InsertPosAsync converts the value to PS a second time; one dataset every 20 seconds
        /// </summary>
        private static void InsertTwiceConvertedPowerDatasets(DateTime start, int carID, int[] kilowatt)
        {
            for (int i = 0; i < kilowatt.Length; i++)
            {
                int wrongPS = (int)Math.Round(kilowatt[i] * 1.3596 * 1.35962, MidpointRounding.AwayFromZero);
                DBHelper.ExecuteSQLQuery($@"insert into pos (Datum, lat, lng, speed, power, CarID) values
    ('{start.AddSeconds(i * 20):yyyy-MM-dd HH:mm:ss}', 48.1850756, 9.9016996, 50, {wrongPS}, {carID})");
            }
        }

        private static List<int> ReadPowerValues(int carID, DateTime from, DateTime to)
        {
            List<int> power = new List<int>();
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(
                    "select power from pos where CarID = @carid and Datum >= @from and Datum < @to order by Datum", con))
                {
                    cmd.Parameters.AddWithValue("@carid", carID);
                    cmd.Parameters.AddWithValue("@from", from);
                    cmd.Parameters.AddWithValue("@to", to);
                    using (MySqlDataReader dr = cmd.ExecuteReader())
                    {
                        while (dr.Read())
                            power.Add(dr[0] == DBNull.Value ? int.MinValue : Convert.ToInt32(dr[0]));
                    }
                }
            }
            return power;
        }

        [TestMethod]
        public void MigrateTelemetryPower_LucidDatasetsEvery20SecondsAreCorrected()
        {
            // issue #1794: the Lucid chain rules correct a chain of 20 s datasets, the corrected values are
            // the same as the values of the Owner-/Fleet API path (integer kW * 1.35962)
            if (!TelemetryPowerDatabaseAvailable())
                Assert.Inconclusive("no Teslalogger database: start 'docker compose up -d database' to run this test");

            DateTime start = new DateTime(2026, 6, 1, 10, 0, 0);
            DateTime from = start.AddSeconds(-30);
            DateTime to = start.AddSeconds(20 * 12 + 30);
            int[] kilowatt = { 15, 40, 62, -8, 0, 88, 120, 33, 5, 71, 26, 49 };

            DBHelper.ExecuteSQLQuery($"delete from pos where CarID = 0 and Datum >= '{from:yyyy-MM-dd HH:mm:ss}' and Datum < '{to:yyyy-MM-dd HH:mm:ss}'");
            InsertTwiceConvertedPowerDatasets(start, 0, kilowatt);

            DBHelper.CorrectTelemetryPowerCarDatasets(0, true, from, to, new DateTime(2026, 5, 12), 1.3596, 1.3596,
                out int rows, out int chains, out int correctedChains, out int ranges,
                out DateTime firstAffected, out DateTime lastAffected);

            Assert.AreEqual(1, chains);
            Assert.AreEqual(1, correctedChains);
            Assert.AreEqual(1, ranges);
            Assert.AreEqual(kilowatt.Length, rows);

            List<int> corrected = ReadPowerValues(0, from, to);
            Assert.AreEqual(kilowatt.Length, corrected.Count);
            for (int i = 0; i < kilowatt.Length; i++)
            {
                int apiValue = (int)Math.Round(kilowatt[i] * 1.35962, MidpointRounding.AwayFromZero);
                Assert.AreEqual(apiValue, corrected[i], $"dataset {i} of {kilowatt[i]} kW");
            }

            DBHelper.ExecuteSQLQuery($"delete from pos where CarID = 0 and Datum >= '{from:yyyy-MM-dd HH:mm:ss}' and Datum < '{to:yyyy-MM-dd HH:mm:ss}'");
        }

        [TestMethod]
        public void MigrateTelemetryPower_TeslaChainRulesKeep20SecondDatasets()
        {
            // issue #1794: the same datasets must not be corrected for a Tesla: with ChainMaxGapSec = 15
            // every dataset is a chain of its own and stays below MinDetectedDatasets = 2
            if (!TelemetryPowerDatabaseAvailable())
                Assert.Inconclusive("no Teslalogger database: start 'docker compose up -d database' to run this test");

            DateTime start = new DateTime(2026, 7, 1, 10, 0, 0);
            DateTime from = start.AddSeconds(-30);
            DateTime to = start.AddSeconds(20 * 12 + 30);
            int[] kilowatt = { 15, 40, 62, -8, 0, 88, 120, 33, 5, 71, 26, 49 };

            DBHelper.ExecuteSQLQuery($"delete from pos where CarID = 0 and Datum >= '{from:yyyy-MM-dd HH:mm:ss}' and Datum < '{to:yyyy-MM-dd HH:mm:ss}'");
            InsertTwiceConvertedPowerDatasets(start, 0, kilowatt);
            List<int> before = ReadPowerValues(0, from, to);

            DBHelper.CorrectTelemetryPowerCarDatasets(0, false, from, to, new DateTime(2026, 5, 12), 1.3596, 1.3596 * 0.9,
                out int rows, out int chains, out int correctedChains, out int ranges,
                out DateTime firstAffected, out DateTime lastAffected);

            Assert.AreEqual(kilowatt.Length, chains);
            Assert.AreEqual(0, correctedChains);
            Assert.AreEqual(0, ranges);
            Assert.AreEqual(0, rows);

            CollectionAssert.AreEqual(before, ReadPowerValues(0, from, to));

            DBHelper.ExecuteSQLQuery($"delete from pos where CarID = 0 and Datum >= '{from:yyyy-MM-dd HH:mm:ss}' and Datum < '{to:yyyy-MM-dd HH:mm:ss}'");
        }

        [TestMethod]
        public void GetMigrationTimestamp_DetectsAValueStoredWithoutTime()
        {
            // issue #1790: the first builds of the fix stored their timestamps in the ts column of the kvs
            // table, which is a DATE. CorrectTelemetryPowerUpdateDay() must not change anything when it only
            // knows the day of the update.
            if (!TelemetryPowerDatabaseAvailable())
                Assert.Inconclusive("no Teslalogger database: start 'docker compose up -d database' to run this test");

            const string key = "UnitTestTelemetryPowerMigrationTimestamp";
            DBHelper.ExecuteSQLQuery($"delete from kvs where id = '{key}'");

            try
            {
                // current code: the timestamp is stored in longvalue, the ts column stays NULL
                KVS.InsertOrUpdate(key, new DateTimeOffset(new DateTime(2026, 12, 18, 14, 30, 0)).ToUnixTimeMilliseconds());
                DateTime withTime = DBHelper.GetMigrationTimestamp(key, out bool timeKnownWithTime);
                Assert.IsTrue(timeKnownWithTime);
                Assert.AreEqual(new DateTime(2026, 12, 18, 14, 30, 0), withTime);

                // a build of 14.12.2026: the timestamp was stored in the ts DATE column
                DBHelper.ExecuteSQLQuery($"delete from kvs where id = '{key}'");
                DBHelper.ExecuteSQLQuery($"insert into kvs (id, ts) values ('{key}', '2026-12-14')");
                DateTime dateOnly = DBHelper.GetMigrationTimestamp(key, out bool timeKnownDateOnly);
                Assert.IsFalse(timeKnownDateOnly);
                Assert.AreEqual(new DateTime(2026, 12, 14), dateOnly);

                // GetMigrationTimestamp() copies the date into longvalue, the ts column keeps the information
                DateTime secondRead = DBHelper.GetMigrationTimestamp(key, out bool timeKnownSecondRead);
                Assert.IsFalse(timeKnownSecondRead);
                Assert.AreEqual(new DateTime(2026, 12, 14), secondRead);
            }
            finally
            {
                DBHelper.ExecuteSQLQuery($"delete from kvs where id = '{key}'");
            }
        }

        [TestMethod]
        public void PrintKW_ReturnsKilowatt()
        {
            // issue #1790: InsertPosAsync expects kW and converts it to PS, the telemetry
            // path must not convert it and must not apply an efficiency factor
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);
            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            telemetry.lastPackVoltage = 350.6;
            telemetry.lastPackCurrent = -426.5; // discharging

            decimal? power = telemetry.PrintKW();
            Assert.IsNotNull(power);
            Assert.AreEqual(149.5m, Math.Round(power.Value, 1)); // 350.6 V * 426.5 A = 149.5 kW

            telemetry.lastPackCurrent = 100.0; // regenerating

            power = telemetry.PrintKW();
            Assert.IsNotNull(power);
            Assert.AreEqual(-35.1m, Math.Round(power.Value, 1));

            // a single wrong PackCurrent sample must not end up in the DB
            telemetry.lastPackCurrent = 100000.0;
            Assert.IsNull(telemetry.PrintKW());
        }

        [TestMethod]
        public void ACCharging1()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/ACCharging1.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 7)
                    expectedACCharge = true; // PackCurrent: 16.8

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }

            Assert.AreEqual(1.66, c.CurrentJSON.current_charge_energy_added);
            Assert.AreEqual(1.66, telemetry.charge_energy_added);
            Assert.AreEqual(72.6, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void ACCharging2()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/ACCharging2.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 6)
                    expectedACCharge = true; // PackCurrent: 16.8

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }

            Assert.AreEqual(0.08, c.CurrentJSON.current_charge_energy_added, 0.01);
            Assert.AreEqual(0.08, telemetry.charge_energy_added);
            Assert.AreEqual(5.3, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void ACCharging_typed()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "XP7YGCEK9PB000000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/ACCharging_typed.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 7)
                    expectedACCharge = true;
                else if(i == 59)
                    expectedACCharge = false;

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }

            Assert.AreEqual(1.34, c.CurrentJSON.current_charge_energy_added, 0.01);
            Assert.AreEqual(1.34, telemetry.charge_energy_added);
            Assert.AreEqual(20.2, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void ChargingDetailedWithoutChargingState()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/ChargingDetailedWithoutChargingState.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (!lines[i].Contains("\"data\""))
                    continue;

                if (i == 21)
                    expectedACCharge = true; // DetailedChargingState
                else if (i == 67)
                    expectedACCharge = false; // DetailedChargingState

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }
        }


        [TestMethod]
        public void ACChargingJustPreheating()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/ACChargingJustPreheating.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                
                if (i == 25)
                    expectedACCharge = true; // ACChargingPower: 3.2


                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DCCharging1()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DCCharging1.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 14)
                    expectedDCCharge = true; // PackCurrent: 473.0
                else if (i == 190)
                    expectedDCCharge = false; // FastChargerPresent = false / ChargeState: ClearFaults
                else if (i == 202)
                    expectedDriving = true; // VehicleSpeed = 6.8

                telemetry.handleMessageAsync(lines[i]).Wait();

                if (i == 190)
                {
                    Assert.AreEqual(35.76, c.CurrentJSON.current_charge_energy_added);
                    Assert.AreEqual(35.76, telemetry.charge_energy_added);
                }

                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DCCharging2()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DCCharging2.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 6)
                    expectedDCCharge = true; // DCChargingPower 7.3

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }

            Assert.AreEqual(10.4, c.CurrentJSON.current_charge_energy_added);
            Assert.AreEqual(10.4, telemetry.charge_energy_added);
            Assert.AreEqual(14.4, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void DCCharging3()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DCCharging3.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 19)
                    expectedDCCharge = true; 

                telemetry.handleMessageAsync(lines[i]).Wait();

                AssertStates(telemetry, i, lines[i]);
            }

            Assert.AreEqual(9.44, c.CurrentJSON.current_charge_energy_added);
            Assert.AreEqual(9.44, telemetry.charge_energy_added);
            Assert.AreEqual(31.9, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void DCCharging_typed()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "XP7YGCEK9PB000000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DCCharging_typed.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 17)
                    expectedDCCharge = true; // DCChargingPower: 13.47
                else if (i == 42)
                    expectedDCCharge = false; // DetailedChargeStateStopped
                else if (i == 64)
                    expectedDriving = true; // VehicleSpeed = 0.62

                telemetry.handleMessageAsync(lines[i]).Wait();
                if (i == 15)
                {
                    Assert.AreEqual(true, c.CurrentJSON.current_battery_heater);
                }

                if (i == 42)
                {
                    Assert.AreEqual(0.24, c.CurrentJSON.current_charge_energy_added);
                    Assert.AreEqual(0.24, telemetry.charge_energy_added);
                }

                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DrivingByGear()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DrivingByGear.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 13)
                    expectedDriving = true; // Gear: D
                else if (i == 38)
                    expectedDriving = false; // Gear: P

                telemetry.handleMessageAsync(lines[i]).Wait();
                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DrivingByGear_typed()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "XP7YGCEK9PB000000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DrivingByGear_typed.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 1)
                    expectedDriving = true; // Gear: D
                else if (i == 6)
                    expectedDriving = false; // Gear: P

                telemetry.handleMessageAsync(lines[i]).Wait();
                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DrivingBySpeed()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DrivingBySpeed.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 15)
                    expectedDriving = true; // VehicleSpeed: 16.15
                else if (i == 37)
                    expectedDriving = false; // Gear: P

                telemetry.handleMessageAsync(lines[i]).Wait();
                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void DoorsTyped()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var lines = LoadData("../../testdata/DoorsTyped.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();

                if (i == 0)
                    CheckDoors(c, false, false, false, false, false, false);
                else if (i == 1)
                    CheckDoors(c, true, false, true, false, false, false);
                else if (i == 2)
                    CheckDoors(c, true, false, false, false, false, false);
                else if (i == 3)
                    CheckDoors(c, true, false, false, false, false, false);
                else if (i == 4)
                    CheckDoors(c, false, false, false, false, false, false);
                else if (i == 5)
                    CheckDoors(c, false, true, false, false, false, false);
                else if (i == 6)
                    CheckDoors(c, false, false, false, false, false, false);
                else if (i == 7)
                    CheckDoors(c, false, false, false, true, false, false);
                else if (i == 8)
                    CheckDoors(c, false, false, false, false, false, false);
                else if (i == 9)
                    CheckDoors(c, false, false, false, false, true, false);
                else if (i == 10)
                    CheckDoors(c, false, false, false, false, false, false);
                else if (i == 11)
                    CheckDoors(c, false, false, false, false, false, true);
                else if (i == 12)
                    CheckDoors(c, false, true, true, true, false, true);
                else if (i == 13)
                    CheckDoors(c, true, true, true, true, false, true);
                else if (i == 14)
                    CheckDoors(c, true, true, true, true, true, true);
                else if (i == 15)
                    CheckDoors(c, true, true, true, true, false, true);
                else if(i == 16)
                    CheckDoors(c, false, false, true, true, false, false);
                else if (i == 17)
                    CheckDoors(c, false, false, false, false, false, false);

            }
        }

        void CheckDoors(Car car, bool trunkFront, bool trunkRear, bool driverFront, bool passengerFront, bool pessengerRear, bool driverRear)
        {
            if (car.teslaAPIState.GetInt("df", out int df) && df > 0 != driverFront)
                Assert.Fail("DriverFront door state wrong!");

            if (car.teslaAPIState.GetInt("ft", out int ft) && ft > 0 != trunkFront)
                Assert.Fail("TrunkFront door state wrong!");

            if (car.teslaAPIState.GetInt("rt", out int rt) && rt > 0 != trunkRear)
                Assert.Fail("TrunkRear door state wrong!");
            
            if (car.teslaAPIState.GetInt("pf", out int pf) && pf > 0 != passengerFront)
                Assert.Fail("PassengerFront door state wrong!");

            if (car.teslaAPIState.GetInt("pr", out int pr) && pr > 0 != pessengerRear)
                Assert.Fail("PessengerRear door state wrong!");

            if (car.teslaAPIState.GetInt("dr", out int dr) && dr > 0 != driverRear)
                Assert.Fail("DriverRear door state wrong!");
        }

        [TestMethod]
        public void DrivingBySpeed_typed()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "XP7YGCEK9PB000000", "", null, false);
            c.FleetAPI = true;

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/DrivingBySpeed_typed.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                if (i == 0)
                {
                    expectedDriving = true; // VehicleSpeed: 1.86
                }
                else if (i == 16)
                {
                    expectedDriving = false; // Gear: P
                    c.GetTeslaAPIState().GetInt("heading", out int heading);
                    Assert.AreEqual(127, heading);
                }

                telemetry.handleMessageAsync(lines[i]).Wait();
                AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void PluggedInNotChargingPrecondition()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/PluggedIn-NotCharging-Precondition.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();
                Assert.Inconclusive("Test skipped! Known problem");
                // AssertStates(telemetry, i, lines[i]);
            }
        }

        [TestMethod]
        public void Route()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/Route.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();
                if (i == 0)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_destination);
                }
                else if (i == 14)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(22, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual("Arbeit", c.CurrentJSON.active_route_destination);
                }
                else if (i == 15)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(58, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(22, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual("Arbeit", c.CurrentJSON.active_route_destination);
                }
                else if (i == 19)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(58, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(22, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual("Arbeit", c.CurrentJSON.active_route_destination);
                }
                else if (i == 25)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(22, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_destination);
                }
                else if (i == 30)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(58, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(22, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual(null, c.CurrentJSON.active_route_destination);
                }
                else if (i == 35)
                {
                    Assert.AreEqual(0, c.CurrentJSON.active_route_traffic_minutes_delay);
                    Assert.AreEqual(58, c.CurrentJSON.active_route_energy_at_arrival);
                    Assert.AreEqual(29, c.CurrentJSON.active_route_km_to_arrival);
                    Assert.AreEqual(26, c.CurrentJSON.active_route_minutes_to_arrival);
                    Assert.AreEqual("Rot an der Rot", c.CurrentJSON.active_route_destination);
                }
            }
        }

        [TestMethod]
        public void SWUpdate()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "XP7YGCEK9PB000000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.handleACChargeChange += Telemetry_handleACChargeChange;

            var lines = LoadData("../../testdata/SWUpdate.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();
                if (i == 0)
                {
                    Assert.AreEqual("", c.CurrentJSON.software_update_version);
                    Assert.AreEqual("", c.CurrentJSON.software_update_status);
                }
                else if (i == 3)
                {
                    Assert.AreEqual("2025.2.6", c.CurrentJSON.software_update_version);
                    Assert.AreEqual("Downloading", c.CurrentJSON.software_update_status);
                }
                else if (i == 7)
                {
                    Assert.AreEqual("2025.2.6", c.CurrentJSON.software_update_version);
                    Assert.AreEqual("Installing", c.CurrentJSON.software_update_status);
                }
                else if (i == 11)
                {
                    Assert.AreEqual("", c.CurrentJSON.software_update_version);
                    Assert.AreEqual("", c.CurrentJSON.software_update_status);
                }
            }
        }

        private void AssertStates(TelemetryParser telemetry, int line, string content)
        {
            Assert.AreEqual(expectedACCharge, telemetry.acCharging, $"\r\nLine: {line}\r\n" +content);
            Assert.AreEqual(expectedDriving, telemetry.Driving, $"\r\nLine: {line}\r\n" + content);
            Assert.AreEqual(expectedDCCharge, telemetry.dcCharging, $"\r\nLine: {line}\r\n" + content);
        }

        private void Telemetry_handleACChargeChange(object sender, EventArgs e)
        {
            TelemetryParser telemetryParser = (TelemetryParser)sender;
            Assert.AreEqual(expectedACCharge, telemetryParser.acCharging);
        }

        [TestMethod]
        public void TimestampParsing_ConsistentLocalTime_ShortTimestamp()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            string jsonWithShortTimestamp = @"{""data"":[{""key"":""DCChargingEnergyIn"", ""value"":{""doubleValue"":1.9999999552965164}}], ""createdAt"":""2026-04-02T23:49:18.190024Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}";

            telemetry.handleMessageAsync(jsonWithShortTimestamp).Wait();

            Assert.IsTrue(telemetry.lastMessageReceived > DateTime.MinValue);
        }

        [TestMethod]
        public void TimestampParsing_ConsistentLocalTime_LongTimestamp()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            string jsonWithLongTimestamp = @"{""data"":[{""key"":""EstBatteryRange"", ""value"":{""doubleValue"":101.18083253102942}}, {""key"":""ChargerVoltage"", ""value"":{""doubleValue"":244.76099867373705}}, {""key"":""ACChargingEnergyIn"", ""value"":{""doubleValue"":2.1228333649660103}}, {""key"":""NumModuleTempMin"", ""value"":{""intValue"":10}}, {""key"":""TimeToFullCharge"", ""value"":{""doubleValue"":3.050000499933958}}], ""createdAt"":""2026-04-02T23:49:50.689564636Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}";

            telemetry.handleMessageAsync(jsonWithLongTimestamp).Wait();

            Assert.IsTrue(telemetry.lastMessageReceived > DateTime.MinValue);
        }

        [TestMethod]
        public void TimestampParsing_VerifyLocalTimeZoneHandling()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            string jsonWithUTCTimestamp = @"{""data"":[{""key"":""Soc"", ""value"":{""doubleValue"":50.5}}], ""createdAt"":""2026-04-02T23:49:18.190024Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}";

            telemetry.handleMessageAsync(jsonWithUTCTimestamp).Wait();

            Assert.AreEqual(50.5, telemetry.lastSoc, 0.1);
            Assert.IsTrue(telemetry.lastMessageReceived > DateTime.MinValue);
        }

        [TestMethod]
        public void TimestampParsing_MultipleMessages_ConsistentBehavior()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            string[] jsonMessages = new string[]
            {
                @"{""data"":[{""key"":""DCChargingEnergyIn"", ""value"":{""doubleValue"":1.9999999552965164}}], ""createdAt"":""2026-04-02T23:49:18.190024Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}",
                @"{""data"":[{""key"":""EstBatteryRange"", ""value"":{""doubleValue"":101.18083253102942}}], ""createdAt"":""2026-04-02T23:49:50.689564636Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}",
                @"{""data"":[{""key"":""Soc"", ""value"":{""doubleValue"":75.0}}], ""createdAt"":""2026-04-03T00:15:30.123456789Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}",
                @"{""data"":[{""key"":""IdealBatteryRange"", ""value"":{""doubleValue"":250.5}}], ""createdAt"":""2026-04-03T01:00:00.9999999Z"", ""vin"":""5YJ3E7EA3LF700000"", ""isResend"":false}"
            };

            DateTime firstMessageTime = DateTime.MinValue;

            for (int i = 0; i < jsonMessages.Length; i++)
            {
                telemetry.handleMessageAsync(jsonMessages[i]).Wait();
                
                if (i == 0)
                {
                    firstMessageTime = telemetry.lastMessageReceived;
                }

                Assert.IsTrue(telemetry.lastMessageReceived > DateTime.MinValue, $"Message {i} failed to update lastMessageReceived");
            }

            Assert.IsTrue(telemetry.lastMessageReceived >= firstMessageTime);
            Assert.AreEqual(75.0, telemetry.lastSoc, 0.1);
        }

        [TestMethod]
        public void Raven1()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJSA7E27LF000000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var lines = LoadData("../../testdata/Raven1.txt");

            Assert.IsFalse(c.Raven);

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();
                if (i == 0)
                {
                    Assert.IsTrue(c.Raven);
                    Assert.AreEqual(142.3,telemetry.lastIdealBatteryRange, 0.1);
                }
            }
            Assert.AreEqual(142.3, telemetry.lastIdealBatteryRange, 0.1);
        }

        [TestMethod]
        public void Raven2()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJSA7E27LF000000", "", null, false);
            c.Raven = true;

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var lines = LoadData("../../testdata/Raven2.txt");

            for (int i = 0; i < lines.Count; i++)
            {
                telemetry.handleMessageAsync(lines[i]).Wait();
                if (i == 18)
                {
                    Assert.IsTrue(c.Raven);
                    Assert.AreEqual(476.1, telemetry.lastIdealBatteryRange, 0.1);
                }
            }
            Assert.AreEqual(476.1, telemetry.lastIdealBatteryRange, 0.1);
        }

        [TestMethod]
        public void InvalidValues()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            string jsonMessage = @"{ ""data"": [ { ""key"": ""IsolationResistance"", ""value"": { ""invalid"": true } }, { ""key"": ""Soc"", ""value"": { ""doubleValue"": 79.80604677695379 } }, { ""key"": ""SentryMode"", ""value"": { ""sentryModeStateValue"": ""SentryModeStateOff"" } }, { ""key"": ""ChargeLimitSoc"", ""value"": { ""intValue"": 80 } }, { ""key"": ""DestinationName"", ""value"": { ""invalid"": true } }, { ""key"": ""InsideTemp"", ""value"": { ""invalid"": true } }, { ""key"": ""TimeToFullCharge"", ""value"": { ""invalid"": true } }, { ""key"": ""BrickVoltageMax"", ""value"": { ""invalid"": true } }, { ""key"": ""Version"", ""value"": { ""stringValue"": ""2026.14.6"" } }, { ""key"": ""DetailedChargeState"", ""value"": { ""invalid"": true } }, { ""key"": ""MinutesToArrival"", ""value"": { ""invalid"": true } }, { ""key"": ""DoorState"", ""value"": { ""doorValue"": { } } }, { ""key"": ""FdWindow"", ""value"": { ""windowStateValue"": ""WindowStateClosed"" } }, { ""key"": ""NumBrickVoltageMax"", ""value"": { ""invalid"": true } }, { ""key"": ""FastChargerPresent"", ""value"": { ""invalid"": true } }, { ""key"": ""Locked"", ""value"": { ""booleanValue"": true } }, { ""key"": ""VehicleSpeed"", ""value"": { ""invalid"": true } }, { ""key"": ""ServiceMode"", ""value"": { ""booleanValue"": false } }, { ""key"": ""DCChargingEnergyIn"", ""value"": { ""doubleValue"": 30.119999326765537 } }, { ""key"": ""DCChargingPower"", ""value"": { ""doubleValue"": 0 } }, { ""key"": ""VehicleName"", ""value"": { ""stringValue"": ""MI-DC2"" } }, { ""key"": ""OutsideTemp"", ""value"": { ""invalid"": true } }, { ""key"": ""ChargeState"", ""value"": { ""invalid"": true } }, { ""key"": ""Trim"", ""value"": { ""stringValue"": ""P74D"" } }, { ""key"": ""PreconditioningEnabled"", ""value"": { ""booleanValue"": false } }, { ""key"": ""MilesToArrival"", ""value"": { ""invalid"": true } }, { ""key"": ""TpmsPressureFl"", ""value"": { ""invalid"": true } }, { ""key"": ""RdWindow"", ""value"": { ""windowStateValue"": ""WindowStateClosed"" } }, { ""key"": ""BrickVoltageMin"", ""value"": { ""invalid"": true } }, { ""key"": ""ExpectedEnergyPercentAtTripArrival"", ""value"": { ""invalid"": true } }, { ""key"": ""TpmsPressureRl"", ""value"": { ""invalid"": true } }, { ""key"": ""FpWindow"", ""value"": { ""windowStateValue"": ""WindowStateClosed"" } }, { ""key"": ""ModuleTempMin"", ""value"": { ""invalid"": true } }, { ""key"": ""ACChargingPower"", ""value"": { ""invalid"": true } }, { ""key"": ""CarType"", ""value"": { ""carTypeValue"": ""CarTypeModel3"" } }, { ""key"": ""DefrostForPreconditioning"", ""value"": { ""booleanValue"": false } }, { ""key"": ""PackVoltage"", ""value"": { ""invalid"": true } }, { ""key"": ""IdealBatteryRange"", ""value"": { ""invalid"": true } }, { ""key"": ""ACChargingEnergyIn"", ""value"": { ""doubleValue"": 31.2928893551909 } }, { ""key"": ""TpmsPressureFr"", ""value"": { ""invalid"": true } }, { ""key"": ""Gear"", ""value"": { ""invalid"": true } }, { ""key"": ""NumBrickVoltageMin"", ""value"": { ""invalid"": true } }, { ""key"": ""Odometer"", ""value"": { ""doubleValue"": 103359.29105322216 } }, { ""key"": ""PackCurrent"", ""value"": { ""invalid"": true } }, { ""key"": ""Location"", ""value"": { ""locationValue"": { ""latitude"": 52.194318, ""longitude"": 14.40854 } } }, { ""key"": ""RouteTrafficMinutesDelay"", ""value"": { ""invalid"": true } }, { ""key"": ""TpmsPressureRr"", ""value"": { ""invalid"": true } }, { ""key"": ""RpWindow"", ""value"": { ""windowStateValue"": ""WindowStateClosed"" } }, { ""key"": ""BatteryHeaterOn"", ""value"": { ""invalid"": true } } ], ""createdAt"": ""2026-06-07T05:52:43.492471734Z"", ""vin"": ""5YJ3E7EA3LF700000"" }";

            DateTime firstMessageTime = DateTime.MinValue;

            telemetry.handleMessageAsync(jsonMessage).Wait();
            firstMessageTime = telemetry.lastMessageReceived;
        }

        [TestMethod]
        public void LoginRespone_TokenExpired_FiresTokenRefreshedEventAndCallsGetToken()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            bool tokenRefreshedEventFired = false;
            telemetry.handleTokenRefreshed += (sender, e) => { tokenRefreshedEventFired = true; };

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""error"": ""token expired (401)"" } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.IsTrue(testWebHelper.getTokenCalled, "GetToken() should be called when the login fails with token expired!");
            Assert.IsTrue(tokenRefreshedEventFired, "handleTokenRefreshed event should be fired after token refresh!");
            Assert.AreEqual("Telemetry Login Error!!! Check Logfile!", c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_TokenExpired_TokenRefreshFails_DoesNotFireTokenRefreshedEvent()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.tokenRefreshFailedBackoffMs = 0;

            var testWebHelper = new TestWebHelper(c, failGetToken: true);
            c.webhelper = testWebHelper;

            bool tokenRefreshedEventFired = false;
            telemetry.handleTokenRefreshed += (sender, e) => { tokenRefreshedEventFired = true; };

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""error"": ""token expired (401)"" } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.IsTrue(testWebHelper.getTokenCalled, "GetToken() should be called when the login fails with token expired!");
            Assert.IsFalse(tokenRefreshedEventFired, "handleTokenRefreshed event should NOT be fired when the token refresh fails (no new token) - otherwise the client reconnects in a tight loop!");
            Assert.AreEqual("Telemetry Login Error!!! Check Logfile!", c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_Ok_DoesNotFireTokenRefreshedEvent()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            bool tokenRefreshedEventFired = false;
            telemetry.handleTokenRefreshed += (sender, e) => { tokenRefreshedEventFired = true; };

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Config"": ""paid3"", ""Response"": { ""updated_vehicles"": ""1"" } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.IsFalse(tokenRefreshedEventFired, "handleTokenRefreshed event should NOT be fired on successful login!");
            Assert.IsFalse(testWebHelper.getTokenCalled, "GetToken() should not be called on successful login!");
            Assert.AreEqual(null, c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_ConfigAlreadySent_DoesNotFireTokenRefreshedEvent()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            bool tokenRefreshedEventFired = false;
            telemetry.handleTokenRefreshed += (sender, e) => { tokenRefreshedEventFired = true; };

            string json = @"{ ""Teslalogger"": ""ConfigAlreadySent"", ""Config"": ""paid3"" }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.IsFalse(tokenRefreshedEventFired, "handleTokenRefreshed event should NOT be fired on ConfigAlreadySent!");
            Assert.IsFalse(testWebHelper.getTokenCalled, "GetToken() should not be called on ConfigAlreadySent!");
            Assert.AreEqual(null, c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_MaxConfigs_SetsFatalErrorForMatchingVin()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LFXXXXXX", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""skipped_vehicles"": { ""missing_key"": [], ""unsupported_hardware"": [], ""unsupported_firmware"": [], ""max_configs"": [ ""5YJ3E7EA3LFXXXXXX"" ] } } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.AreEqual("max_configs", c.CurrentJSON.FatalError);
            Assert.IsFalse(testWebHelper.getTokenCalled, "GetToken() should not be called for max_configs!");
        }

        [TestMethod]
        public void LoginRespone_MaxConfigs_OtherVin_KeepsGenericFatalError()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LFYYYYYY", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""skipped_vehicles"": { ""max_configs"": [ ""5YJ3E7EA3LFXXXXXX"" ] } } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.AreEqual("Telemetry Login Error!!! Check Logfile!", c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_UnsupportedHardware_ShowsOwnFatalErrorNotMissingKey()
        {
            // Tesla reports cars that can never pair a virtual key (e.g. old Model S/X) in
            // unsupported_hardware and missing_key at the same time — the own marker lets the
            // dashboard offer the Owners API instead of the tesla.com/_ak setup page.
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJSA7H23FF083440", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""skipped_vehicles"": { ""missing_key"": [ ""5YJSA7H23FF083440"" ], ""unsupported_hardware"": [ ""5YJSA7H23FF083440"" ], ""unsupported_firmware"": [], ""max_configs"": [] } } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.AreEqual("unsupported_hardware", c.CurrentJSON.FatalError);
            Assert.IsFalse(testWebHelper.getTokenCalled, "GetToken() should not be called for unsupported_hardware!");
        }

        [TestMethod]
        public void LoginRespone_UnsupportedHardware_ReplacesStoredMissingKeyFatalError()
        {
            // A "missing_key" stored by an earlier version has to be replaced by the
            // unsupported_hardware marker so the dashboard offers the right action.
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJSA7H23FF083440", "", null, false);
            c.CurrentJSON.FatalError = "missing_key";

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""skipped_vehicles"": { ""missing_key"": [ ""5YJSA7H23FF083440"" ], ""unsupported_hardware"": [ ""5YJSA7H23FF083440"" ], ""unsupported_firmware"": [], ""max_configs"": [] } } }";

            telemetry.handleMessageAsync(json).Wait();

            Assert.AreEqual("unsupported_hardware", c.CurrentJSON.FatalError);
        }

        [TestMethod]
        public void LoginRespone_TokenExpired_RepeatedRejection_PausesBeforeRelogin()
        {
            // Ein frisches Token hilft nicht, wenn Tesla die Config trotzdem ablehnt: ab dem zweiten
            // Fall muss vor dem Relogin pausiert werden, sonst reconnectet der Client im Sekundentakt.
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.telemetryLoginRejectedBackoffMs = 500;
            telemetry.telemetryLoginRejectedBackoffMaxMs = 500;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            bool tokenRefreshedEventFired = false;
            telemetry.handleTokenRefreshed += (sender, e) => { tokenRefreshedEventFired = true; };

            string json = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""error"": ""token expired (401)"" } }";

            var watch = System.Diagnostics.Stopwatch.StartNew();
            telemetry.handleMessageAsync(json).Wait();
            long firstMs = watch.ElapsedMilliseconds;

            Assert.IsTrue(tokenRefreshedEventFired, "beim ersten Fall sofort wieder connecten - Token war ja erneuert");

            tokenRefreshedEventFired = false;
            watch.Restart();
            telemetry.handleMessageAsync(json).Wait();
            long secondMs = watch.ElapsedMilliseconds;

            Assert.IsTrue(tokenRefreshedEventFired, "nach der Pause darf weiter neu verbunden werden!");
            Assert.IsTrue(secondMs >= 400, $"zweiter Fall muss pausieren, gemessen {secondMs} ms (erster: {firstMs} ms)");
        }

        [TestMethod]
        public void LoginRespone_Ok_ClearsTheRepeatedRejectionPause()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);

            var telemetry = new TelemetryParser(c);
            telemetry.databaseCalls = false;
            telemetry.telemetryLoginRejectedBackoffMs = 500;
            telemetry.telemetryLoginRejectedBackoffMaxMs = 500;

            var testWebHelper = new TestWebHelper(c);
            c.webhelper = testWebHelper;

            string rejected = @"{ ""Teslalogger"": ""LoginRespone"", ""Response"": { ""updated_vehicles"": 0, ""error"": ""token expired (401)"" } }";
            string ok = @"{ ""Teslalogger"": ""LoginRespone"", ""Config"": ""paid3"", ""Response"": { ""updated_vehicles"": ""1"" } }";

            telemetry.handleMessageAsync(rejected).Wait();   // Fall 1: ohne Pause
            telemetry.handleMessageAsync(rejected).Wait();   // Fall 2: mit Pause
            telemetry.handleMessageAsync(ok).Wait();         // Config läuft wieder -> Zähler zurück

            // Der nächste Ablehnungsfall ist wieder der erste nach dem Reset: ohne Pause.
            var watch = System.Diagnostics.Stopwatch.StartNew();
            telemetry.handleMessageAsync(rejected).Wait();
            long ms = watch.ElapsedMilliseconds;

            Assert.IsTrue(ms < 400, $"nach erfolgreichem Login darf keine Pause mehr liegen, gemessen {ms} ms");
        }

        [TestMethod]
        public void IsUsableNewToken_AcceptsOnlyADifferentRealToken()
        {
            Assert.IsTrue(TelemetryParser.IsUsableNewToken("new_token", "old_token"));

            Assert.IsFalse(TelemetryParser.IsUsableNewToken("old_token", "old_token"), "gleiches Token = Refresh fehlgeschlagen");
            Assert.IsFalse(TelemetryParser.IsUsableNewToken("", "old_token"));
            Assert.IsFalse(TelemetryParser.IsUsableNewToken(null, "old_token"));
            Assert.IsFalse(TelemetryParser.IsUsableNewToken("NULL", "old_token"));
        }

        [TestMethod]
        public void BackoffMs_DoublesAndStaysCapped()
        {
            Assert.AreEqual(1000, TelemetryParser.BackoffMs(1, 1000, 10000));
            Assert.AreEqual(2000, TelemetryParser.BackoffMs(2, 1000, 10000));
            Assert.AreEqual(4000, TelemetryParser.BackoffMs(3, 1000, 10000));
            Assert.AreEqual(8000, TelemetryParser.BackoffMs(4, 1000, 10000));
            Assert.AreEqual(10000, TelemetryParser.BackoffMs(5, 1000, 10000));
            Assert.AreEqual(10000, TelemetryParser.BackoffMs(50, 1000, 10000));
            Assert.AreEqual(0, TelemetryParser.BackoffMs(3, 0, 10000), "0 schaltet die Pause ab (Tests)");
        }

        [TestMethod]
        public void ReconnectBackoffSec_GrowsWithQuickDisconnectsAndIsCapped()
        {
            Assert.AreEqual(5, TelemetryConnectionWS.ReconnectBackoffSec(1));
            Assert.AreEqual(10, TelemetryConnectionWS.ReconnectBackoffSec(2));
            Assert.AreEqual(20, TelemetryConnectionWS.ReconnectBackoffSec(3));
            Assert.AreEqual(40, TelemetryConnectionWS.ReconnectBackoffSec(4));
            Assert.AreEqual(300, TelemetryConnectionWS.ReconnectBackoffSec(10));
            Assert.AreEqual(300, TelemetryConnectionWS.ReconnectBackoffSec(1000));
        }

        [TestMethod]
        public void InsertAlert_DuplicateAudience_DoesNotThrowDuplicateKey()
        {
            // Exceptionless stack 6499faa20e376c000f08274e: a telemetry alert payload whose "audiences"
            // array contains the same audience twice ("Service" x2) - the second plain insert threw
            // "Duplicate entry '<alertID>-2' for key 'PRIMARY'" on alert_audiences (PK alertsID+audienceID).
            RequireAlertSchema();

            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);
            var telemetry = new TelemetryParser(c);

            string alertName = "UnitTest_DuplicateAudience";
            ClearUnitTestAlerts(alertName);

            string jsonAlert = "{"
                + "\"name\": \"" + alertName + "\","
                + "\"startedAt\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\","
                + "\"audiences\": [\"Customer\", \"Service\", \"Service\", \"Garage\"]"
                + "}";
            object ji = Newtonsoft.Json.Linq.JObject.Parse(jsonAlert);

            System.Reflection.MethodInfo insertAlertAsync = typeof(TelemetryParser).GetMethod("InsertAlertAsync",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.IsNotNull(insertAlertAsync, "InsertAlertAsync not found - method renamed?");

            // must not throw: before the fix the second "Service" raised MySqlException 1062 here
            Task task = (Task)insertAlertAsync.Invoke(telemetry, new object[] { ji, "" });
            task.Wait();

            // process the same alert again - delete + insert has to stay idempotent
            task = (Task)insertAlertAsync.Invoke(telemetry, new object[] { ji, "" });
            task.Wait();

            List<int> audienceIDs = GetUnitTestAlertAudienceIDs(alertName);

            // Customer(1) and Service(2) exactly once, duplicate suppressed,
            // unknown audience "Garage" must not end up as audienceID -1
            CollectionAssert.AreEquivalent(new List<int> { 1, 2 }, audienceIDs,
                "expected exactly Customer(1) and Service(2), got: " + string.Join(",", audienceIDs));

            ClearUnitTestAlerts(alertName);
        }

        [TestMethod]
        public void AlertBatch_MalformedAlertDoesNotStopRestOfBatch()
        {
            // handleMessageAsync processes the alerts batch: a malformed alert must neither throw out
            // of handleMessageAsync (kills the receive loop) nor skip the remaining alerts of the batch.
            RequireAlertSchema();

            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF700000", "", null, false);
            var telemetry = new TelemetryParser(c);

            string alertName = "UnitTest_AlertBatch";
            ClearUnitTestAlerts(alertName);

            string msg = "{"
                + "\"vin\": \"5YJ3E7EA3LF700000\","
                + "\"createdAt\": \"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + "\","
                + "\"alerts\": ["
                + "{ \"name\": \"" + alertName + "\", \"startedAt\": \"broken\" }," // malformed: no audiences, bad startedAt
                + "{ \"name\": \"" + alertName + "\", \"startedAt\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\", \"audiences\": [\"Customer\", \"Service\", \"Service\"] }"
                + "]"
                + "}";

            // must not throw (InsertAlertAsync is awaited with a per-alert catch since the await fix)
            telemetry.handleMessageAsync(msg).Wait();

            List<int> audienceIDs = GetUnitTestAlertAudienceIDs(alertName);
            CollectionAssert.AreEquivalent(new List<int> { 1, 2 }, audienceIDs,
                "the valid alert after the malformed one must still be stored, got: " + string.Join(",", audienceIDs));

            ClearUnitTestAlerts(alertName);
        }

        private static void RequireAlertSchema()
        {
            try
            {
                if (!DBHelper.TableExists("alert_audiences"))
                {
                    // fresh test database: create only the alert related tables
                    typeof(UpdateTeslalogger)
                        .GetMethod("CheckDBSchema_Alerts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                        .Invoke(null, null);
                }
            }
            catch (Exception ex)
            {
                Assert.Inconclusive("Database not reachable (" + DBHelper.GetDBConnectionstring(true) + "): " + ex.Message);
            }
        }

        private static List<int> GetUnitTestAlertAudienceIDs(string alertName)
        {
            List<int> audienceIDs = new List<int>();
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"select aa.audienceID
                        from alert_audiences aa
                        join alerts a on aa.alertsID = a.ID
                        join alert_names n on a.nameID = n.ID
                        where n.Name = @name", con))
                {
                    cmd.Parameters.AddWithValue("@name", alertName);
                    using (MySqlDataReader reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                            audienceIDs.Add(reader.GetInt32(0));
                    }
                }
            }
            return audienceIDs;
        }

        private static void ClearUnitTestAlerts(string alertName)
        {
            DBHelper.ExecuteSQLQuery($"delete aa from alert_audiences aa join alerts a on aa.alertsID = a.ID join alert_names n on a.nameID = n.ID where n.Name = '{alertName}'");
            DBHelper.ExecuteSQLQuery($"delete a from alerts a join alert_names n on a.nameID = n.ID where n.Name = '{alertName}'");
            DBHelper.ExecuteSQLQuery($"delete from alert_names where Name = '{alertName}'");
        }

        List<string> LoadData(string path)
        {
            if (!System.IO.File.Exists(path))
                path = "../" + path;

            List<string> data = new List<string>();
            string[] lines = System.IO.File.ReadAllLines(path);
            foreach (string line in lines)
            {
                var pos = line.IndexOf("*** FT:");
                if (pos > 0)
                {
                    string s = line.Substring(pos + 7);
                    data.Add(s);
                    continue;
                }

                pos = line.IndexOf("\"data\"");
                if (pos > 0)
                {
                    string s = line.Substring(pos-2);
                    data.Add(s);
                    continue;
                }
            }
            return data;
        }
    }

    class TestWebHelper : WebHelper
    {
        public bool getTokenCalled = false;

        bool failGetToken;

        internal TestWebHelper(Car car, bool failGetToken = false) : base(car)
        {
            this.failGetToken = failGetToken;
        }

        public override string GetToken()
        {
            getTokenCalled = true;
            return failGetToken ? "NULL" : "test_token";
        }
    }
}
