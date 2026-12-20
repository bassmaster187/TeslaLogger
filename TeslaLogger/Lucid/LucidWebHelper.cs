using MySql.Data.MySqlClient;
using Newtonsoft.Json.Linq;
using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TeslaLogger;

namespace TeslaLoggerNET8.Lucid
{
    internal class LucidWebHelper : WebHelper
    {
        string lastData = "";
        private string charge_state;
        private double charge_energy_added;
        private double charger_power;
        private DateTime lastNewData;
        private double battery_level;
        private double ideal_battery_range;
        private int session_minutes_remaining;
        private string power;
        private double speed;
        private string gear_position;
        private double latitude;
        private double longitude;
        private long last_updated_ms;
        private double kwhr;
        private double PowerkW;
        private double front_left_tire_pressure_bar;
        private double rear_left_tire_pressure_bar;
        private double front_right_tire_pressure_bar;
        private double rear_right_tire_pressure_bar;
        private long tire_pressure_last_updated;
        private double max_cell_temp;
        private double min_cell_temp;
        private double max_cell_temp_db;
        private double min_cell_temp_db;
        private bool isDoorLocked;
        private DateTime lastCapacity_kwhr = DateTime.MinValue;
        private DateTime lastBatteryHealthLevel = DateTime.MinValue;
        private bool hvac_preconditioning;
        private bool battery_preconditioning;

        // When false the parser only updates in-memory state and skips every database and file
        // side effect. Used by the unit tests that replay recorded raw Lucid data.
        internal bool databaseCalls = true;

        internal LucidWebHelper(LucidCar car) : base(car)
        {
            car.CurrentJSON.current_car_version = car.CarInDB > 0 ? car.DbHelper.GetLastCarVersion() : "";

            byte[] tempTasker = Encoding.UTF8.GetBytes(car.Vin + car.TeslaName);

            string oldTaskerHash = car.TaskerHash;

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


            if (power == "POWER_STATE_SLEEP")
                return "asleep";

            return "online";
        }

        public override async Task<bool> IsDrivingAsync(bool justinsertdb = false)
        {
            GetNewData();
            bool isDriving = power == "POWER_STATE_DRIVE" || gear_position == "GEAR_DRIVE" || gear_position == "GEAR_REVERSE";

            if (justinsertdb || isDriving)
            {
                var ts = Tools.ToUnixTime(DateTime.UtcNow) * 1000;
                await SendDataToAbetterrouteplannerAsync(ts, battery_level, speed, false, PowerkW, latitude, longitude);
                // InsertPosAsync expects kW and converts it to PS itself - see issue #1790
                int id = await car.DbHelper.InsertPosAsync(ts.ToString(), latitude, longitude, (int)Math.Round(speed), (decimal)PowerkW, car.CurrentJSON.current_odometer, ideal_battery_range, ideal_battery_range, battery_level, car.CurrentJSON.current_inside_temperature, car.CurrentJSON.current_outside_temperature, elevation);
                car.Log("Insert Pos " + id);
            }
            
            if (isDriving)
                lastIsDriveTimestamp = DateTime.Now;

            return isDriving;
        }

        public override async Task<bool> IsChargingAsync(bool justCheck = false, bool noMemcache = false)
        {
            GetNewData();
            var charging = charge_state == "CHARGE_STATE_CHARGING";
            var ts = Tools.ToUnixTime(DateTime.UtcNow) * 1000;

            string chargerPower = ((int)Math.Round(charger_power)).ToString();
            string batteryLevel = ((int)Math.Round(battery_level)).ToString();

            if (!justCheck || charging)
            {
                bool forceInsert = justCheck && charging; //force insert first charging point

                car.Log("Insert Charging " + batteryLevel);
                _ = SendDataToAbetterrouteplannerAsync(ts, car.CurrentJSON.current_battery_level, 0, true, charger_power, car.CurrentJSON.GetLatitude(), car.CurrentJSON.GetLongitude());
                car.DbHelper.InsertCharging(ts.ToString(), batteryLevel, charge_energy_added.ToString(), chargerPower, (double)Tools.KmToMl(ideal_battery_range, 1), (double)Tools.KmToMl(ideal_battery_range, 1), "0", "0", "0", car.CurrentJSON.current_outside_temperature, forceInsert, "0", "0");
            }

            return charging;
        }

        public override async Task<double> GetOdometerAsync()
        {
            GetNewData();

            return car.CurrentJSON.current_odometer;
        }

        private void GetNewData()
        {
            var ts = DateTime.UtcNow - lastNewData;
            if (ts.TotalSeconds < 5)
                return;

            //lastData = System.IO.File.ReadAllText(@"C:\dev\TeslaLoggerNET8\TeslaLogger\bin\Debug\net8.0\lucid\20250430122944434.txt");
            lastData = PythonLucidAPI(car.TeslaName, car.TeslaPasswort, car.FleetApiAddress, (LucidCar)car, out string error);
            if (!string.IsNullOrEmpty(error))
            {
                lastNewData = DateTime.UtcNow.AddMinutes(1);
                car.Log("LucidAPIError: " + error);
                return;
            }

            lastNewData = DateTime.UtcNow;

            ParseLucidData(lastData);
        }

        // Parses the raw Lucid API text output (protobuf text format, one "key: value" per line)
        // and updates the car state. Extracted from GetNewData so it can be unit tested against
        // recorded raw data (testdata/Lucid_Lucy_raw_*.txt) without calling the Lucid API or the DB.
        internal void ParseLucidData(string lastData)
        {
            var last_updated_ms_before = last_updated_ms;
            var kwhr_before = kwhr;

            string[] lines = lastData.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

            string currentVIN = "";

            foreach (string line in lines)
            {
                try
                {
                    string[] parts = line.Split(new[] { ':' }, 2);
                    if (parts.Length == 2)
                    {
                        string key = parts[0].Trim();
                        string value = parts[1].Trim();

                        if (String.Compare(currentVIN,car.Vin, true) != 0)
                        { 
                            if (key == "vin")
                            {
                                currentVIN = value.Replace("\"","").Trim();
                            }
                            continue;
                        }

                        switch (key)
                        {
                            case "latitude":
                                car.CurrentJSON.SetLatitude(double.Parse(value, CultureInfo.InvariantCulture));
                                latitude = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "longitude":
                                car.CurrentJSON.SetLongitude(double.Parse(value, CultureInfo.InvariantCulture));
                                longitude = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "elevation":
                                elevation = ((int)(double.Parse(value, CultureInfo.InvariantCulture)) / 100.0).ToString();
                                break;
                            case "heading_precise":
                                car.CurrentJSON.heading = (int)double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "position_time":
                                // Console.WriteLine($"Position Time: {value}");
                                break;
                            case "remaining_range":
                                ideal_battery_range = Math.Round(double.Parse(value, CultureInfo.InvariantCulture));
                                car.CurrentJSON.current_ideal_battery_range_km = ideal_battery_range;
                                break;
                            case "charge_percent":
                                battery_level = double.Parse(value, CultureInfo.InvariantCulture);
                                car.CurrentJSON.current_battery_level = Math.Round(battery_level, 1);
                                car.teslaAPIState.AddValue("battery_level", "int", (int)Math.Round(battery_level, 1), Tools.ToUnixTime(DateTime.UtcNow), "charge_state");
                                break;
                            case "kwhr":
                                //Console.WriteLine($"Kwhr: {value}");
                                kwhr = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "odometer_km":
                                car.CurrentJSON.current_odometer = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "charge_state":
                                charge_state = value;
                                break;
                            case "charge_session_kwh":
                                charge_energy_added = Math.Round(double.Parse(value, CultureInfo.InvariantCulture), 1);
                                break;
                            case "charge_rate_kwh_precise":
                                charger_power = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "session_minutes_remaining":
                                session_minutes_remaining = int.Parse(value, CultureInfo.InvariantCulture);
                                car.CurrentJSON.current_time_to_full_charge = session_minutes_remaining / 60.0;
                                break;
                            case "charge_limit_percent":
                                car.CurrentJSON.charge_limit_soc = (int)double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "exterior_temp":
                                car.CurrentJSON.current_outside_temperature = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "interior_temp":
                                car.CurrentJSON.current_inside_temperature = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "min_cell_temp":
                                car.CurrentJSON.SMTCellTempAvg = double.Parse(value, CultureInfo.InvariantCulture);
                                car.CurrentJSON.lastScanMyTeslaReceived = DateTime.Now;
                                min_cell_temp = (double)car.CurrentJSON.SMTCellTempAvg;
                                break;
                            case "software_version":
                                handleCarVersion(value);
                                break;
                            case "power":
                                // The raw Lucid output contains two "power:" lines: the top level
                                // power state (POWER_STATE_*) and the nested hvac power state
                                // (HVAC_*). The nested hvac state is the climate preconditioning
                                // signal: HVAC_OFF means idle, anything else (e.g. HVAC_PRECONDITION)
                                // means the climate / preconditioning is running.
                                if (value.StartsWith("HVAC_", StringComparison.Ordinal))
                                    hvac_preconditioning = value != "HVAC_OFF";
                                else
                                {
                                    if (power != value)
                                        car.Log("Power: " + value + " Range: " + ideal_battery_range);

                                    power = value;
                                }
                                break;
                            case "preconditioning_status":
                                // Battery pack preconditioning (battery { preconditioning_status: ... }).
                                // Enum: BATTERY_PRECON_UNKNOWN / OFF / ON / UNAVAILABLE.
                                battery_preconditioning = value == "BATTERY_PRECON_ON";
                                break;
                            case "speed":
                                speed = Tools.KmToMl(double.Parse(value, CultureInfo.InvariantCulture), 1);
                                break;
                            case "gear_position":
                                if (gear_position != value)
                                {
                                    car.Log("Gear Position: " + value);
                                    if (value == "GEAR_DRIVE")
                                        SetLastShiftState("D");
                                    else if (value == "GEAR_REVERSE")
                                        SetLastShiftState("R");
                                    else if (value == "GEAR_PARK")
                                        SetLastShiftState("P");
                                    else if (value == "GEAR_NEUTRAL")
                                        SetLastShiftState("N");
                                    else
                                        SetLastShiftState("");
                                }

                                gear_position = value;
                                break;
                            case "last_updated_ms":
                                last_updated_ms = long.Parse(value, CultureInfo.InvariantCulture);
                                DateTime lastUpdated = DateTimeOffset.FromUnixTimeMilliseconds(last_updated_ms).DateTime;
                                break;

                            case "front_left_tire_pressure_bar":
                                front_left_tire_pressure_bar = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "front_right_tire_pressure_bar":
                                front_right_tire_pressure_bar = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "rear_left_tire_pressure_bar":
                                rear_left_tire_pressure_bar = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "rear_right_tire_pressure_bar":
                                rear_right_tire_pressure_bar = double.Parse(value, CultureInfo.InvariantCulture);
                                break;
                            case "tire_pressure_last_updated":
                                var tire_pressure_last_updated2 = long.Parse(value, CultureInfo.InvariantCulture);
                                if (tire_pressure_last_updated2 != tire_pressure_last_updated)
                                {
                                    DateTime d = TireTimestampToLocalDateTime(tire_pressure_last_updated2);
                                    tire_pressure_last_updated = tire_pressure_last_updated2;
                                    if (databaseCalls)
                                    {
                                        _ = car.DbHelper.InsertTPMSAsync(1, front_left_tire_pressure_bar, d);
                                        _ = car.DbHelper.InsertTPMSAsync(2, front_right_tire_pressure_bar, d);
                                        _ = car.DbHelper.InsertTPMSAsync(3, rear_left_tire_pressure_bar, d);
                                        _ = car.DbHelper.InsertTPMSAsync(4, rear_right_tire_pressure_bar, d);
                                    }
                                }
                                break;

                            case "max_cell_temp":
                                max_cell_temp = double.Parse(value, CultureInfo.InvariantCulture);
                                break;

                            case "variant":
                                string tempVariant = value.Replace("MODEL_VARIANT_", "");
                                tempVariant = tempVariant.Replace("_", " ");

                                if (car.TrimBadging != tempVariant)
                                { 
                                    car.TrimBadging = tempVariant;
                                    UpdateModelName();
                                }
                                break;

                            case "model":
                                string tempModel = value.Replace("MODEL_", "").ToLower();
                                tempModel = tempModel.Replace("_", " ");
                                tempModel = char.ToUpper(tempModel[0]) + tempModel.Substring(1);

                                if (car.CarSpecialType != tempModel)
                                {
                                    car.CarSpecialType = tempModel;
                                    UpdateModelName();
                                }
                                break;

                            case "nickname":
                                string tempNickname = value.Replace("\"", "");
                                if (car.DisplayName != tempNickname)
                                {
                                    car.DisplayName = tempNickname;
                                    if (databaseCalls)
                                    {
                                        car.WriteSettings();
                                        car.webhelper.TaskerWakeupfile(true);
                                    }
                                }
                                break;

                            case "door_locks":
                                var Locked = value.Contains("_LOCKED");
                                if (isDoorLocked != Locked)
                                {
                                    isDoorLocked = Locked;
                                    car.teslaAPIState.AddValue("locked", "bool", isDoorLocked, Tools.ToUnixTime(DateTime.UtcNow), "vehicle_state");
                                    car.Log($"Lock: {isDoorLocked}");
                                }
                                break;
                            case "capacity_kwhr":
                                if (lastCapacity_kwhr.AddHours(24) < DateTime.Now)
                                {
                                    lastCapacity_kwhr = DateTime.Now;
                                    double capacity_kwhr = double.Parse(value, CultureInfo.InvariantCulture);
                                    if (databaseCalls)
                                        car.DbHelper.InsertCan(71, capacity_kwhr); // Nominal full pack
                                    car.Log($"Battery Capacity: {capacity_kwhr} kWh");
                                }
                                break;
                            case "battery_health_level":
                                if (lastBatteryHealthLevel.AddHours(24) < DateTime.Now)
                                {
                                    lastBatteryHealthLevel = DateTime.Now;
                                    double battery_health_level = double.Parse(value, CultureInfo.InvariantCulture);
                                    if (databaseCalls)
                                        car.DbHelper.InsertCan(1000, battery_health_level); // Battery Health Level / SOH
                                    car.Log($"Battery Health Level / SOH: {battery_health_level}");
                                }
                                break;

                            default:
                                //Console.WriteLine($"Unknown Key: '{key}', Value: {value}");
                                break;

                        }
                    }
                }
                catch (Exception ex)
                {
                    car.Log($"Error parsing line '{line}': {ex.Message}");
                }
            }

            // calculate power in kW
            if (last_updated_ms_before != last_updated_ms && last_updated_ms_before > 0)
                CalculatePower(last_updated_ms_before, kwhr_before);

            if (databaseCalls && (Math.Abs(max_cell_temp - max_cell_temp_db) > 0.25 || Math.Abs(min_cell_temp - min_cell_temp_db) > 0.25))
                InsertBatteryTemperatureData();

            // Lucid reports cabin climate (hvac.power) and battery pack preconditioning
            // (battery.preconditioning_status) separately — map each to its own flag, matching
            // the Tesla API semantics (is_preconditioning vs. battery_heater) so the admin
            // panel shows the correct icon.
            if (hvac_preconditioning != car.CurrentJSON.current_is_preconditioning)
            {
                car.CurrentJSON.current_is_preconditioning = hvac_preconditioning;
                car.Log("Preconditioning: " + hvac_preconditioning);
            }

            if (battery_preconditioning != car.CurrentJSON.current_battery_heater)
            {
                car.CurrentJSON.current_battery_heater = battery_preconditioning;
                car.Log("Battery heater: " + battery_preconditioning);
            }

            car.CurrentJSON.CreateCurrentJSON();
        }

        private void UpdateModelName()
        {
            car.ModelName = "Lucid " + car.CarSpecialType + " " + car.TrimBadging;
            if (databaseCalls)
            {
                car.WriteSettings();
                car.webhelper.TaskerWakeupfile(true);
            }
        }

        private void CalculatePower(long last_updated_ms_before, double kwhr_before)
        {
            var kwhrdiff = kwhr_before - kwhr;
            var ms = last_updated_ms - last_updated_ms_before;
            double p = kwhrdiff * 3600000.0 / (double)ms;

            if (Math.Abs(p) < 1000)
            {
                // kW, InsertPosAsync does the kW -> PS conversion - see issue #1790
                PowerkW = p;
                car.Log($"kwhr {kwhr} / kwhrdiff {kwhrdiff} / ms {ms} / p: {Math.Round(PowerkW, 1)} kW / {Math.Round(PowerkW * 1.3596, 1)} PS");
            }
            else
            {
                car.Log($"ERROR: kwhr {kwhr} / kwhrdiff {kwhrdiff} / ms {ms} / p: {Math.Round(PowerkW, 1)} kW");
            }
        }

        internal static DateTime TireTimestampToLocalDateTime(long unixSeconds)
        {
            // pos.Datum and drivestate.StartDate/EndDate are local DateTime values in this database. The Lucid
            // tire pressure timestamp arrives as UTC epoch seconds, so it must be converted before inserting
            // into TPMS; otherwise GetAVG_TPMS misses almost every reading.
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime;
        }

        private void InsertBatteryTemperatureData()
        {
            try
            {
                car.Log("Insert Battery Temperature Data: " + min_cell_temp + " / " + max_cell_temp);
                string sql = "insert into battery (ModuleTempMin, ModuleTempMax, CarID, date) values (@ModuleTempMin, @ModuleTempMax, @CarID, @date)";
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                using (var cmd = new MySqlCommand())
                {
                    con.Open();
                    cmd.Connection = con;
                    cmd.CommandText = sql;
                    cmd.Parameters.AddWithValue("@ModuleTempMin", min_cell_temp);
                    cmd.Parameters.AddWithValue("@ModuleTempMax", max_cell_temp);
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    cmd.Parameters.AddWithValue("@date", DateTime.Now);
                    cmd.ExecuteNonQuery();
                }
                max_cell_temp_db = max_cell_temp;
                min_cell_temp_db = min_cell_temp;
            }
            catch (Exception ex)
            {
                car.Log("Error inserting battery temperature data: " + ex.ToString());
            }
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

        public static string PythonLucidAPI(string username, string password, string region, LucidCar? car, out string error)
        {
            const int pythonTimeoutMs = 120000;
            int carid = 0;
            if (car != null)
                carid = car.CarInDB;

            error = string.Empty;
            DateTime start = DateTime.UtcNow;
            try
            {
                ProcessStartInfo processInfo = null;

                if (Directory.Exists("/etc/lucidapi/examples"))
                {
                    processInfo = new ProcessStartInfo
                    {
                        FileName = "python3.13",
                        Arguments = @$"/etc/lucidapi/examples/teslalogger.py --username {username} --password {password} --region {region}",
                        WorkingDirectory = @"/etc/lucidapi/examples",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                }
                else
                {
                    processInfo = new ProcessStartInfo
                    {
                        FileName = "py",
                        Arguments = @$"C:\dev\LucidAPI\python-lucidmotors\examples\teslalogger.py --username {username} --password {password} --region {region}",
                        WorkingDirectory = @"C:\dev\LucidAPI\python-lucidmotors\examples",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                }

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

                            error = $"Python call timeout after {pythonTimeoutMs}ms";

                            if (car != null)
                                car.Log("LucidAPIError: " + error);
                            else
                                Logfile.Log("LucidAPIError: " + error);

                            var ts = DateTime.UtcNow - start;
                            _ = DBHelper.AddMothershipDataToDBAsync("LucidAPI", ts.TotalSeconds, 408, carid);
                            return string.Empty;
                        }

                        process.WaitForExit();

                        string output = outputTask.GetAwaiter().GetResult();
                        error = errorTask.GetAwaiter().GetResult();

                        // Console.WriteLine("Output:");
                        // Console.WriteLine(output);

                        if (!string.IsNullOrEmpty(error))
                        {

                            if (car != null)
                            {
                                car.Log("Error: " + error);    
                            }
                            else
                            {
                                Logfile.Log("Error: " + error);
                            }

                            var ts = DateTime.UtcNow - start;
                            _ = DBHelper.AddMothershipDataToDBAsync("LucidAPI", ts.TotalSeconds, 500, carid);
                        }
                        else
                        {
                            _ = DBHelper.AddMothershipDataToDBAsync("LucidAPI", start, 0, carid);
                        }

                        return output;
                    }
                }
            }
            catch (Exception ex)
            {
                if (car != null)
                    car.Log($"An error occurred: {ex.Message}");
                else
                    Logfile.Log($"An error occurred: {ex.Message}");

                var ts = DateTime.UtcNow - start;
                _ = DBHelper.AddMothershipDataToDBAsync("LucidAPI", ts.TotalSeconds, 400, carid);
            }
            

            return string.Empty;
        }

        internal override void CheckRefreshToken()
        {
        }

        public override string GetToken()
        {
            return "LUCID";
        }

        protected override void StartStream()
        {
        }
    }
}

