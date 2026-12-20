using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using TeslaLogger;
using TeslaLoggerNET8.Mercedes;

namespace UnitTestsTeslalogger
{
    /// <summary>
    /// Tests the Mercedes signal parser (MercedesWebHelper.ParseMercedesData) against JSON
    /// documents of the mbapi2020 standalone daemon. Fixtures are based on real daemon output
    /// for an EQV 300 (VIN and license plate anonymized) and live in testdata/Mercedes_*.json.
    /// </summary>
    [TestClass]
    public class UnitTestMercedesParser
    {
        // A parked snapshot: core telemetry, lock fallback and TPMS must all be parsed.
        [TestMethod]
        public void Mercedes_ParkedSnapshot_ParsesCoreTelemetry()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));

            Assert.AreEqual(41, c.CurrentJSON.current_battery_level, "electric.soc = 41");
            Assert.AreEqual(131, c.CurrentJSON.current_ideal_battery_range_km, "soc 41 % x maxrange 320 km = 131 km");
            Assert.AreEqual(28282, c.CurrentJSON.current_odometer, "odometer.odo = 28282 km");
            Assert.AreEqual(80, c.CurrentJSON.charge_limit_soc, "electric.maxSoc = 80 %");
            Assert.AreEqual(50.658545, c.CurrentJSON.GetLatitude(), 6, "location.positionLat");
            Assert.AreEqual(7.306014, c.CurrentJSON.GetLongitude(), 6, "location.positionLong");
            Assert.AreEqual(154, c.CurrentJSON.heading, "location.positionHeading 153.5 rounds to 154");
            Assert.IsFalse(c.CurrentJSON.current_is_preconditioning, "precond.precondActive = false");

            Assert.IsFalse(wh.ChargingState(), "chargingactive 0 + chargingstatus 2 (charge break) must not be charging");
            Assert.IsFalse(wh.DrivingState(), "ignitionstate 0 and no movement must not be driving");

            double[] tires = wh.LastTirePressuresBar();
            Assert.AreEqual(2.725, tires[0], 3, "front left 272.5 kPa -> 2.725 bar");
            Assert.AreEqual(2.775, tires[1], 3, "front right 277.5 kPa -> 2.775 bar");
            Assert.AreEqual(2.70, tires[2], 3, "rear left 270.0 kPa -> 2.70 bar");
            Assert.AreEqual(2.725, tires[3], 3, "rear right 272.5 kPa -> 2.725 bar");
        }

        // Model name and software version come from the CAI master data in meta, not from signals.
        [TestMethod]
        public void Mercedes_ModelAndSoftwareVersion_ComeFromMeta()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));

            Assert.AreEqual("Mercedes EQV 300 AVANTGARDE", c.ModelName);
            Assert.AreEqual("11.0.9 (D) 0000", c.CurrentJSON.current_car_version,
                "head unit version is stored with the Teslalogger ' 0000' build suffix");
        }

        // The EQV reports doorLockStatusOverall as error (retrievalstatus 4); the parser must
        // fall back to doorlockstatusvehicle (2 = locked) and later to its 0 = unlocked value.
        [TestMethod]
        public void Mercedes_LockStatus_FallsBackToDoorLockStatusVehicle()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.IsTrue(wh.DoorLocked(), "doorlockstatusvehicle 2 must be read as locked");

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_charging.json"));
            Assert.IsFalse(wh.DoorLocked(), "doorlockstatusvehicle 0 must clear the lock state");
        }

        // Fast charging (chargingactive 1, chargingstatus 6) must be detected as charging.
        [TestMethod]
        public void Mercedes_ChargingSnapshot_IsCharging()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_charging.json"));

            Assert.IsTrue(wh.ChargingState(), "chargingactive 1 / chargingstatus 6 must be charging");
            Assert.AreEqual(55, c.CurrentJSON.current_battery_level, "electric.soc = 55");
            Assert.AreEqual(4.5, c.CurrentJSON.current_outside_temperature, 1, "outsideTemperature = 4.5 C");
            Assert.IsTrue(c.CurrentJSON.current_is_preconditioning, "precond.precondActive = true");
        }

        // Ignition On (ignitionstate 4) means driving even for a single fresh snapshot.
        [TestMethod]
        public void Mercedes_IgnitionOn_IsDriving()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_driving.json"));

            Assert.IsTrue(wh.DrivingState(), "ignitionstate 4 (On) must be driving");
            Assert.IsFalse(wh.ChargingState(), "chargingstatus 3 (unplugged) must not be charging");
        }

        // Movement must also be detected from odometer / position deltas alone (the parked
        // snapshot is the baseline, the driving snapshot moves ~15 km in 15 min).
        [TestMethod]
        public void Mercedes_OdometerAndPositionDelta_MarksMovement()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.IsFalse(wh.DrivingState(), "the parked baseline snapshot must not be driving");

            MercedesCar c2 = NewMercedesCar();
            MercedesWebHelper wh2 = (MercedesWebHelper)c2.webhelper;
            wh2.databaseCalls = false;
            wh2.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            wh2.ParseMercedesData(LoadJson("Mercedes_EQV300_driving.json"));

            Assert.IsTrue(wh2.DrivingState(), "odometer +15 km / moved position must be driving");
            Assert.IsTrue(wh.CurrentSpeedKmh() == 0, "the parked-only car must not report speed");
        }

        // Mercedes reports no charged-energy signal, so the session total is integrated from
        // the charging power and must reset when charging ends (like the Tesla session counter).
        [TestMethod]
        public void Mercedes_ChargingPower_IntegratesToSessionEnergy()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            DateTime t0 = new DateTime(2026, 12, 20, 1, 30, 0, DateTimeKind.Utc);
            wh.UpdateSessionEnergy(true, 4.0, t0);
            Assert.AreEqual(0, wh.SessionEnergyKwh(), 3, "the first sample only sets the baseline");

            wh.UpdateSessionEnergy(true, 4.0, t0.AddMinutes(5));
            wh.UpdateSessionEnergy(true, 9.0, t0.AddMinutes(10));
            Assert.AreEqual(1.083, wh.SessionEnergyKwh(), 3, "5 min at 4 kW plus 5 min at 9 kW");

            // a gap longer than 2 h (daemon or program restart) must not add invented energy
            wh.UpdateSessionEnergy(true, 4.0, t0.AddHours(3));
            Assert.AreEqual(1.083, wh.SessionEnergyKwh(), 3, "the 2 h cap skips the gap");

            wh.UpdateSessionEnergy(false, 0.0, t0.AddHours(3).AddMinutes(5));
            Assert.AreEqual(0, wh.SessionEnergyKwh(), 3, "unplugging resets the session total");
        }

        // The finished charging sessions the Mercedes backend lists for the account carry the
        // real energy per session; the parser must keep them for the charging state correction.
        [TestMethod]
        public void Mercedes_ChargingSessions_AreParsedWithEnergy()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            string json = "{\"vin\":\"W1V44780131300001\",\"meta\":{},\"signals\":{},"
                + "\"charging_sessions\":["
                + "{\"start\":\"2026-12-19T20:30:00+01:00\",\"stop\":\"2026-12-20T05:00:00+01:00\","
                + "\"energy_kwh\":10.4,\"cost\":3.12,\"currency\":\"EUR\",\"type\":\"PRIVATE_HOME\"},"
                + "{\"start\":\"2026-12-18T11:00:00+01:00\",\"stop\":\"2026-12-18T11:40:00+01:00\","
                + "\"energy_kwh\":25.1,\"cost\":null,\"currency\":null,\"type\":\"PUBLIC\"}"
                + "]}";

            wh.ParseMercedesData(json);

            var sessions = wh.ChargingSessionsFor(new DateTime(2026, 12, 20, 5, 0, 0, DateTimeKind.Utc));
            Assert.AreEqual(1, sessions.Count, "only the session that ended at 05:00 matches");
            Assert.AreEqual(10.4, sessions[0].EnergyKwh, 3);

            var all = wh.ChargingSessionsFor(new DateTime(2026, 12, 18, 11, 40, 0, DateTimeKind.Utc));
            Assert.AreEqual(1, all.Count, "the public session matches its own end time");
            Assert.AreEqual(25.1, all[0].EnergyKwh, 3);
        }

        // Mercedes has no gear signal, but Car.HandleState_OnlineAsync opens a trip only for
        // the shift states R, N and D - so the shift state has to be synthesized.
        [TestMethod]
        public void Mercedes_ShiftState_IsSynthesizedForTripDetection()
        {
            MercedesCar parked = NewMercedesCar();
            MercedesWebHelper parkedHelper = (MercedesWebHelper)parked.webhelper;
            parkedHelper.databaseCalls = false;
            parkedHelper.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));

            Assert.AreEqual("P", parkedHelper.ShiftState(),
                "parking brake engaged, ignition off and no movement must be P");

            MercedesCar driving = NewMercedesCar();
            MercedesWebHelper drivingHelper = (MercedesWebHelper)driving.webhelper;
            drivingHelper.databaseCalls = false;
            drivingHelper.ParseMercedesData(LoadJson("Mercedes_EQV300_driving.json"));

            Assert.AreEqual("D", drivingHelper.ShiftState(),
                "ignitionstate 4 with a released parking brake must be D");

            // The exact gate of Car.HandleState_OnlineAsync: without it no drive is recorded.
            string lastShiftState = drivingHelper.GetLastShiftState();
            Assert.IsTrue(drivingHelper.DrivingState()
                && (lastShiftState.Equals("R", StringComparison.Ordinal)
                    || lastShiftState.Equals("N", StringComparison.Ordinal)
                    || lastShiftState.Equals("D", StringComparison.Ordinal)),
                "driving plus R/N/D is the condition that opens a drivestate");
        }

        // Odometer and position move although the parking brake still reports engaged
        // (pushed car or an outdated signal): only N, never D.
        [TestMethod]
        public void Mercedes_MovementWithParkingBrake_IsNeutral()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.AreEqual("P", wh.ShiftState(), "the parked baseline must be P");

            string movingWithBrake = "{\"vin\":\"W1V44780131300001\",\"meta\":{},\"signals\":{"
                + "\"odometer.odo\":{\"value\":\"28297\",\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797522310\"},"
                + "\"odometer.ignitionstate\":{\"value\":4,\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797522332\"},"
                + "\"binarysensors.parkbrakestatus\":{\"value\":1,\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797522332\"},"
                + "\"location.positionLat\":{\"value\":50.660014,\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797522332\"},"
                + "\"location.positionLong\":{\"value\":7.317014,\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797522332\"}"
                + "}}";

            wh.ParseMercedesData(movingWithBrake);

            Assert.IsTrue(wh.DrivingState(), "the odometer delta must be driving");
            Assert.AreEqual("N", wh.ShiftState(), "movement with an engaged parking brake must be N");
        }

        // Signals whose retrievalstatus is an error code (e.g. 4) must be ignored completely,
        // even when they carry a value.
        [TestMethod]
        public void Mercedes_InvalidRetrievalStatus_IsSkipped()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            string snippet = "{\"vin\":\"W1V44780131300001\",\"meta\":{},\"signals\":{" +
                "\"electric.soc\":{\"value\":\"77\",\"retrievalstatus\":4,\"timestamp\":\"1797600000\"}," +
                "\"electric.rangeelectric\":{\"value\":\"120\",\"retrievalstatus\":\"VALID\",\"timestamp\":\"1797600000\"}" +
                "}}";

            wh.ParseMercedesData(snippet);

            Assert.AreEqual(0, c.CurrentJSON.current_battery_level,
                "soc with retrievalstatus 4 must be ignored even though it has a value");
            Assert.AreEqual(120, c.CurrentJSON.current_ideal_battery_range_km,
                "the VALID rangeelectric signal must still be processed");
        }

        // The ideal range must be derived from soc x maxrange, not from the jumping
        // electric.rangeelectric: the shared trip view computes the drive consumption from the
        // range delta, and Mercedes recomputes rangeelectric in steps (111 -> 122 km within one
        // drive) which would make the consumption negative.
        [TestMethod]
        public void Mercedes_IdealRange_IsDerivedFromSocAndMaxrange()
        {
            MercedesCar c = NewMercedesCar();
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.AreEqual(131, c.CurrentJSON.current_ideal_battery_range_km,
                "soc 41 % x maxrange 320 km = 131 km (rangeelectric 154 must not be used)");

            // A jumpy rangeelectric on the same car with a lower soc must not raise the range:
            // parked 41 % / 154 km then driving 38 % / 139 km -> 41 x 3.2 = 131 then 38 x 3.2 = 122.
            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_driving.json"));
            Assert.AreEqual(122, c.CurrentJSON.current_ideal_battery_range_km,
                "soc 38 % x maxrange 320 km = 122 km, monotonically below the parked value");
        }

        // VIN pre-filter: Mercedes WMIs only - BMW / VW / Tesla must not match, and the decoder
        // must not run the Tesla position decoder on a Mercedes VIN.
        [TestMethod]
        public void Mercedes_VinDecoder_RecognizesMercedesWmis()
        {
            foreach (string vin in new[] { "W1V44780131300001", "W1K0160231A123456", "WDB21003212123456", "WME00053013123456" })
                Assert.IsTrue(Tools.IsMercedesVin(vin), vin + " must be recognized as Mercedes");

            foreach (string vin in new[] { "WBA3A50574K123456", "WVWZZZ1KZW1234567", "5YJ3E1EA7KF123456" })
                Assert.IsFalse(Tools.IsMercedesVin(vin), vin + " must not be recognized as Mercedes");

            string result = Tools.VINDecoder("W1V44780131300001", out int year, out string carType,
                out bool awd, out bool mic, out string battery, out string motor, out bool mig)?.ToString() ?? carType;

            Assert.AreEqual("Mercedes", carType, "Mercedes VINs must not be decoded by the Tesla decoder");
            Assert.AreEqual(0, year, "a Mercedes VIN carries no Tesla model year");
        }

        // The license plate from meta becomes the vehicle display name, but only while the
        // wizard's "Car <id>" placeholder is still in place - a custom name is never touched.
        [TestMethod]
        public void Mercedes_LicensePlate_BecomesDisplayName()
        {
            MercedesCar c = NewMercedesCar("Car 1");
            MercedesWebHelper wh = (MercedesWebHelper)c.webhelper;
            wh.databaseCalls = false;

            wh.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.AreEqual("SF-XX 123E", c.DisplayName, "placeholder must be replaced by the license plate");

            MercedesCar c2 = NewMercedesCar("Betty");
            MercedesWebHelper wh2 = (MercedesWebHelper)c2.webhelper;
            wh2.databaseCalls = false;
            wh2.ParseMercedesData(LoadJson("Mercedes_EQV300_parked.json"));
            Assert.AreEqual("Betty", c2.DisplayName, "a custom name must not be overwritten");
        }

        private static MercedesCar NewMercedesCar(string displayName = "EQV")
        {
            // CarInDB 0 keeps the car out of Allcars / the polling loop and avoids DB access.
            return new MercedesCar(0, "mercedes@example.com", "secret", 0, "MERCEDES", DateTime.Now,
                "", "MERCEDES", "", "", displayName, "W1V44780131300001", "", null, false);
        }

        private static string LoadJson(string filename)
        {
            // Same relative lookup the other parser tests use (working dir is the test output dir).
            string path = "../../testdata/" + filename;
            if (!File.Exists(path))
                path = "../" + path;

            return File.ReadAllText(path);
        }
    }
}
