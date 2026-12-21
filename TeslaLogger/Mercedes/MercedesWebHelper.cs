using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TeslaLogger;

namespace TeslaLoggerNET8.Mercedes
{
    /// <summary>
    /// WebHelper for Mercedes-Benz vehicles. It does not talk to Mercedes directly:
    /// the mbapi2020 standalone daemon (MercedesDaemon) keeps the Mercedes websocket
    /// connection and writes one JSON file per VIN. This class ensures the daemon
    /// runs, reads that file and maps the Mercedes signals onto the TeslaLogger
    /// car state / database - the same job LucidWebHelper does for Lucid.
    /// </summary>
    internal class MercedesWebHelper : WebHelper
    {
        // Parsed signal state
        private double battery_level;
        private double ideal_battery_range;      // km - derived from soc x maxrange (see ParseMercedesData)
        private double range_electric_km = -1;   // electric.rangeelectric - diagnostic only, it jumps
        private double max_range_km;             // electric.maxrange - 100 % range, temperature corrected

        // Mercedes on-board computer trip values (kWh/100 km and km "since start"). They are
        // recorded in the drive archive only; using them for the real per-trip consumption
        // needs a rework of the shared trip view / Grafana (affects all brands) - later.
        private double consumption_start_kwh100 = -1;    // electric.electricconsumptionstart
        private double distance_electrical_start_km = -1; // electric.distanceElectricalStart
        private double odometer_km;
        private double charging_power_kw;

        // Estimated charged energy: Mercedes reports no added-energy signal, so the charging
        // power is integrated over the session (the same session-total per charging row the
        // Tesla API provides; chargingstate.charge_energy_added is derived from it unchanged).
        private double session_energy_kwh;
        private DateTime lastEnergySampleUtc = DateTime.MinValue;

        // Finished charging sessions from the Mercedes backend account list (the app's charging
        // history): real kWh per session, listed a while after the session has ended. They
        // correct the integrated estimate above (see ApplyBackendSessionEnergy).
        private DateTime backendSessionsParsedUtc = DateTime.MinValue;
        private readonly System.Collections.Generic.List<MercedesChargingSession> backend_sessions
            = new System.Collections.Generic.List<MercedesChargingSession>();

        /// <summary>One finished charging session of the Mercedes backend list.</summary>
        internal class MercedesChargingSession
        {
            public DateTime StartUtc;
            public DateTime StopUtc;
            public double EnergyKwh;
            public string SessionType;
        }
        private bool charging_active;            // electric.chargingactive
        private bool charging_status_active;     // electric.chargingstatus charging/slow/fast
        private bool hvac_preconditioning;
        private bool isDoorLocked;
        private int ignitionstate = -1;          // 0 locked, 1 off, 2 accessory, 4 on, 5 start
        private double outside_temperature = double.NaN;
        private double latitude;
        private double longitude;

        // TPMS
        private double tire_front_left_bar;
        private double tire_front_right_bar;
        private double tire_rear_left_bar;
        private double tire_rear_right_bar;
        private long tire_pressure_last_ts;

        // Movement detection (Mercedes sends no speed signal)
        private double lastOdoKm;
        private long lastOdoTs;
        private double lastPosLat;
        private double lastPosLon;
        private long lastPosTs;
        private DateTime lastMovementUtc = DateTime.MinValue;
        private double speedKmh;
        private DateTime lastDebugJsonUtc = DateTime.MinValue;

        // No gear/speed signal on Mercedes: parking brake and engine state are the only
        // hints for "gear selected" (see UpdateShiftState).
        private int parkbrake = -1;                // binarysensors.parkbrakestatus
        private int engine_state = -1;             // binarysensors.engineState
        private string shiftstate = string.Empty;  // synthesized D / N / P

        // Drive / charge archives: raw daemon JSON plus one compact trace line per poll
        private const int ArchiveMaxFiles = 40;
        private DateTime driveArchiveStartedUtc = DateTime.MinValue;
        private string driveArchiveTraceFile = string.Empty;
        private DateTime chargeArchiveStartedUtc = DateTime.MinValue;
        private string chargeArchiveTraceFile = string.Empty;
        private int charging_status_code = -1;      // raw electric.chargingstatus value
        private string lastRawJson = string.Empty;

        private DateTime lastNewData = DateTime.MinValue;
        private DateTime lastTireTs = DateTime.MinValue;

        // When false the parser only updates in-memory state and skips every database side
        // effect. Used by the unit tests that replay recorded Mercedes JSON files.
        internal bool databaseCalls = true;

        internal MercedesWebHelper(MercedesCar car) : base(car)
        {
            car.CurrentJSON.current_car_version = car.CarInDB > 0 ? car.DbHelper.GetLastCarVersion() : "";

            byte[] tempTasker = Encoding.UTF8.GetBytes(car.Vin + car.TeslaName);

            car.TaskerHash = string.Empty;
            using (DamienG.Security.Cryptography.Crc32 crc32 = new DamienG.Security.Cryptography.Crc32())
            {
                foreach (byte b in crc32.ComputeHash(tempTasker))
                {
                    car.TaskerHash += b.ToString("x2").ToLower();
                }
            }
        }

        public override bool RestoreToken()
        {
            return true;
        }

        public override string GetVehicles()
        {
            return "";
        }

        public override async Task<string> IsOnlineAsync(bool returnOnUnauthorized = false)
        {
            GetNewData();

            TimeSpan ts = DateTime.Now - lastUpdateEfficiency;

            if (ts.TotalMinutes > 240)
            {
                UpdateEfficiency();
                lastUpdateEfficiency = DateTime.Now;
            }

            // The daemon does the heavy lifting; from TeslaLogger's point of view the
            // car is always reachable (reading the JSON file never fails on the API).
            return "online";
        }

        public override async Task<bool> IsDrivingAsync(bool justinsertdb = false)
        {
            GetNewData();

            // No speed/gear signal: movement is detected from odometer and position deltas
            // plus the ignition state (4 = On, 5 = Start).
            bool isDriving = (DateTime.UtcNow - lastMovementUtc).TotalSeconds < 240
                || ignitionstate == 4 || ignitionstate == 5;

            if (justinsertdb || isDriving)
            {
                var ts = Tools.ToUnixTime(DateTime.UtcNow) * 1000;
                await SendDataToAbetterrouteplannerAsync(ts, battery_level, speedKmh, false, 0, latitude, longitude);

                // Mercedes reports no power-tap value, so power stays null.
                int id = await car.DbHelper.InsertPosAsync(ts.ToString(), latitude, longitude, (int)Math.Round(speedKmh), null, car.CurrentJSON.current_odometer, ideal_battery_range, ideal_battery_range, battery_level, car.CurrentJSON.current_inside_temperature, car.CurrentJSON.current_outside_temperature, elevation);
                car.Log("Insert Pos " + id);
            }

            if (isDriving)
            {
                ArchiveDriveJson();
                lastIsDriveTimestamp = DateTime.Now;
            }
            else
                CloseDriveJsonArchive();

            return isDriving;
        }

        public override async Task<bool> IsChargingAsync(bool justCheck = false, bool noMemcache = false)
        {
            GetNewData();

            var charging = charging_active || charging_status_active;
            var nowUtc = DateTime.UtcNow;
            var ts = Tools.ToUnixTime(nowUtc) * 1000;

            UpdateSessionEnergy(charging, charging_power_kw, nowUtc);

            ApplyBackendSessionEnergy();

            if (charging)
                ArchiveChargingJson();
            else
                CloseChargingJsonArchive();

            string chargerPower = ((int)Math.Round(charging_power_kw)).ToString();
            string batteryLevel = ((int)Math.Round(battery_level)).ToString();
            string chargeEnergyAdded = Math.Round(session_energy_kwh, 1).ToString(Tools.ciEnUS);

            if (!justCheck || charging)
            {
                bool forceInsert = justCheck && charging; //force insert first charging point

                car.Log("Insert Charging " + batteryLevel);
                _ = SendDataToAbetterrouteplannerAsync(ts, car.CurrentJSON.current_battery_level, 0, true, charging_power_kw, car.CurrentJSON.GetLatitude(), car.CurrentJSON.GetLongitude());

                // charge_energy_added is the session total estimated from the charging power
                // (see UpdateSessionEnergy) and corrected from the backend session list
                // (see ApplyBackendSessionEnergy) - Mercedes has no added-energy signal.
                car.DbHelper.InsertCharging(ts.ToString(), batteryLevel, chargeEnergyAdded, chargerPower, (double)Tools.KmToMl(ideal_battery_range, 1), (double)Tools.KmToMl(ideal_battery_range, 1), "0", "0", "0", car.CurrentJSON.current_outside_temperature, forceInsert, "0", "0");
            }

            return charging;
        }

        /// <summary>
        /// Integrates the charging power into a per-session kWh total, reset when charging
        /// ends - mirroring the session counter the Tesla API reports. The 2 h interval cap
        /// ignores gaps from daemon or program restarts instead of inventing energy for them.
        /// </summary>
        internal void UpdateSessionEnergy(bool charging, double powerKw, DateTime nowUtc)
        {
            if (!charging)
            {
                session_energy_kwh = 0;
                lastEnergySampleUtc = DateTime.MinValue;
                return;
            }

            if (lastEnergySampleUtc != DateTime.MinValue)
            {
                double dtHours = (nowUtc - lastEnergySampleUtc).TotalHours;
                if (dtHours > 0 && dtHours < 2 && powerKw > 0)
                    session_energy_kwh += powerKw * dtHours;
            }
            lastEnergySampleUtc = nowUtc;
        }

        internal double SessionEnergyKwh()
        {
            return session_energy_kwh;
        }

        /// <summary>
        /// Replaces the integrated estimate by the metered energy of a finished session from
        /// the Mercedes backend account list (the app's charging history). The backend lists
        /// a session some time after it ended (the list is read hourly), so the correction
        /// lands while the session is still open - the charging rows keep the cumulative
        /// session-total semantics and the chargingstate total is recalculated afterwards
        /// (UpdateChargeEnergyAdded picks the maximum row of the session).
        /// </summary>
        internal void ApplyBackendSessionEnergy()
        {
            if (backend_sessions.Count == 0 || !charging_active && !charging_status_active)
                return;

            foreach (MercedesChargingSession session in Enumerable.Reverse(backend_sessions))
            {
                // a session started at most 1 h before the running charging state opened
                if ((DateTime.UtcNow - session.StopUtc) > TimeSpan.FromHours(36))
                    break;

                if ((session.StartUtc - DateTime.UtcNow).TotalHours > 1)
                    continue;

                if (Math.Abs(session_energy_kwh - session.EnergyKwh) > 0.05)
                    session_energy_kwh = session.EnergyKwh;
                return;
            }
        }

        /// <summary>
        /// Replaces the stored finished charging sessions when the JSON document carries a
        /// charging_sessions section (the daemon fetches the list hourly). The comparison
        /// timestamp of a session can shift when a newer session is found late, the energy
        /// never does - so the newest session is compared 1 h around its stop time.
        /// </summary>
        private void ParseChargingSessions(JArray sessions)
        {
            if (sessions == null)
                return;

            // The file only changes when the list was re-read (at most hourly); re-parse at
            // most every 10 min then.
            if ((DateTime.UtcNow - backendSessionsParsedUtc).TotalMinutes < 10)
                return;
            backendSessionsParsedUtc = DateTime.UtcNow;

            var parsed = new System.Collections.Generic.List<MercedesChargingSession>();
            foreach (JToken token in sessions)
            {
                JToken energy = token["energy_kwh"];
                DateTime start = ParseBackendTime(token["start"]);
                DateTime stop = ParseBackendTime(token["stop"]);
                if (energy == null || start == DateTime.MinValue || stop == DateTime.MinValue)
                    continue;

                parsed.Add(new MercedesChargingSession
                {
                    StartUtc = start,
                    StopUtc = stop,
                    EnergyKwh = energy.Value<double>(),
                    SessionType = token["type"]?.Value<string>() ?? string.Empty,
                });
            }

            if (parsed.Count == 0)
                return;

            MercedesChargingSession newest = parsed[parsed.Count - 1];
            if (backend_sessions.Count > 0)
            {
                MercedesChargingSession stored = backend_sessions[backend_sessions.Count - 1];
                bool sameNewest = Math.Abs(stored.EnergyKwh - newest.EnergyKwh) < 0.001
                    && (stored.StopUtc - newest.StopUtc).Duration() < TimeSpan.FromHours(1);
                if (sameNewest && parsed.Count == backend_sessions.Count)
                    return;
            }

            backend_sessions.Clear();
            backend_sessions.AddRange(parsed);
            car.Log($"Mercedes: {parsed.Count} backend charging sessions loaded, "
                + $"last {newest.StopUtc:yyyy-MM-dd HH:mm} UTC "
                + $"{newest.EnergyKwh.ToString("0.0", Tools.ciEnUS)} kWh");
        }

        /// <summary>Backend timestamps are ISO 8601 with offset; stored as UTC.</summary>
        private static DateTime ParseBackendTime(JToken token)
        {
            if (token == null)
                return DateTime.MinValue;
            if (DateTimeOffset.TryParse(token.Value<string>(), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out DateTimeOffset dto))
                return dto.UtcDateTime;
            return DateTime.MinValue;
        }

        public override async Task<double> GetOdometerAsync()
        {
            GetNewData();

            return car.CurrentJSON.current_odometer;
        }

        /// <summary>
        /// Current charging/driving state derived by the parser - split out for unit tests.
        /// </summary>
        internal bool ChargingState()
        {
            return charging_active || charging_status_active;
        }

        internal bool DrivingState()
        {
            return (DateTime.UtcNow - lastMovementUtc).TotalSeconds < 240 || ignitionstate == 4 || ignitionstate == 5;
        }

        internal bool DoorLocked()
        {
            return isDoorLocked;
        }

        internal double CurrentSpeedKmh()
        {
            return speedKmh;
        }

        internal double[] LastTirePressuresBar()
        {
            return new double[] { tire_front_left_bar, tire_front_right_bar, tire_rear_left_bar, tire_rear_right_bar };
        }

        private void GetNewData()
        {
            var ts = DateTime.UtcNow - lastNewData;
            if (ts.TotalSeconds < 5)
                return;

            MercedesDaemon.EnsureRunning(car.TeslaName, car.TeslaPasswort, car.FleetApiAddress, car);

            string path = MercedesDaemon.JsonFilePath(car.TeslaName, car.FleetApiAddress, car.Vin);

            string lastData;
            try
            {
                lastData = File.ReadAllText(path);
            }
            catch (FileNotFoundException)
            {
                lastNewData = DateTime.UtcNow.AddMinutes(1);
                car.Log("Mercedes data file not created yet: " + path);
                return;
            }
            catch (IOException)
            {
                // The daemon writes to a .tmp file and renames - a pure race, retry next round.
                lastNewData = DateTime.UtcNow.AddSeconds(2);
                return;
            }

            lastNewData = DateTime.UtcNow;

            ParseMercedesData(lastData);
        }

        /// <summary>
        /// Parses one &lt;VIN&gt;.json document written by the mbapi2020 standalone daemon
        /// and updates the car state. Extracted from GetNewData so it can be unit tested
        /// against recorded files (testdata/Mercedes_*.json) without daemon or DB.
        /// </summary>
        internal void ParseMercedesData(string json)
        {
            lastRawJson = json;

            JObject doc;
            try
            {
                doc = JObject.Parse(json);
            }
            catch (Exception ex)
            {
                car.Log("Mercedes: cannot parse JSON: " + ex.Message);
                return;
            }

            var signals = doc["signals"] as JObject;
            if (signals == null)
            {
                car.Log("Mercedes: JSON has no signals section");
                return;
            }

            var meta = doc["meta"] as JObject;

            // ---- meta: model name and software version come from the CAI master data ----
            string modelDescription = MetaString(meta, "model_description");
            if (string.IsNullOrEmpty(modelDescription))
                modelDescription = MetaString(meta, "baumuster_description");
            if (string.IsNullOrEmpty(modelDescription))
                modelDescription = MetaString(meta, "model");

            if (!string.IsNullOrEmpty(modelDescription) && car.ModelName != "Mercedes " + modelDescription)
            {
                car.ModelName = "Mercedes " + modelDescription;
                if (databaseCalls)
                {
                    car.WriteSettings();
                    car.webhelper.TaskerWakeupfile(true);
                }
            }

            string softwareVersion = MetaString(meta, "software_version");
            if (!string.IsNullOrEmpty(softwareVersion))
                handleCarVersion(softwareVersion);

            // The license plate is the most natural vehicle name for a Mercedes.
            // Only replace the wizard's "Car <id>" placeholder, never a custom name.
            string licenseplate = MetaString(meta, "licenseplate");
            if (!string.IsNullOrEmpty(licenseplate)
                && (string.IsNullOrEmpty(car.DisplayName) || car.DisplayName.StartsWith("Car ", StringComparison.Ordinal)))
            {
                car.DisplayName = licenseplate;
                if (databaseCalls)
                    car.WriteSettings();
            }

            // ---- odometer / movement ----
            var odoSig = signals["odometer.odo"];
            if (IsValid(odoSig))
            {
                double? odo = AsDouble(odoSig);
                long? ts = AsTimestamp(odoSig);

                if (odo.HasValue)
                {
                    car.CurrentJSON.current_odometer = odo.Value;

                    if (lastOdoKm > 0 && odo.Value > lastOdoKm)
                    {
                        double deltaKm = odo.Value - lastOdoKm;
                        double dtSec = ts.HasValue && lastOdoTs > 0 ? ts.Value - lastOdoTs : 0;
                        double odoSpeed = dtSec > 0 ? Math.Min(deltaKm * 3600.0 / dtSec, 220) : speedKmh;
                        MarkMovement(odoSpeed);
                    }

                    if (!ts.HasValue || lastOdoTs <= ts.Value)
                    {
                        lastOdoKm = odo.Value;
                        lastOdoTs = ts.HasValue ? ts.Value : lastOdoTs;
                    }
                    odometer_km = odo.Value;
                }
            }

            var latSig = signals["location.positionLat"];
            var lonSig = signals["location.positionLong"];
            if (IsValid(latSig) && IsValid(lonSig))
            {
                // Mercedes sends the numbers as double or as comma-decimal strings.
                double? lat = AsDouble(latSig);
                double? lon = AsDouble(lonSig);
                long? ts = AsTimestamp(latSig);

                if (lat.HasValue && lon.HasValue && lat.Value != 0 && lon.Value != 0)
                {
                    car.CurrentJSON.SetLatitude(lat.Value);
                    car.CurrentJSON.SetLongitude(lon.Value);
                    latitude = lat.Value;
                    longitude = lon.Value;

                    var headingSig = signals["location.positionHeading"];
                    if (IsValid(headingSig))
                    {
                        double? heading = AsDouble(headingSig);
                        if (heading.HasValue)
                            car.CurrentJSON.heading = (int)Math.Round(heading.Value);
                    }

                    if (ts.HasValue && lastPosTs > 0 && lastPosTs < ts.Value)
                    {
                        double dtSec = ts.Value - lastPosTs;
                        double distKm = HaversineKm(lastPosLat, lastPosLon, lat.Value, lon.Value);
                        if (distKm > 0.05 && dtSec > 5 && dtSec < 3600)
                            MarkMovement(Math.Min(distKm * 3600.0 / dtSec, 220));
                    }

                    if (ts.HasValue)
                    {
                        lastPosTs = ts.Value;
                        lastPosLat = lat.Value;
                        lastPosLon = lon.Value;
                    }
                }
            }

            var ignitionSig = signals["odometer.ignitionstate"];
            if (IsValid(ignitionSig))
            {
                int? state = AsInt(ignitionSig);
                if (state.HasValue && state.Value != ignitionstate)
                {
                    car.Log("Mercedes Ignition State: " + state.Value);
                    ignitionstate = state.Value;
                }
            }

            // ---- parking brake / engine state ----
            // Used to synthesize a shift state (see UpdateShiftState): the EQV reports
            // neither a gear position nor a speed value.
            var parkBrakeSig = signals["binarysensors.parkbrakestatus"];
            if (IsValid(parkBrakeSig))
            {
                int? parked = AsInt(parkBrakeSig);
                if (parked.HasValue)
                    parkbrake = parked.Value;
            }

            var engineStateSig = signals["binarysensors.engineState"];
            if (IsValid(engineStateSig))
            {
                int? engine = AsInt(engineStateSig);
                if (engine.HasValue)
                    engine_state = engine.Value;
            }

            UpdateShiftState();

            // ---- battery / range / charging ----
            var socSig = signals["electric.soc"];
            if (IsValid(socSig))
            {
                double? soc = AsDouble(socSig);
                if (soc.HasValue)
                {
                    battery_level = soc.Value;
                    car.CurrentJSON.current_battery_level = Math.Round(battery_level, 1);
                    car.teslaAPIState.AddValue("battery_level", "int", (int)Math.Round(battery_level, 1), Tools.ToUnixTime(DateTime.UtcNow), "charge_state");
                }
            }

            // ---- range / consumption signals ----
            // electric.rangeelectric is the *dynamic* range: Mercedes recomputes it in steps,
            // observed 111 -> 116 -> 113 -> 109 -> 103 -> 122 km for a 36 % -> 32 % SOC drive.
            // TeslaLogger computes the trip consumption as (StartRange - EndRange) * wh_tr in
            // the shared trip view (sqlschema.sql), so such a jump at the end of a drive makes
            // the consumption negative. It is therefore only kept for diagnostics here.
            var rangeSig = signals["electric.rangeelectric"];
            if (IsValid(rangeSig))
                range_electric_km = AsDouble(rangeSig) ?? -1;

            // electric.maxrange is the range at 100 % SOC, temperature and efficiency corrected
            // (308 km for the EQV 300 in December). It changes slowly, so soc x maxrange gives a
            // range curve that falls monotonically over a drive and yields a plausible consumption.
            var maxRangeSig = signals["electric.maxrange"];
            if (IsValid(maxRangeSig))
            {
                double? maxRange = AsDouble(maxRangeSig);
                if (maxRange.HasValue && maxRange.Value > 0 && maxRange.Value < 2000)
                    max_range_km = maxRange.Value;
            }

            if (battery_level > 0 && max_range_km > 0)
                ideal_battery_range = Math.Round(battery_level / 100.0 * max_range_km);
            else if (range_electric_km >= 0)
                // First snapshot without soc / maxrange yet: fall back to the reported range.
                ideal_battery_range = Math.Round(range_electric_km);

            car.CurrentJSON.current_ideal_battery_range_km = ideal_battery_range;

            // On-board computer values - currently recorded in the drive archive only.
            // They report the real measured consumption (kWh/100 km) and distance (km) of the
            // current "since start" trip and would be the better source for the per-drive
            // consumption. Wiring them into the drivestate / trip view is a bigger change that
            // touches the shared view and the Grafana dashboards of every brand, so it is left
            // for a later step.
            var consumptionStartSig = signals["electric.electricconsumptionstart"];
            if (IsValid(consumptionStartSig))
            {
                double? consumption = AsDouble(consumptionStartSig);
                if (consumption.HasValue && consumption.Value >= 0)
                    consumption_start_kwh100 = consumption.Value;
            }

            var distanceElectricalSig = signals["electric.distanceElectricalStart"];
            if (IsValid(distanceElectricalSig))
            {
                double? distance = AsDouble(distanceElectricalSig);
                if (distance.HasValue && distance.Value >= 0)
                    distance_electrical_start_km = distance.Value;
            }

            var maxSocSig = signals["electric.maxSoc"];
            if (IsValid(maxSocSig))
            {
                double? maxSoc = AsDouble(maxSocSig);
                if (maxSoc.HasValue && maxSoc.Value > 0)
                    car.CurrentJSON.charge_limit_soc = (int)Math.Round(maxSoc.Value);
            }

            var chargingActiveSig = signals["electric.chargingactive"];
            if (IsValid(chargingActiveSig))
                charging_active = AsBool(chargingActiveSig) == true;

            // Legacy attribute: 0 charging, 5 slow charging, 6 fast charging (3 unplugged, 8 not charging)
            var chargingStatusSig = signals["electric.chargingstatus"];
            if (IsValid(chargingStatusSig))
            {
                int? status = AsInt(chargingStatusSig);
                charging_status_active = status == 0 || status == 5 || status == 6;
                charging_status_code = status ?? -1;
            }

            var chargingPowerSig = signals["electric.chargingPower"];
            if (IsValid(chargingPowerSig))
                charging_power_kw = AsDouble(chargingPowerSig) ?? 0;

            // ---- finished charging sessions of the account (backend history list) ----
            ParseChargingSessions(doc["charging_sessions"] as JArray);

            ApplyBackendSessionEnergy();

            // ---- climate ----
            var precondSig = signals["precond.precondActive"];
            if (IsValid(precondSig))
                hvac_preconditioning = AsBool(precondSig) == true;

            if (hvac_preconditioning != car.CurrentJSON.current_is_preconditioning)
            {
                car.CurrentJSON.current_is_preconditioning = hvac_preconditioning;
                car.Log("Preconditioning: " + hvac_preconditioning);
            }

            var outsideTempSig = signals["odometer.outsideTemperature"];
            if (IsValid(outsideTempSig))
            {
                double? temp = AsDouble(outsideTempSig);
                if (temp.HasValue && !double.IsNaN(temp.Value))
                {
                    outside_temperature = temp.Value;
                    car.CurrentJSON.current_outside_temperature = outside_temperature;
                }
            }

            // ---- doors ----
            // 0 unlocked, 1 locked (internally), 2 locked, 3 partly unlocked, 4 unknown
            // On some vehicles (e.g. the EQV) only doorlockstatusvehicle is VALID.
            var lockSig = signals["doors.doorLockStatusOverall"];
            if (!IsValid(lockSig))
                lockSig = signals["doors.doorlockstatusvehicle"];
            if (IsValid(lockSig))
            {
                int? state = AsInt(lockSig);
                if (state.HasValue && state.Value != 4)
                {
                    bool locked = state.Value == 1 || state.Value == 2;
                    if (isDoorLocked != locked)
                    {
                        isDoorLocked = locked;
                        car.teslaAPIState.AddValue("locked", "bool", isDoorLocked, Tools.ToUnixTime(DateTime.UtcNow), "vehicle_state");
                        car.Log($"Mercedes Lock: {isDoorLocked}");
                    }
                }
            }

            // ---- tires (kPa -> bar) ----
            var tireTsSig = signals["tires.lastTirepressureTimestamp"];
            long tireTs = AsTimestamp(tireTsSig) ?? 0;

            double? frontLeft = TireBar(signals["tires.tirepressureFrontLeft"]);
            double? frontRight = TireBar(signals["tires.tirepressureFrontRight"]);
            double? rearLeft = TireBar(signals["tires.tirepressureRearLeft"]);
            double? rearRight = TireBar(signals["tires.tirepressureRearRight"]);

            if (tireTs > 0 && tireTs != tire_pressure_last_ts
                && frontLeft.HasValue && frontRight.HasValue && rearLeft.HasValue && rearRight.HasValue)
            {
                tire_front_left_bar = frontLeft.Value;
                tire_front_right_bar = frontRight.Value;
                tire_rear_left_bar = rearLeft.Value;
                tire_rear_right_bar = rearRight.Value;
                tire_pressure_last_ts = tireTs;

                DateTime d = DateTimeOffset.FromUnixTimeSeconds(tireTs).LocalDateTime;
                if (databaseCalls && d > lastTireTs)
                {
                    lastTireTs = d;
                    _ = car.DbHelper.InsertTPMSAsync(1, tire_front_left_bar, d);
                    _ = car.DbHelper.InsertTPMSAsync(2, tire_front_right_bar, d);
                    _ = car.DbHelper.InsertTPMSAsync(3, tire_rear_left_bar, d);
                    _ = car.DbHelper.InsertTPMSAsync(4, tire_rear_right_bar, d);
                }
            }

            DebugJsonDump();

            car.CurrentJSON.CreateCurrentJSON();
        }

        private void MarkMovement(double speedKmhValue)
        {
            lastMovementUtc = DateTime.UtcNow;
            if (speedKmhValue > 0 && speedKmhValue < 220)
                speedKmh = speedKmhValue;
        }

        /// <summary>
        /// Debug helper: while the charging power is above 2 kW or the car is moving faster
        /// than 5 km/h, the raw daemon JSON is written once per minute into a debug folder
        /// next to the drive archive. Mercedes has no speed signal and the last speed value
        /// would stay stale after a drive, so "faster than 5 km/h" is derived from the
        /// movement timestamp (same 240 s window as DrivingState). Dumps older than 48 h
        /// are deleted to keep the folder bounded.
        /// </summary>
        private void DebugJsonDump()
        {
            if (!databaseCalls)
                return;

            bool fastMoving = speedKmh > 5 && (DateTime.UtcNow - lastMovementUtc).TotalSeconds < 240;
            if (charging_power_kw <= 2 && !fastMoving)
                return;

            if ((DateTime.UtcNow - lastDebugJsonUtc).TotalSeconds < 60)
                return;
            lastDebugJsonUtc = DateTime.UtcNow;

            try
            {
                string dir = Path.Combine(MercedesDaemon.DriveArchiveDir(car.TeslaName, car.FleetApiAddress, car.Vin), "debug");
                Directory.CreateDirectory(dir);

                string kind = charging_power_kw > 2 ? "charge" : "drive";
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Tools.ciEnUS);
                File.WriteAllText(Path.Combine(dir, $"{stamp}-{kind}.json"), lastRawJson);

                foreach (string file in Directory.GetFiles(dir))
                    if (File.GetLastWriteTime(file) < DateTime.Now.AddHours(-48))
                        File.Delete(file);
            }
            catch (Exception ex)
            {
                car.Log("Mercedes debug JSON dump failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Mercedes sends no gear/shift state, but Car.HandleState_OnlineAsync opens a trip
        /// only while the last shift state is R, N or D. Synthesize it from the parking
        /// brake and the movement / ignition state, otherwise no drive is ever detected.
        /// </summary>
        private void UpdateShiftState()
        {
            bool moving = (DateTime.UtcNow - lastMovementUtc).TotalSeconds < 240;
            bool ignitionOn = ignitionstate == 4 || ignitionstate == 5;

            string state;
            if (moving && parkbrake == 1)
                // Moving although the parking brake still reports engaged: pushed car or a
                // signal that was not updated - never claim a gear was selected.
                state = "N";
            else if ((moving || ignitionOn) && parkbrake != 1)
                state = "D";
            else if (!moving && !ignitionOn)
                state = "P";
            else
                state = string.Empty;

            if (state.Equals(shiftstate, StringComparison.Ordinal))
                return;

            shiftstate = state;

            // SetLastShiftState logs the change and runs the geofence special flags, so the
            // Mercedes car behaves like the Tesla and Lucid ones.
            SetLastShiftState(state);
        }

        internal string ShiftState()
        {
            return shiftstate;
        }

        /// <summary>
        /// The parsed backend sessions that ended at or before nowUtc and not more than
        /// 36 h before it - the window ApplyBackendSessionEnergy matches within. Accessor
        /// for the unit tests, the parser keeps the list in the order of the JSON array.
        /// </summary>
        internal System.Collections.Generic.List<MercedesChargingSession> ChargingSessionsFor(DateTime nowUtc)
        {
            var list = new System.Collections.Generic.List<MercedesChargingSession>();
            foreach (MercedesChargingSession session in backend_sessions)
                if (session.StopUtc <= nowUtc && (nowUtc - session.StopUtc) < TimeSpan.FromHours(36))
                    list.Add(session);
            return list;
        }

        /// <summary>
        /// While the car is driving, keep the raw daemon JSON of the first poll and one
        /// compact trace line per poll in the account's archive directory. Mercedes gives
        /// no gear or speed signal, so a drive can only be analysed afterwards from the
        /// signals that were recorded during it.
        /// </summary>
        private void ArchiveDriveJson()
        {
            if (!databaseCalls)
                return;

            try
            {
                string dir = MercedesDaemon.DriveArchiveDir(car.TeslaName, car.FleetApiAddress, car.Vin);

                if (driveArchiveStartedUtc == DateTime.MinValue)
                {
                    Directory.CreateDirectory(dir);

                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Tools.ciEnUS);
                    string startFile = Path.Combine(dir, stamp + "-drive-start.json");
                    File.WriteAllText(startFile, lastRawJson);

                    driveArchiveTraceFile = Path.Combine(dir, stamp + "-drive-trace.jsonl");
                    driveArchiveStartedUtc = DateTime.UtcNow;

                    car.Log("Mercedes drive JSON archive: " + startFile);
                    PruneArchive(dir);
                }

                var trace = new
                {
                    ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    lat = latitude,
                    lng = longitude,
                    odo = car.CurrentJSON.current_odometer,
                    speed_kmh = Math.Round(speedKmh, 1),
                    ignition = ignitionstate,
                    parkbrake,
                    engine = engine_state,
                    shift = shiftstate,
                    soc = Math.Round(battery_level, 1),
                    range = Math.Round(ideal_battery_range, 1),
                    range_electric = Math.Round(range_electric_km, 1),
                    maxrange = Math.Round(max_range_km, 1),
                    consumption_start_kwh100 = Math.Round(consumption_start_kwh100, 1),
                    distance_electrical_start_km = Math.Round(distance_electrical_start_km, 1),
                    charging = charging_active || charging_status_active
                };

                File.AppendAllText(driveArchiveTraceFile, JsonConvert.SerializeObject(trace) + "\n");
            }
            catch (Exception ex)
            {
                // the archive is a diagnostic aid, it must never stop the polling
                car.Log("Mercedes drive JSON archive failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Stores the last JSON of a drive and closes the trace file.
        /// </summary>
        private void CloseDriveJsonArchive()
        {
            if (!databaseCalls || driveArchiveStartedUtc == DateTime.MinValue)
                return;

            try
            {
                string dir = MercedesDaemon.DriveArchiveDir(car.TeslaName, car.FleetApiAddress, car.Vin);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Tools.ciEnUS);
                string endFile = Path.Combine(dir, stamp + "-drive-end.json");

                File.WriteAllText(endFile, lastRawJson);
                car.Log("Mercedes drive JSON archive: " + endFile);

                driveArchiveStartedUtc = DateTime.MinValue;
                driveArchiveTraceFile = string.Empty;

                PruneArchive(dir);
            }
            catch (Exception ex)
            {
                car.Log("Mercedes drive JSON archive failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Same as the drive archive, but for charging sessions: start/end JSON plus one
        /// trace line per poll. Needed to verify the estimated charge_energy_added -
        /// Mercedes reports neither the added energy nor the charge current.
        /// </summary>
        private void ArchiveChargingJson()
        {
            if (!databaseCalls)
                return;

            try
            {
                string dir = MercedesDaemon.DriveArchiveDir(car.TeslaName, car.FleetApiAddress, car.Vin);

                if (chargeArchiveStartedUtc == DateTime.MinValue)
                {
                    Directory.CreateDirectory(dir);

                    string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Tools.ciEnUS);
                    string startFile = Path.Combine(dir, stamp + "-charge-start.json");
                    File.WriteAllText(startFile, lastRawJson);

                    chargeArchiveTraceFile = Path.Combine(dir, stamp + "-charge-trace.jsonl");
                    chargeArchiveStartedUtc = DateTime.UtcNow;

                    car.Log("Mercedes charge JSON archive: " + startFile);
                    PruneArchive(dir);
                }

                var trace = new
                {
                    ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    soc = Math.Round(battery_level, 1),
                    max_soc = car.CurrentJSON.charge_limit_soc,
                    power_kw = Math.Round(charging_power_kw, 1),
                    session_kwh = Math.Round(session_energy_kwh, 2),
                    active = charging_active,
                    status = charging_status_code,
                    range = Math.Round(ideal_battery_range, 1),
                    maxrange = Math.Round(max_range_km, 1),
                    lat = latitude,
                    lng = longitude,
                    odo = car.CurrentJSON.current_odometer
                };

                File.AppendAllText(chargeArchiveTraceFile, JsonConvert.SerializeObject(trace) + "\n");
            }
            catch (Exception ex)
            {
                // the archive is a diagnostic aid, it must never stop the polling
                car.Log("Mercedes charge JSON archive failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Stores the last JSON of a charging session and closes the trace file.
        /// </summary>
        private void CloseChargingJsonArchive()
        {
            if (!databaseCalls || chargeArchiveStartedUtc == DateTime.MinValue)
                return;

            try
            {
                string dir = MercedesDaemon.DriveArchiveDir(car.TeslaName, car.FleetApiAddress, car.Vin);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", Tools.ciEnUS);
                string endFile = Path.Combine(dir, stamp + "-charge-end.json");

                File.WriteAllText(endFile, lastRawJson);
                car.Log("Mercedes charge JSON archive: " + endFile);

                chargeArchiveStartedUtc = DateTime.MinValue;
                chargeArchiveTraceFile = string.Empty;

                PruneArchive(dir);
            }
            catch (Exception ex)
            {
                car.Log("Mercedes charge JSON archive failed: " + ex.Message);
            }
        }

        /// <summary>Keeps the newest ArchiveMaxFiles files in the archive directory.</summary>
        private static void PruneArchive(string dir)
        {
            try
            {
                foreach (FileInfo file in new DirectoryInfo(dir).GetFiles()
                    .OrderByDescending(f => f.LastWriteTimeUtc).Skip(ArchiveMaxFiles))
                {
                    file.Delete();
                }
            }
            catch (Exception)
            {
                // pruning is optional
            }
        }

        private double? TireBar(JToken sig)
        {
            if (!IsValid(sig))
                return null;

            double? kpa = AsDouble(sig);
            if (!kpa.HasValue || kpa.Value <= 0)
                return null;

            // Mercedes reports kPa, TeslaLogger stores bar.
            return kpa.Value / 100.0;
        }

        private static string MetaString(JObject meta, string key)
        {
            var token = meta?[key];
            if (token == null || token.Type == JTokenType.Null)
                return "";

            return token.ToString().Trim();
        }

        private static bool IsValid(JToken sig)
        {
            // retrievalstatus is "VALID" for good signals, an error code (number) otherwise.
            return sig != null && sig["retrievalstatus"] != null
                && string.Equals(sig["retrievalstatus"].ToString(), "VALID", StringComparison.Ordinal);
        }

        private static double? AsDouble(JToken sig)
        {
            var v = sig?["value"];
            if (v == null || v.Type == JTokenType.Null)
                return null;

            if (v.Type == JTokenType.Boolean)
                return (bool)v ? 1 : 0;

            if (v.Type == JTokenType.Integer || v.Type == JTokenType.Float)
                return v.Value<double>();

            string s = v.ToString().Trim();
            if (string.IsNullOrEmpty(s))
                return null;

            // Mercedes raw values may use a decimal comma.
            s = s.Replace(",", ".");
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                return d;

            return null;
        }

        private static int? AsInt(JToken sig)
        {
            double? d = AsDouble(sig);
            if (!d.HasValue)
                return null;

            return (int)Math.Round(d.Value);
        }

        private static bool? AsBool(JToken sig)
        {
            var v = sig?["value"];
            if (v == null || v.Type == JTokenType.Null)
                return null;

            if (v.Type == JTokenType.Boolean)
                return (bool)v;

            double? d = AsDouble(sig);
            if (d.HasValue)
                return d.Value != 0;

            string s = v.ToString().Trim();
            if (bool.TryParse(s, out bool b))
                return b;

            return null;
        }

        private static long? AsTimestamp(JToken sig)
        {
            var v = sig?["timestamp"];
            if (v == null || v.Type == JTokenType.Null)
                return null;

            if (v.Type == JTokenType.Integer)
                return v.Value<long>();

            if (v.Type == JTokenType.Float)
                return (long)v.Value<double>();

            if (long.TryParse(v.ToString().Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ts))
                return ts;

            return null;
        }

        private static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
        {
            double dLat = (lat2 - lat1) * Math.PI / 180.0;
            double dLon = (lon2 - lon1) * Math.PI / 180.0;
            double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0)
                * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

            return 6371.0 * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        private void handleCarVersion(string value)
        {
            string car_version = value.Replace("\"", "") + " 0000";

            if (!String.IsNullOrEmpty(car_version))
            {
                if (car.CurrentJSON.current_car_version != car_version)
                {
                    car.Log("Car Version: " + car_version);
                    car.CurrentJSON.current_car_version = car_version;

                    if (databaseCalls)
                    {
                        car.DbHelper.SetCarVersion(car_version);

                        car.webhelper.TaskerWakeupfile(true);
                    }
                }
            }
        }

        /// <summary>
        /// One-shot call of standalone/listcars.py for the admin wizard: prints a JSON
        /// array [{"vin","licenseplate","model"}, ...] on stdout. Errors come back in
        /// <paramref name="error"/> as one line starting with "Error:".
        /// </summary>
        public static string PythonListCars(string username, string password, string region, out string error)
        {
            const int pythonTimeoutMs = 180000;

            error = string.Empty;

            try
            {
                string standaloneDir = MercedesDaemon.StandaloneDir();
                if (standaloneDir == null)
                {
                    error = "Error: mbapi2020 component not installed (/etc/mbapi2020/standalone is missing in this image)";
                    Logfile.Log("MercedesListCars " + error);
                    return string.Empty;
                }

                string accountKey = MercedesDaemon.AccountKey(username, region);
                // same data dir as the daemon - the wizard reuses its token cache
                string dataDir = Path.Combine(MercedesDaemon.AccountDir(accountKey), "data");
                Directory.CreateDirectory(dataDir);

                ProcessStartInfo processInfo = new ProcessStartInfo
                {
                    FileName = Tools.RunOnLinux() ? "python3.13" : "py",
                    Arguments = $"\"{Path.Combine(standaloneDir, "listcars.py")}\" --username \"{username}\" --password \"{password}\" --region \"{region}\" --data-dir \"{dataDir}\"",
                    WorkingDirectory = standaloneDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                using (Process process = Process.Start(processInfo))
                {
                    if (process != null)
                    {
                        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
                        Task<string> errorTask = process.StandardError.ReadToEndAsync();

                        if (!process.WaitForExit(pythonTimeoutMs))
                        {
                            try
                            {
                                process.Kill(true);
                            }
                            catch
                            {
                                // ignore
                            }

                            process.WaitForExit();

                            error = "Error: Python call timeout after " + pythonTimeoutMs + "ms";
                            Logfile.Log("MercedesListCars " + error);
                            return string.Empty;
                        }

                        process.WaitForExit();

                        string output = outputTask.GetAwaiter().GetResult();
                        string stderr = errorTask.GetAwaiter().GetResult();

                        if (process.ExitCode != 0 || string.IsNullOrEmpty(output))
                        {
                            // listcars.py reports the failure as one "Error: ..." stderr line;
                            // the rest of stderr is Python logging noise - keep it in the logfile only.
                            string reason = string.Empty;
                            if (!string.IsNullOrEmpty(stderr))
                            {
                                foreach (string line in stderr.Trim().Split('\n'))
                                {
                                    if (line.TrimStart().StartsWith("Error:", StringComparison.Ordinal))
                                        reason = line.Trim();
                                }
                                if (string.IsNullOrEmpty(reason))
                                    reason = stderr.Trim();
                            }

                            // Exactly one "Error: " prefix - the page only renders an alert for
                            // strings starting with "Error:", and listcars.py already prefixes
                            // its reason line, so "Error: Error: ..." must not appear.
                            if (string.IsNullOrEmpty(reason))
                                reason = "listcars.py exit code " + process.ExitCode;
                            error = reason.StartsWith("Error:", StringComparison.Ordinal) ? reason : "Error: " + reason;
                            Logfile.Log("MercedesListCars error: " + error);
                            return string.Empty;
                        }

                        if (!string.IsNullOrEmpty(stderr))
                            Logfile.Log("MercedesListCars: " + stderr.Trim());

                        return output;
                    }
                }
            }
            catch (Exception ex)
            {
                error = "Error: " + ex.Message;
                Logfile.Log("MercedesListCars error: " + ex);
            }

            return string.Empty;
        }

        internal override void CheckRefreshToken()
        {
        }

        public override string GetToken()
        {
            return "MERCEDES";
        }

        protected override void StartStream()
        {
        }
    }
}
