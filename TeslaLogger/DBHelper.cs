using Exceptionless;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.Caching;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ZstdSharp.Unsafe;

namespace TeslaLogger
{
    [SuppressMessage("Globalization", "CA1303:Literale nicht als lokalisierte Parameter übergeben", Justification = "<Pending>")]
    [SuppressMessage("Design", "CA1031:Keine allgemeinen Ausnahmetypen abfangen", Justification = "<Pending>")]
    public class DBHelper
    {
        private static Dictionary<string, int> mothershipCommands = new Dictionary<string, int>();
        private static bool mothershipEnabled; // defaults to false
        private Car car;
        bool CleanPasswortDone; // defaults to false

        private static Random random = new Random();

        internal static string Database = "teslalogger";
        internal static string User = "root";
        internal static string Password = "teslalogger";

        internal static string DBConnectionstring => GetDBConnectionstring();

        private static string _DBConnectionstring = string.Empty;
        internal static string GetDBConnectionstring(bool obfuscate = false)
        {
            if (!string.IsNullOrEmpty(_DBConnectionstring))
            {
                return obfuscate ? GetConnectionDescription(_DBConnectionstring) : _DBConnectionstring;
            }
            string DBConnectionstring = Environment.GetEnvironmentVariable("DBConnectionstring");
            if (string.IsNullOrWhiteSpace(DBConnectionstring))
            {
                DBConnectionstring = ApplicationSettings.Default.DBConnectionstring;
            }

            if (string.IsNullOrEmpty(DBConnectionstring))
            {
                if (Tools.IsDocker())
                    DBConnectionstring = "Server=database;Database=teslalogger;Uid=root;Password=teslalogger;CharSet=utf8mb4;";
                else
                    DBConnectionstring = "Server=127.0.0.1;Database=teslalogger;Uid=root;Password=teslalogger;CharSet=utf8mb4;";
            }

            if (DBConnectionstring.ToLower(Tools.ciEnUS).Contains("charset="))
            {
                Match m = Regex.Match(DBConnectionstring.ToLower(Tools.ciEnUS), "charset(=.+?);");
                if (m.Success && m.Groups.Count == 2 && m.Groups[1].Captures.Count == 1)
                {
                    DBConnectionstring = DBConnectionstring.Replace(m.Groups[1].Captures[0].ToString(), "=utf8mb4");
                    _DBConnectionstring = DBConnectionstring;
                }
                else
                {
                    m = Regex.Match(DBConnectionstring.ToLower(Tools.ciEnUS), "charset(=.+)$");
                    if (m.Success && m.Groups.Count == 2 && m.Groups[1].Captures.Count == 1)
                    {
                        DBConnectionstring = DBConnectionstring.Replace(m.Groups[1].Captures[0].ToString(), "=utf8mb4");
                        _DBConnectionstring = DBConnectionstring;
                    }
                }
            }
            if (!DBConnectionstring.ToLower(Tools.ciEnUS).Contains("charset="))
            {
                if (!DBConnectionstring.EndsWith(";", StringComparison.Ordinal))
                {
                    DBConnectionstring += ";";
                }
                DBConnectionstring += "charset=utf8mb4";
            }
            DbConnectionStringBuilder dBConnectionStringBuilder = new MySqlConnectionStringBuilder(DBConnectionstring);
            Database = dBConnectionStringBuilder["database"].ToString();
            User = dBConnectionStringBuilder["uid"].ToString();
            Password = dBConnectionStringBuilder["password"].ToString();
            _DBConnectionstring = DBConnectionstring;
            return obfuscate ? GetConnectionDescription(_DBConnectionstring) : _DBConnectionstring;
        }

        private static string GetConnectionDescription(string connectionString)
        {
            var builder = new MySqlConnectionStringBuilder(connectionString);
            // Only log connection metadata; omit passwords and other sensitive options.
            return $"Server={builder.Server};Port={builder.Port};Database={builder.Database};Uid={builder.UserID};Password=***;CharSet={builder.CharacterSet};";
        }
        internal DBHelper(Car car)
        {
            this.car = car;
        }

        /// <summary>
        /// for a database maintenance task which runs without a car thread, e.g. MigrateTelemetryPowerUnit():
        /// Car.Allcars does not contain a car which needs a manual token refresh, so such a task has to work
        /// with the CarID from the cars table
        /// </summary>
        internal DBHelper(int carInDB)
        {
            carInDBWithoutCar = carInDB;
        }

        private readonly int carInDBWithoutCar = 0;

        private int CarIDForStatistics => car != null ? car.CarInDB : carInDBWithoutCar;

        /// <summary>
        /// Logs with the prefix of the car. A DBHelper created without a car instance (database maintenance
        /// tasks like MigrateTelemetryPowerUnit()) logs to the global logfile instead: a message must never
        /// be dropped only because no Car object exists.
        /// </summary>
        private void LogStatistics(string message)
        {
            if (car != null)
                car.Log(message);
            else
                Logfile.Log($"CarID {carInDBWithoutCar}: {message}");
        }

        public static void EnableMothership()
        {
            GetMothershipCommandsFromDBAsync().Wait();
            mothershipEnabled = true;
        }

        public static void UpdateHTTPStatusCodes()
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                foreach (HttpStatusCode hsc in Enum.GetValues(typeof(HttpStatusCode)))
                {
                    using (MySqlCommand cmd = new MySqlCommand(@"
INSERT IGNORE
    httpcodes(id, TEXT)
VALUES(@id, @text)", con))
                    {
                        cmd.Parameters.AddWithValue("@id", (int)hsc);
                        cmd.Parameters.AddWithValue("@text", hsc.ToString());
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
        }

        public async Task CloseStateAsync(int maxPosid)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();
                using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    state
SET
    EndDate = @enddate,
    EndPos = @EndPos
WHERE
    EndDate IS NULL
    AND CarID = @CarID", con))
                {
                    cmd.Parameters.AddWithValue("@enddate", DateTime.Now);
                    cmd.Parameters.AddWithValue("@EndPos", maxPosid);
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    await cmd.ExecuteNonQueryAsync();
                }
            }

            car.CurrentJSON.CreateCurrentJSON();
        }

        public async Task StartStateAsync(string state)
        {
            if (state != null)
            {
                if (state == "online")
                {
                    car.CurrentJSON.current_online = true;
                    car.CurrentJSON.current_sleeping = false;
                }
                else if (state == "asleep")
                {
                    car.CurrentJSON.current_online = false;
                    car.CurrentJSON.current_sleeping = true;
                }
                else if (state == "offline")
                {
                    car.CurrentJSON.current_online = false;
                    car.CurrentJSON.current_sleeping = false;
                }

                car.CurrentJSON.CreateCurrentJSON();
            }

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();

                using (MySqlCommand cmd1 = new MySqlCommand(@"
SELECT
    state
FROM
    state
WHERE
    EndDate IS NULL
    AND CarID = @carid", con))
                {
                    cmd1.Parameters.AddWithValue("@carid", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd1);
                    if (dr.Read())
                    {
                        if (dr[0].ToString() == state)
                        {
                            return;
                        }
                    }
                    dr.Close();

                    int MaxPosid = GetMaxPosid();
                    await CloseStateAsync(MaxPosid);

                    car.Log("state: " + state);

                    using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    state(
        StartDate,
        state,
        StartPos,
        CarID
    )
VALUES(
    @StartDate,
    @state,
    @StartPos,
    @CarID
)", con))
                    {
                        cmd.Parameters.AddWithValue("@StartDate", DateTime.Now);
                        cmd.Parameters.AddWithValue("@state", state);
                        cmd.Parameters.AddWithValue("@StartPos", MaxPosid);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            }
        }

        public static async Task AddMothershipDataToDBAsync(string command, DateTime start, int httpcode, int carid)
        {
            if (mothershipEnabled == false)
            {
                return;
            }

            DateTime end = DateTime.UtcNow;
            TimeSpan ts = end - start;
            double duration = ts.TotalSeconds;
            await AddMothershipDataToDBAsync(command, duration, httpcode, carid);
        }

        public static async Task AddMothershipDataToDBAsync(string command, double duration, int httpcode, int carid)
        {
            if (command.Contains(WebHelper.vehicle_data_everything))
                command = command.Replace(WebHelper.vehicle_data_everything, "vehicle_data_everything");

            if (!mothershipCommands.ContainsKey(command))
            {
                await AddCommandToDBAsync(command);
                await GetMothershipCommandsFromDBAsync();
            }
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();
                using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    mothership(
        ts,
        commandid,
        duration,
        httpcode,
        carid
    )
VALUES(
    @ts,
    @commandid,
    @duration,
    @httpcode,
    @carid
)", con))
                {
                    cmd.Parameters.AddWithValue("@ts", DateTime.Now);
                    cmd.Parameters.AddWithValue("@commandid", mothershipCommands[command]);
                    cmd.Parameters.AddWithValue("@duration", duration);
                    cmd.Parameters.AddWithValue("@httpcode", httpcode);
                    if (carid == 0 || carid == -1)
                        cmd.Parameters.AddWithValue("@carid", DBNull.Value);
                    else
                        cmd.Parameters.AddWithValue("@carid", carid);
                    await cmd.ExecuteNonQueryAsync();
                }
            }
        }

        internal static void SetCost()
        {
            try
            {
                Logfile.Log("SetCost");

                string json = System.IO.File.ReadAllText(FileManager.GetSetCostPath);
                dynamic j = JsonConvert.DeserializeObject(json);

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_total = @cost_total,
    cost_currency = @cost_currency,
    cost_per_kwh = @cost_per_kwh,
    cost_per_session = @cost_per_session,
    cost_per_minute = @cost_per_minute,
    cost_idle_fee_total = @cost_idle_fee_total,
    cost_edited = 1
WHERE
    id = @id", con))
                    {

                        if (j["cost_total"] == null || j["cost_total"] == "" || j["cost_total"] == "0" || j["cost_total"] == "0.00")
                        {
                            cmd.Parameters.AddWithValue("@cost_total", DBNull.Value);
                        }
                        else
                        {
                            cmd.Parameters.AddWithValue("@cost_total", j["cost_total"]);
                        }

                        cmd.Parameters.AddWithValue("@cost_currency", j["cost_currency"]);
                        cmd.Parameters.AddWithValue("@cost_per_kwh", j["cost_per_kwh"]);
                        cmd.Parameters.AddWithValue("@cost_per_session", j["cost_per_session"]);
                        cmd.Parameters.AddWithValue("@cost_per_minute", j["cost_per_minute"]);
                        cmd.Parameters.AddWithValue("@cost_idle_fee_total", j["cost_idle_fee_total"]);
                        cmd.Parameters.AddWithValue("@id", j["id"]);
                        int done = SQLTracer.TraceNQ(cmd, out _);

                        Logfile.Log("SetCost OK: " + done);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Logfile.Log(ex.ToString());
            }
        }

        /// <summary>
        /// Speichert eine vom User korrigierte Laderechnung (chargingcost.php -> /setcost).
        /// Die Ladezustand wird mit cost_edited=1 markiert, damit GetChargingHistoryV2Service
        /// (Tesla Charging-History-API Download) die User-Werte nicht mehr überschreibt.
        /// </summary>
        internal static int SetChargingCosts(string json)
        {
            dynamic j = JsonConvert.DeserializeObject(json);

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_total = @cost_total,
    cost_currency = @cost_currency,
    cost_per_kwh = @cost_per_kwh,
    cost_per_session = @cost_per_session,
    cost_per_minute = @cost_per_minute,
    cost_idle_fee_total = @cost_idle_fee_total,
    cost_kwh_meter_invoice = @cost_kwh_meter_invoice,
    cost_edited = 1
WHERE
    id = @id", con))
                {
                    if (DBNullIfEmptyOrZero(j["cost_total"].Value) is DBNull && IsZero(j["cost_per_session"].Value))
                    {
                        cmd.Parameters.AddWithValue("@cost_total", 0);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@cost_total", DBNullIfEmptyOrZero(j["cost_total"].Value));
                    }

                    cmd.Parameters.AddWithValue("@cost_currency", DBNullIfEmpty(j["cost_currency"].Value));
                    cmd.Parameters.AddWithValue("@cost_per_kwh", DBNullIfEmpty(j["cost_per_kwh"].Value));
                    cmd.Parameters.AddWithValue("@cost_per_session", DBNullIfEmpty(j["cost_per_session"].Value));
                    cmd.Parameters.AddWithValue("@cost_per_minute", DBNullIfEmpty(j["cost_per_minute"].Value));
                    cmd.Parameters.AddWithValue("@cost_idle_fee_total", DBNullIfEmpty(j["cost_idle_fee_total"].Value));
                    cmd.Parameters.AddWithValue("@cost_kwh_meter_invoice", DBNullIfEmpty(j["cost_kwh_meter_invoice"].Value));

                    cmd.Parameters.AddWithValue("@id", j["id"].Value);
                    int done = SQLTracer.TraceNQ(cmd, out _);

                    Logfile.Log("SetCost OK: " + done);
                    return done;
                }
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        internal static void UpdateCarIDNull()
        {
            Tools.DebugLog("UpdateCarIDNull()");
            string[] tables = { "can", "car_version", "charging", "chargingstate", "drivestate", "pos", "shiftstate", "state" };
            foreach (string table in tables)
            {
                try
                {
                    int rows = 0;
                    int t = Environment.TickCount;
                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand($@"
UPDATE
    {table}
SET
    carid = 1
WHERE
    carid IS NULL", con))
                        {
                            cmd.CommandTimeout = 6000;
                            _ = SQLTracer.TraceNQ(cmd, out _);
                        }
                    }
                    t = Environment.TickCount - t;

                    if (rows > 0)
                    {
                        Logfile.Log($"update {table} set carid = 1 where carid is null; ms: {t} / Rows: {rows}");
                    }

                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }
            }
        }

        internal string GetRefreshToken(out string tesla_token)
        {
            tesla_token = "";

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    refresh_token,
    tesla_token
FROM
    cars
WHERE
    id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            string refresh_token = dr[0].ToString();
                            refresh_token = StringCipher.Decrypt(refresh_token);

                            tesla_token = dr[1].ToString();
                            tesla_token = StringCipher.Decrypt(tesla_token);

                            return refresh_token;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }

            return "";
        }

        public static string GetRefreshTokenFromAccessToken(string access_token)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    refresh_token
FROM
    cars
WHERE
    tesla_token = @tesla_token", con))
                    {
                        cmd.Parameters.AddWithValue("@tesla_token", access_token);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            string refresh_token = dr[0].ToString();
                            return refresh_token;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless();
                Logfile.Log(ex.ToString());
            }

            return "";
        }

        internal bool SetCarName(string car_name)
        {
            car.CarName = car_name;

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    cars
SET
    display_name = @carname
WHERE
    id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@carname", car_name);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            return true;
        }

        internal bool SetABRP(string abrp_token, int abrp_mode)
        {
            car.ABRPToken = abrp_token;
            car.ABRPMode = abrp_mode;

            try
            {
                car.webhelper.SendDataToAbetterrouteplannerAsync(Tools.ToUnixTime(DateTime.UtcNow) * 1000, car.CurrentJSON.current_battery_level, 0, true, car.CurrentJSON.current_power, car.CurrentJSON.GetLatitude(), car.CurrentJSON.GetLongitude()).Wait();

                if (car.ABRPMode == -1)
                    return false;

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    cars
SET
    ABRP_token = @token,
    ABRP_mode = @mode
WHERE
    id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@token", abrp_token);
                        cmd.Parameters.AddWithValue("@mode", abrp_mode);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            return true;
        }

        internal bool SetSucBingo(string sucBingo_user, string sucBingo_apiKey)
        {
            car.SuCBingoUser = sucBingo_user;
            car.SuCBingoApiKey = sucBingo_apiKey;

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    cars
SET
    SuCBingo_user = @user,
    SuCBingo_apiKey = @apikey
WHERE
    id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@user", sucBingo_user);
                        cmd.Parameters.AddWithValue("@apikey", sucBingo_apiKey);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            return true;
        }

        public static void UpdateAllNullAmpereCharging()
        {
            Tools.DebugLog("UpdateAllNullAmpereCharging()");
            try
            {
                string sql = @"
UPDATE
    charging
SET
    charger_actual_current = charger_power * 1000 / charger_voltage
WHERE
    charger_voltage > 250
AND charger_power > 1
AND charger_phases = 1
AND charger_actual_current = 0
ORDER BY
    id
DESC";

                ExecuteSQLQuery(sql, 120);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        // find gaps in chargingstate.id or drops in charging.charge_energy_added
        internal void AnalyzeChargingStates()
        {
            List<int> recalculate = new List<int>();
            if (KVS.Get($"AnalyzeChargingStatesMaxGapID_{car.CarInDB}", out int analyzeChargingStatesMaxGapID) == KVS.NOT_FOUND)
            {
                analyzeChargingStatesMaxGapID = 0;
            }
            if (KVS.Get($"AnalyzeChargingStatesMaxDropID_{car.CarInDB}", out int analyzeChargingStatesMaxDropID) == KVS.NOT_FOUND)
            {
                analyzeChargingStatesMaxDropID = 0;
            }
            int maxGapID = analyzeChargingStatesMaxGapID;
            int maxDropID = analyzeChargingStatesMaxDropID;
            Tools.DebugLog($"AnalyzeChargingStatesMaxGapID_{car.CarInDB}: {analyzeChargingStatesMaxGapID}");
            Tools.DebugLog($"AnalyzeChargingStatesMaxDropID_{car.CarInDB}: {analyzeChargingStatesMaxDropID}");
            // find gaps in chargingstate.id
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    chargingstate
WHERE
    CarID = @CarID
    AND id > @AnalyzeChargingStatesMaxGapID
ORDER BY id", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@AnalyzeChargingStatesMaxGapID", analyzeChargingStatesMaxGapID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        int lastID = 0;
                        if (dr.Read())
                        {
                            lastID = (int)dr[0];
                            maxGapID = Math.Max(lastID, maxGapID);
                        }
                        while (dr.Read())
                        {
                            if ((int)dr[0] - lastID > 1)
                            {
                                if (!recalculate.Contains((int)dr[0]))
                                {
                                    recalculate.Add((int)dr[0]);
                                    Tools.DebugLog($"AnalyzeChargingStates_{car.CarInDB}: ID gap found:{dr[0]}");
                                }
                            }
                            lastID = (int)dr[0];
                            maxGapID = Math.Max(lastID, maxGapID);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            // find drops in charging.charge_energy_added
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id,
    charging.charge_energy_added,
    charging.Datum
FROM
    chargingstate,
    charging
WHERE
    charging.id >= chargingstate.StartChargingID
    AND charging.id <= chargingstate.EndChargingID
    AND chargingstate.CarID = @CarID
    AND charging.CarID = @CarID
    AND chargingstate.id NOT IN(@NotIdInParameter)
    AND chargingstate.id > @AnalyzeChargingStatesMaxDropID
ORDER BY
    chargingstate.id", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@NotIdInParameter", recalculate.Count > 0 ? String.Join(",", recalculate) : "0");
                        cmd.Parameters.AddWithValue("@AnalyzeChargingStatesMaxDropID", analyzeChargingStatesMaxDropID);
                        cmd.CommandTimeout = 600;
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        int lastID = 0;
                        double lastCEA = 0.0;
                        if (dr.Read())
                        {
                            lastID = (int)dr[0];
                            maxDropID = Math.Max(lastID, maxDropID);
                            lastCEA = (double)dr[1];
                        }
                        while (dr.Read())
                        {
                            if ((int)dr[0] == lastID && (double)dr[1] < lastCEA)
                            {
                                if (!recalculate.Contains((int)dr[0]))
                                {
                                    recalculate.Add((int)dr[0]);
                                    Tools.DebugLog($"AnalyzeChargingStates_{car.CarInDB}: drop during charging found:{dr[0]}");
                                }
                            }
                            lastID = (int)dr[0];
                            lastCEA = (double)dr[1];
                            maxDropID = Math.Max(lastID, maxDropID);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            foreach (int ChargingStateID in recalculate)
            {
                _ = RecalculateChargeEnergyAdded(ChargingStateID);
            }
            KVS.InsertOrUpdate($"AnalyzeChargingStatesMaxGapID_{car.CarInDB}", maxGapID);
            KVS.InsertOrUpdate($"AnalyzeChargingStatesMaxDropID_{car.CarInDB}", maxDropID);
        }

        internal static void DeleteDuplicateTrips()
        {
            Tools.DebugLog("DeleteDuplicateTrips()");
            try
            {
                var sw = new Stopwatch();
                sw.Start();

                // the self join needs the index ix_drivestate_carend (CarID, EndDate): without it every
                // drivestate is compared with every drivestate, which keeps the database busy for hours on
                // a Raspberry Pi and blocks the table for the index creation of the update. The index is
                // created by UpdateTeslalogger(), the cleanup runs with the next UpdateDbInBackground().
                if (!IndexExists("ix_drivestate_carend", "drivestate"))
                {
                    Logfile.Log("Delete Duplicate Trips: skipped, index ix_drivestate_carend is missing");
                    // without a log level: LogLevel.Info events are dropped by the Exceptionless server
                    ExceptionlessClient.Default.CreateLog("DuplicateTrips",
                        "Delete Duplicate Trips: skipped, index ix_drivestate_carend is missing")
                        .SetProperty("skipped", 1).FirstCarUserID().Submit();
                    return;
                }

                int cnt = ExecuteSQLQuery(@"
DELETE
FROM
    drivestate
WHERE
    id IN(
    SELECT
        id
    FROM
        (
        SELECT
            t1.id
        FROM
            drivestate AS t1
        JOIN
            drivestate t2
        ON
            t1.carid = t2.carid AND t1.StartPos >= t2.StartPos AND t1.StartDate < t2.EndDate AND t1.id > t2.id
    ) AS T3
)", 3000);
                sw.Stop();

                Logfile.Log($"Deleted Duplicate Trips: {cnt} Time: {sw.ElapsedMilliseconds}ms");

                // once per installation and day in the central Exceptionless: how many duplicates are still
                // found and how long does the cleanup take? Without these numbers it cannot be decided
                // whether the cleanup can be removed. Again without a log level, see above.
                ExceptionlessClient.Default.CreateLog("DuplicateTrips",
                    $"Deleted Duplicate Trips: {cnt} Time: {sw.ElapsedMilliseconds}ms")
                    .SetProperty("deleted", cnt)
                    .SetProperty("duration_ms", sw.ElapsedMilliseconds)
                    .FirstCarUserID().Submit();
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        internal void CheckDuplicateDriveStates()
        {
            // find all drivestate with same endpos
            try
            {
                using (DataTable driveStates = new DataTable())
                {
                    using (MySqlDataAdapter da = new MySqlDataAdapter(@"
SELECT
    *
FROM
    drivestate
WHERE
    endpos IN(
    SELECT
        endpos
    FROM
        drivestate
    WHERE
        CarID = @CarID
    GROUP BY
        endpos
    HAVING
        COUNT(*) > 1
)
ORDER BY
    id   
", DBConnectionstring))
                    {
                        da.SelectCommand.Parameters.AddWithValue("@CarID", car.CarInDB);
                        SQLTracer.TraceDA(driveStates, da);
                        Tools.DebugLog(driveStates);
                        // analyze data table
                        // foreach unique endpos do
                        // - search lowest startpos with all computed values outside_temp_avg, speed_max, power_max, ... not null
                        using (DataTable uniqueEndPosIDs = driveStates.DefaultView.ToTable(true, "EndPos"))
                        {
                            foreach (DataRow dr in uniqueEndPosIDs.Rows)
                            {
                                if (int.TryParse(dr["EndPos"].ToString(), out int endPosID))
                                {
                                    int goodDriveID = int.MinValue;
                                    List<int> badDriveIDs = new List<int>();
                                    // find the good drive state entry
                                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                                    {
                                        con.Open();
                                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    drivestate
WHERE
    CarID = @CarID
    AND EndPos = @EndPos
    AND outside_temp_avg IS NOT NULL
    AND speed_max IS NOT NULL
    AND power_max IS NOT NULL
    AND power_min IS NOT NULL
    AND power_avg IS NOT NULL
ORDER BY
    MAX(EndPos - StartPos)
LIMIT 1
", con))
                                        {
                                            cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                            cmd.Parameters.AddWithValue("@EndPos", endPosID);
                                            MySqlDataReader dr2 = SQLTracer.TraceDR(cmd);
                                            if (dr2.Read())
                                            {
                                                _ = int.TryParse(dr2[0].ToString(), out goodDriveID);
                                            }
                                        }
                                    }
                                    // find the bad drive state entries
                                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                                    {
                                        con.Open();
                                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    drivestate
WHERE
    CarID = @CarID
    AND EndPos = @EndPos
    AND outside_temp_avg IS NULL
    AND speed_max IS NULL
    AND power_max IS NULL
    AND power_min IS NULL
    AND power_avg IS NULL
", con))
                                        {
                                            cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                            cmd.Parameters.AddWithValue("@EndPos", endPosID);
                                            MySqlDataReader dr2 = SQLTracer.TraceDR(cmd);
                                            while (dr2.Read())
                                            {
                                                if (int.TryParse(dr2[0].ToString(), out int badDriveID))
                                                {
                                                    badDriveIDs.Add(badDriveID);
                                                }
                                            }
                                        }
                                        Tools.DebugLog($"FixDuplicateDriveStates EndPos:{endPosID} goodDriveID:{goodDriveID} badDriveIDs:<{string.Join(", ", badDriveIDs.ToArray())}>");
                                        if (goodDriveID != int.MinValue && badDriveIDs.Count > 0)
                                        {
                                            // delete bad drive IDs
                                            // TODO
                                        }
                                        else if (goodDriveID == int.MinValue)
                                        {
                                            Tools.DebugLog($"FixDuplicateDriveStates no good drive ID found for EndPos:{endPosID}");
                                        }
                                        else if (badDriveIDs.Count == 0)
                                        {
                                            Tools.DebugLog($"FixDuplicateDriveStates no bad drive IDs found for EndPos:{endPosID}");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private bool RecalculateChargeEnergyAdded(int ChargingStateID)
        {
            List<Tuple<int, int>> segments = new List<Tuple<int, int>>();
            bool updatedChargePrice = false;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
                    SELECT
    id,
    charge_energy_added
FROM
    charging
WHERE
    CarID = @CarID
    AND id >=(
        SELECT
            StartChargingID
        FROM
            chargingstate
        WHERE
        CarID = @CarID
        AND id = @ChargingID
)
AND id <=(
    SELECT
        EndChargingID
    FROM
        chargingstate
    WHERE
        CarID = @CarID
        AND id = @ChargingID
)", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        int index = 0;
                        double lastCEA = 0;
                        int maxid = 0;
                        // first row
                        if (dr.Read())
                        {
                            index = (int)dr[0];
                            maxid = (int)dr[0];
                            lastCEA = (double)dr[1];
                        }
                        // all rows
                        while (dr.Read())
                        {
                            if (
                                // charge_energy_added is lower than in the row before
                                (double)dr[1] < lastCEA
                                /*
                                 * create segments for every drop
                                 * &&
                                // and the current row is zero or near zero
                                (double)dr[1] < 0.5*/
                                )
                            {
                                segments.Add(new Tuple<int, int>(index, ((int)dr[0]) - 1));
                                index = ((int)dr[0]);
                            }
                            maxid = (int)dr[0];
                            lastCEA = (double)dr[1];
                        }
                        segments.Add(new Tuple<int, int>(index, maxid));
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            if (segments.Count > 0)
            {
                Tools.DebugLog($"RecalculateChargeEnergyAdded ChargingStateID:{ChargingStateID} segments:{string.Join(",", segments.Select(t => string.Format(Tools.ciEnUS, "[{0},{1}]", t.Item1, t.Item2)))}");
                double sum = 0.0;
                bool firstSegment = true;
                foreach (Tuple<int, int> segment in segments)
                {
                    double segmentCEA = GetChargeEnergyAddedFromCharging(segment.Item2);
                    Tools.DebugLog($"RecalculateChargeEnergyAdded segment:{segment.Item2} c_e_a:{segmentCEA}");
                    if (firstSegment)
                    {
                        double firstSegmentCEA = GetChargeEnergyAddedFromCharging(segment.Item1);
                        Tools.DebugLog($"RecalculateChargeEnergyAdded 1stsegment:{segment.Item1} c_e_a:{firstSegmentCEA}");
                        firstSegment = false;
                        // firstSegmentCEA > 0.67 means we did not just miss the first seconds of the charge session
                        // the car was probably not unplugged and continued charging
                        // previous charge session was not combined, so it's allowed to start with c_e_a >> 0.67
                        if (segmentCEA - firstSegmentCEA > 0 && firstSegmentCEA > 0.67)
                        {
                            sum += segmentCEA - firstSegmentCEA;
                        }
                        else
                        {
                            sum += segmentCEA;
                        }
                    }
                    else
                    {
                        double startCEA = GetChargeEnergyAddedFromCharging(segment.Item1);
                        sum += segmentCEA - startCEA > 0 ? segmentCEA - startCEA : 0;
                    }
                }
                Tools.DebugLog($"RecalculateChargeEnergyAdded ChargingStateID:{ChargingStateID} sum:{sum}");
                UpdateChargeEnergyAdded(ChargingStateID, sum);
                UpdateChargePrice(ChargingStateID, true);
                updatedChargePrice = true;
            }
            return updatedChargePrice;
        }

        internal static double GetChargeEnergyAddedFromCharging(int ChargingID)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    charge_energy_added
FROM
    charging
WHERE
    id = @ChargingID", con))
                    {
                        cmd.Parameters.AddWithValue("@ChargingID", ChargingID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            return (double)dr[0];
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            return double.NaN;
        }

        internal bool GetCarName(out string car_name)
        {
            car_name = "";

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT display_name FROM cars where id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            car_name = dr[0].ToString();
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        internal bool GetABRP(out string ABRP_token, out int ABRP_mode)
        {
            ABRP_token = "";
            ABRP_mode = 0;

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT ABRP_token, ABRP_mode FROM cars where id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            ABRP_token = dr[0].ToString();
                            ABRP_mode = Convert.ToInt32(dr[1], Tools.ciEnUS);
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        internal bool GetSuCBingo(out string sucBingo_user, out string sucBingo_apiKey)
        {
            sucBingo_user = "";
            sucBingo_apiKey = "";

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT SuCBingo_user, SuCBingo_apiKey FROM cars where id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            sucBingo_user = dr[0].ToString();
                            sucBingo_apiKey = dr[1].ToString();
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        internal void UpdateEmptyChargeEnergy()
        {
            Tools.DebugLog("UpdateEmptyChargeEnergy()");
            Queue<int> emptyChargeEnergy = new Queue<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  id
FROM
  chargingstate
WHERE
  CarID=@CarID
  AND (charge_energy_added IS NULL OR charge_energy_added = 0)
  AND EndDate IS NOT NULL", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int id))
                            {
                                emptyChargeEnergy.Enqueue(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Tools.DebugLog($"Exception during UpdateEmptyChargeEnergy(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during UpdateEmptyChargeEnergy()");
            }
            foreach (int ID in emptyChargeEnergy)
            {
                UpdateChargeEnergyAdded(ID);
            }
        }

        internal void UpdateEmptyUnplugDate()
        {
            Tools.DebugLog("UpdateEmptyUnplugDate()");
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  id,
  EndDate
FROM
  chargingstate
WHERE
  CarID = @CarID
  AND UnplugDate IS NULL
  AND EndDate IS NOT NULL
  AND EndDate < (
    SELECT
      MAX(EndDate)
    FROM
      drivestate
    WHERE
      EndDate IS NOT NULL
  )", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int ChargingStateID)
                                && DateTime.TryParse(dr[1].ToString(), out DateTime UnplugDate))
                            {
                                FillEmptyUnplugDate(ChargingStateID, UnplugDate);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during UpdateEmptyUnplugDate(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during UpdateEmptyUnplugDate()");
            }
        }

        private void FillEmptyUnplugDate(int ChargingStateID, DateTime UnplugDate)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE 
  chargingstate 
SET 
  UnplugDate = @UnplugDate
WHERE 
  CarID = @CarID
  AND id = @ChargingStateID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        cmd.Parameters.AddWithValue("@UnplugDate", UnplugDate);
                        int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                        car.Log($"FillEmptyUnplugDate({ChargingStateID}): {rowsUpdated} rows updated");
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during DBHelper.FillEmptyUnplugDate(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.FillEmptyUnplugDate()");
            }
        }

        internal bool CombineChangingStatesAt(int sessionid)
        {
            bool doCombine = Tools.CombineChargingStates(); // use default
            // check if combine is disabled globally
            if (!doCombine)
            {
                Logfile.Log("CombineChargingStates disabled globally");
                Address addr = GetAddressFromChargingState(sessionid);
                // combine disabled, but check pos for special flag do combine
                if (addr != null && addr.specialFlags != null && addr.specialFlags.Count > 0 && addr.specialFlags.ContainsKey(Address.SpecialFlags.CombineChargingStates))
                {
                    Logfile.Log($"CombineChargingStates disabled globally, but enabled at POI '{addr.name}'");
                    doCombine = true;
                }
            }
            else
            {
                Address addr = GetAddressFromChargingState(sessionid);
                // check pos for special flag do not combine
                if (addr != null && addr.specialFlags != null && addr.specialFlags.Count > 0)
                {
                    // check if DoNotCombineChargingStates is enabled
                    if (addr.specialFlags.ContainsKey(Address.SpecialFlags.DoNotCombineChargingStates))
                    {
                        car.Log($"CombineChargingStates enabled globally, but disabled at POI '{addr.name}'");
                        doCombine = false;
                    }
                }
            }
            return doCombine;
        }

        internal void CombineChangingStates()
        {
            Tools.DebugLog("CombineChangingStates()");
            // find candidates to combine
            // car.Log("CombineChangingStates start");
            int t = Environment.TickCount;
            // find chargingstates with exactly the same odometer -> car did no move between charging states
            Queue<int> combineCandidates = FindCombineCandidates();
            foreach (int candidate in combineCandidates)
            {
                Tools.DebugLog($"FindCombineCandidates: {candidate}");

                // check if combine is disabled globally or locally
                if (!CombineChangingStatesAt(candidate))
                {
                    Logfile.Log($"CombineChangingStates: skip {candidate} CombineChangingStatesAt is false");
                    FixChargeEnergyAdded(candidate);
                    continue;
                }

                Queue<int> similarChargingStates = FindSimilarChargingStates(candidate);
                foreach (int similarChargingState in similarChargingStates)
                {
                    Tools.DebugLog($"FindSimilarChargingStates: {similarChargingState}");
                }
                if (similarChargingStates.Count > 0)
                {
                    // find max ID in similarChargingStates and candidate
                    int maxID = candidate;
                    foreach (int similarChargingState in similarChargingStates)
                    {
                        maxID = Math.Max(maxID, similarChargingState);
                    }
                    // find min ID in similarChargingStates and candidate
                    int minID = candidate;
                    foreach (int similarChargingState in similarChargingStates)
                    {
                        minID = Math.Min(minID, similarChargingState);
                    }
                    // build deletion list: all IDs from minID to maxID including minID excluding maxID
                    List<int> IDsToDelete = new List<int>();
                    if (candidate != maxID)
                    {
                        IDsToDelete.Add(candidate);
                    }
                    foreach (int similarChargingState in similarChargingStates)
                    {
                        if (similarChargingState != maxID)
                        {
                            IDsToDelete.Add(similarChargingState);
                        }
                    }
                    GetStartValuesFromChargingState(minID, out DateTime startDate, out int startdID, out int posID, out string _, out object meter_vehicle_kwh_start, out object meter_utility_kwh_start);
                    car.Log($"Combine charging state{(similarChargingStates.Count > 1 ? "s" : "")} {string.Join(", ", IDsToDelete)} into {maxID}");
                    Tools.DebugLog($"GetStartValuesFromChargingState: id:{minID} startDate:{startDate} startID:{startdID} posID:{posID}");
                    // update current charging state with startdate, startID, pos
                    UpdateChargingstate(maxID, startDate, startdID, meter_vehicle_kwh_start, meter_utility_kwh_start);
                    // update meter_*_kwh_sum in chargingstate
                    UpdateMeter_kWh_sum(maxID);
                    // delete all older charging states
                    foreach (int chargingState in IDsToDelete)
                    {
                        Tools.DebugLog($"delete combined chargingState id:{chargingState}");
                        DeleteChargingstate(chargingState);
                    }

                    // calculate chargingstate.charge_energy_added from endchargingid - startchargingid
                    bool updatedChargePrice = RecalculateChargeEnergyAdded(maxID);

                    // calculate charging price if per_kwh and/or per_minute and/or per_session is available
                    // but only if it's not updated by RecalculateChargeEnergyAdded
                    if (!updatedChargePrice)
                    {
                        UpdateChargePrice(maxID, true);
                    }

                    // update chargingsession stats
                    UpdateMaxChargerPower(maxID);
                }
            }
            car.Log($"CombineChangingStates took {Environment.TickCount - t}ms");
        }

        private void FixChargeEnergyAdded(int chagingStateID)
        {
            // interrupted charging sessions, eg "PV Überschuss" start with charge_energy_added > 0
            // this leads to wrong calculation of chargingstate.charge_energy_added

            // fix:
            // - find similar chargingstates
            // - if start charge_energy_added > 1 then:
            // check if predecessor chargingstate has similar end charge_energy_added
            // if yes then:
            // - recalculate charge_energy_added:
            //   charge_energy_added =
            //     chargingstate.endchargingid.charge_energy_added - chargingstate.startchargingid.charge_energy_added

            Tools.DebugLog($"FixChargeEnergyAdded({chagingStateID})");

            Queue<int> chargingstates = FindSimilarChargingStates(chagingStateID);

            foreach (int chargingstate in chargingstates.OrderBy(x => x))
            {
                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id,
    chargingstate.startdate,
    chargingstate.enddate,
    chargingstate.carid,
    chargingS.charge_energy_added,
    chargingE.charge_energy_added
FROM
    chargingstate
    JOIN charging chargingS ON chargingS.id = chargingstate.startchargingid
    JOIN charging chargingE ON chargingE.id = chargingstate.endchargingid
WHERE
    chargingstate.id = @chagingStateID
", con))
                        {
                            cmd.Parameters.AddWithValue("@chagingStateID", chargingstate);
//                            Tools.DebugLog(cmd);
                            MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                            if (dr.Read())
                            {
                                Tools.DebugLog($"FixChargeEnergyAdded({chagingStateID}) id:{dr[0]} startdate:{dr[1]} enddate:{dr[2]} carID:{dr[3]} startChargingChargeEnergyAdded:{dr[4]} endChargingChargeEnergyAdded:{dr[5]}");
                                if (int.TryParse(dr[0].ToString(), out int id) && double.TryParse(dr[4].ToString(), out double cea_S) && double.TryParse(dr[5].ToString(), out double cea_E) && cea_S > 1)
                                {
                                    Logfile.Log($"FixChargeEnergyAdded update {id} cea_S:{cea_S} cea_E:{cea_E} to cea {cea_E - cea_S}");
                                    UpdateChargeEnergyAdded(id, cea_E - cea_S);
                                    UpdateChargePrice(id, true);
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    car.CreateExceptionlessClient(ex).Submit();
                    Tools.DebugLog($"Exception in FixChargeEnergyAdded({chagingStateID}): {ex}");
                    Logfile.ExceptionWriter(ex, $"Exception in FixChargeEnergyAdded({chagingStateID})");
                }
            }
        }

        private void UpdateMeter_kWh_sum(int openChargingState)
        {
            try
            {
                Tools.DebugLog($"UpdateMeter_kWh_sum id:{openChargingState}");
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    meter_vehicle_kwh_sum = meter_vehicle_kwh_end - meter_vehicle_kwh_start,
    meter_utility_kwh_sum = meter_utility_kwh_end - meter_utility_kwh_start,
    cost_kwh_meter_invoice = meter_vehicle_kwh_end - meter_vehicle_kwh_start
WHERE
    id = @ChargingStateID
    AND CarID = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", openChargingState);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Tools.DebugLog($"Exception during UpdateMeter_kWh_sum(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during UpdateMeter_kWh_sum()");
            }
        }

        private Tuple<int, DateTime, DateTime> GetStartEndFromCharginState(int id)
        {
            Tuple<int, DateTime, DateTime> tuple = Tuple.Create(-1, DateTime.MinValue, DateTime.MinValue);
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  chargingstate.id,
  chargingstate.StartDate,
  chargingstate.EndDate
FROM
  chargingstate
WHERE
  chargingstate.CarId = @CarID
  AND chargingstate.id = @ChargingStateID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", id);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (DateTime.TryParse(dr[1].ToString(), out DateTime StartDate)
                                && DateTime.TryParse(dr[2].ToString(), out DateTime EndDate))
                            {
                                tuple = Tuple.Create(id, StartDate, EndDate);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Logfile.ExceptionWriter(ex, "GetStartEndFromCharginState");
                car.Log(ex.ToString());
            }

            return tuple;
        }

        internal async Task InsertTPMSAsync(int TireId, double pressure, DateTime dtFL)
        {
            try
            {
                string cacheKey = "TPMS_" + TireId + "_" + car.CarInDB;
                object cacheValue = MemoryCache.Default.Get(cacheKey);
                if (cacheValue != null)
                    return;

                MemoryCache.Default.Add(cacheKey, true, DateTime.Now.AddMinutes(2));

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    await con.OpenAsync();
                    using (MySqlCommand cmd = new MySqlCommand(@"insert TPMS (CarID, Datum, TireID, Pressure) values (@CarID, @Datum, @TireID, @Pressure)", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@Datum", dtFL);
                        cmd.Parameters.AddWithValue("@TireID", TireId);
                        cmd.Parameters.AddWithValue("@Pressure", pressure);
                        await cmd.ExecuteNonQueryAsync();
                    }
                }
            }
            catch (MySqlException ex)
            {
                if (ex.ErrorCode == -2147467259) // Duplicate entry
                    return;

                car.SendException2Exceptionless(ex);
                car.Log(ex.ToString());
            }
            catch (Exception ex)
            {
                car.SendException2Exceptionless(ex);
                car.Log(ex.ToString());
            }
        }

        private Queue<int> FindCombineCandidates()
        {
            Queue<int> combineCandidates = new Queue<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  chargingstate.id
FROM
  chargingstate,
  pos
WHERE
  chargingstate.pos = pos.id
  AND pos.CarID=@CarID
  AND chargingstate.fast_charger_brand <> 'Tesla'
GROUP BY
  pos.odometer
HAVING
  COUNT(chargingstate.id) > 1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int id))
                            {
                                combineCandidates.Enqueue(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during FindCombineCandidates(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during FindCombineCandidates()");
            }
            return combineCandidates;
        }

        internal void UpdateTeslaToken()
        {
            try
            {
                if (String.IsNullOrEmpty(car.webhelper.Tesla_token))
                {
                    car.CreateExeptionlessLog("Tesla Token", "Tesla Token EMPTY!!!", Exceptionless.Logging.LogLevel.Warn).Submit();
                    return;
                }

                car.Log("UpdateTeslaToken");

                string token = car.webhelper.Tesla_token;

                token = StringCipher.Encrypt(token);

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("update cars set tesla_token = @tesla_token, tesla_token_expire=@tesla_token_expire where id=@id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", car.CarInDB);
                        cmd.Parameters.AddWithValue("@tesla_token", token);
                        cmd.Parameters.AddWithValue("@tesla_token_expire", car.webhelper.nextTeslaTokenFromRefreshToken);
                        int done = SQLTracer.TraceNQ(cmd, out _);

                        car.Log("update tesla_token OK: " + done + " - " + car.webhelper.Tesla_token.Substring(0,20) + "xxxxxx");

                        car.CreateExeptionlessLog("Tesla Token", "Update Tesla Token OK", Exceptionless.Logging.LogLevel.Info).Submit();

                        car.ExternalLog("UpdateTeslaToken");
                        // car.Restart("Access Token updated", 0);
                    }
                }
            }
            catch (ThreadAbortException)
            {
                System.Diagnostics.Debug.WriteLine("Thread Stop!");
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                car.Log(ex.ToString());
            }
        }

        internal void WriteCarSettings()
        {
            if (car.CarInDB == 0) // used for tests
                return;

            try
            {
                car.Log("UpdateTeslaToken");
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("update cars set display_name=@display_name, Raven=@Raven, Wh_TR=@Wh_TR, DB_Wh_TR=@DB_Wh_TR, DB_Wh_TR_count=@DB_Wh_TR_count, car_type=@car_type, car_special_type=@car_special_type, car_trim_badging=@trim_badging, model_name=@model_name, Battery=@Battery, tasker_hash=@tasker_hash, vin=@vin, wheel_type=@wheel_type where id=@id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", car.CarInDB);
                        cmd.Parameters.AddWithValue("@Raven", car.Raven);
                        cmd.Parameters.AddWithValue("@Wh_TR", car.WhTR);
                        cmd.Parameters.AddWithValue("@DB_Wh_TR", car.DBWhTR);
                        cmd.Parameters.AddWithValue("@DB_Wh_TR_count", car.DBWhTRcount);
                        cmd.Parameters.AddWithValue("@car_type", car.CarType);
                        cmd.Parameters.AddWithValue("@car_special_type", car.CarSpecialType);
                        cmd.Parameters.AddWithValue("@trim_badging", car.TrimBadging);
                        cmd.Parameters.AddWithValue("@model_name", car.ModelName);
                        cmd.Parameters.AddWithValue("@Battery", car.Battery);
                        cmd.Parameters.AddWithValue("@display_name", car.DisplayName);
                        cmd.Parameters.AddWithValue("@tasker_hash", car.TaskerHash);
                        cmd.Parameters.AddWithValue("@vin", car.Vin);
                        cmd.Parameters.AddWithValue("@wheel_type", car.wheel_type);

                        int done = SQLTracer.TraceNQ(cmd, out _);

                        car.Log("update tesla_token OK: " + done);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        private static async Task AddCommandToDBAsync(string command)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();
                using (MySqlCommand cmd = new MySqlCommand("insert mothershipcommands (command) values (@command)", con))
                {
                    cmd.Parameters.AddWithValue("@command", command);
                    await cmd.ExecuteNonQueryAsync();
                }
            }
        }

        private static async Task GetMothershipCommandsFromDBAsync()
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();
                using (MySqlCommand cmd = new MySqlCommand("SELECT id, command FROM mothershipcommands", con))
                {
                    var dr = await cmd.ExecuteReaderAsync();
                    while (await dr.ReadAsync())
                    {
                        int id = Convert.ToInt32(dr["id"], Tools.ciDeDE);
                        string command = dr[1].ToString();
                        if (!mothershipCommands.ContainsKey(command))
                        {
                            mothershipCommands.Add(command, id);
                        }
                    }
                }
            }
        }

        internal void UpdateRefreshToken(string refresh_token)
        {
            try
            {
                if (refresh_token == null || refresh_token.Length < 20)
                {
                    car.Log("SKIP UpdateRefreshToken !!!");
                    return;
                }

                refresh_token = StringCipher.Encrypt(refresh_token);

                car.Log("UpdateRefreshToken");
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("update cars set refresh_token = @refresh_token where id=@id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", car.CarInDB);
                        cmd.Parameters.AddWithValue("@refresh_token", refresh_token);
                        int done = SQLTracer.TraceNQ(cmd, out _);

                        car.Log("UpdateRefreshToken OK: " + done + " - " + refresh_token.Substring(0, 20) + "xxxxxxxx");
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        internal void UpdateCarColumn(string column, string value)
        {
            try
            {
                car.Log($"Update {column} / Value: {value}");
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($"update cars set {column} = @value where id=@id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", car.CarInDB);
                        cmd.Parameters.AddWithValue("@value", value);
                        int done = SQLTracer.TraceNQ(cmd, out _);

                        //car.Log($"Update {column} OK: " + done + " - " + value);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        internal virtual void CleanPasswort()
        {
            try
            {
                if (CleanPasswortDone)
                {
                    return;
                }

                // car.Log("CleanPasswort");
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("update cars set tesla_password = '' where id=@id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", car.CarInDB);
                        int done = SQLTracer.TraceNQ(cmd, out _);

                        // car.Log("CleanPasswort OK: " + done);
                        CleanPasswortDone = true;
                    }
                }

            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        internal string GetFirmwareFromDate(DateTime dateTime)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("SELECT version FROM car_version where StartDate < @date and CarID=@CarID order by StartDate desc limit 1", con))
                {
                    cmd.Parameters.AddWithValue("@date", dateTime);
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        string version = dr[0].ToString();

                        if (version.Contains(" "))
                        {
                            version = version.Substring(0, version.IndexOf(" ", StringComparison.Ordinal));
                        }

                        return version;
                    }
                }
            }

            return "";
        }

        internal void CloseChargingStates()
        {
            DateTime dtstart = DateTime.UtcNow;
            // find open charging states (EndDate == NULL) order by oldest first
            Queue<int> openchargingstates = FindOpenChargingStates();

            // foreach open charging state (identified by id)
            foreach (int openChargingState in openchargingstates)
            {
                // close charging state with enddate, endID from max charging
                CloseChargingState(openChargingState);
                UpdateChargePrice(openChargingState);

                // if charging was interrupted, maybe combine it with the previous session
                if (CombineChangingStatesAt(openChargingState))
                {
                    // get pos.odometer from openChargingState
                    double odometer = GetOdometerFromChargingstate(openChargingState);
                    if (!double.IsNaN(odometer))
                    {
                        Tools.DebugLog($"openChargingState id:{openChargingState} odometer:{odometer}");
                        // find charging state(s) with identical pos.odometer
                        Queue<int> chargingStates = FindSimilarChargingStates(openChargingState);
                        foreach (int chargingState in chargingStates)
                        {
                            Tools.DebugLog($"FindSimilarChargingStates: {chargingState}:{odometer}");
                        }
                        // get startdate, startID, posID from oldest
                        if (chargingStates.Count > 0 && GetStartValuesFromChargingState(chargingStates.First(), out DateTime startDate, out int startdID, out int posID, out string _, out object meter_vehicle_kwh_start, out object meter_utility_kwh_start))
                        {
                            car.Log($"Combine charging states {string.Join(", ", chargingStates)} into {openChargingState}");
                            Tools.DebugLog($"GetStartValuesFromChargingState: id:{chargingStates.First()} startDate:{startDate} startID:{startdID} posID:{posID}");
                            // update current charging state with startdate, startID, pos
                            UpdateChargingstate(openChargingState, startDate, startdID, meter_vehicle_kwh_start, meter_utility_kwh_start, double.NegativeInfinity);
                            // update meter_*_kwh_sum in chargingstate
                            UpdateMeter_kWh_sum(openChargingState);
                            // delete all older charging states
                            foreach (int chargingState in chargingStates)
                            {
                                Tools.DebugLog($"delete combined chargingState id:{chargingState}");
                                DeleteChargingstate(chargingState);
                            }
                        }
                    }
                }
                // calculate chargingstate.charge_energy_added from endchargingid - startchargingid
                // this will also recalculate charge price
_ = RecalculateChargeEnergyAdded(openChargingState);

                // get tesla invoice for supercharger
                if (ChargingStateLocationIsSuC(openChargingState))
                {
                    _ = Task.Factory.StartNew(() =>
                    {
                        // The invoice is usually not available when the session ends. It can take
                        // minutes up to a few hours until Tesla has generated it, therefore retry
                        // until the invoice file for this charging state exists (#1752).
                        for (int retry = 0; retry < 12; retry++)
                        {
                            Thread.Sleep(600000 + random.Next(1000, 5000)); // sleep 10+rand minutes so that the invoice is ready
                            if (GetChargingHistoryV2Service.LoadLatest(car))
                            {
                                _ = GetChargingHistoryV2Service.SyncAll(car);
                                if (GetChargingHistoryV2Service.InvoiceForChargingStateExists(car, openChargingState))
                                {
                                    break;
                                }
                            }
                        }
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }

            car.CurrentJSON.current_charging = false;
            car.CurrentJSON.current_charger_power = 0;
            car.CurrentJSON.current_charger_voltage = 0;
            car.CurrentJSON.current_charger_phases = 0;
            car.CurrentJSON.current_charger_actual_current = 0;
            car.CurrentJSON.current_charge_current_request = 0;
            car.CurrentJSON.current_charge_rate_km = 0;
            car.CurrentJSON.current_charger_actual_current_calc = 0;
            car.CurrentJSON.current_charger_phases_calc = 0;
            car.CurrentJSON.current_charger_power_calc_w = 0;

            UpdateMaxChargerPower();

            // As charging point name is depending on the max charger power, it will be updated after "MaxChargerPower" was computed
            car.webhelper.UpdateLastChargingAdress();

            DateTime dtend = DateTime.UtcNow;
            TimeSpan ts = dtend - dtstart;
            Tools.DebugLog($"CloseChargingStates took {ts.TotalMilliseconds}ms");
            if (ts.TotalMilliseconds > 1000)
            {
                car.Log($"CloseChargingStates took {ts.TotalMilliseconds}ms");
            }
        }

        private void GetChargeCostDataFromReference(
            int ChargingStateID,
            ref string ref_cost_currency,
            ref double ref_cost_per_kwh,
            ref bool ref_cost_per_kwh_found,
            ref double ref_cost_per_minute,
            ref bool ref_cost_per_minute_found,
            ref double ref_cost_per_session,
            ref bool ref_cost_per_session_found
            )
        {
            if (car.HasFreeSuC() && ChargingStateLocationIsSuC(ChargingStateID))
            {
                ref_cost_per_kwh = 0.0;
                ref_cost_per_kwh_found = true;
                ref_cost_per_minute = 0.0;
                ref_cost_per_minute_found = true;
                ref_cost_per_session = 0.0;
                ref_cost_per_session_found = true;
            }
            else
            {
                // get addr for chargingstate.pos
                Address addr = GetAddressFromChargingState(ChargingStateID);
                if (addr != null && addr.specialFlags != null && addr.specialFlags.Count > 0)
                {
                    // check if +ccp is enabled
                    if (addr.specialFlags.ContainsKey(Address.SpecialFlags.CopyChargePrice))
                    {
                        car.Log($"CopyChargePrice enabled for '{addr.name}'");
                        // find reference charge session for addr
                        int refChargingState = FindReferenceChargingState(ChargingStateID, addr.name, out ref_cost_currency, out ref_cost_per_kwh, out ref_cost_per_kwh_found, out ref_cost_per_session, out ref_cost_per_session_found, out ref_cost_per_minute, out ref_cost_per_minute_found);
                        // if exists, copy curreny, per_kwh, per_minute, per_session to current charging state
                        if (refChargingState != int.MinValue)
                        {
                            car.Log($"CopyChargePrice: reference charging session found for '{addr.name}', ID {refChargingState} - cost_per_kwh:{ref_cost_per_kwh} cost_per_session:{ref_cost_per_session} cost_per_minute:{ref_cost_per_minute}");
                        }
                    }
                }
            }
        }

        internal bool ChargingStateLocationIsSuC(int ChargingStateID)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  chargingstate.fast_charger_brand,
  chargingstate.fast_charger_type,
  pos.address
FROM
  chargingstate
LEFT JOIN pos ON chargingstate.pos = pos.id
WHERE
  chargingstate.CarID = @CarID
  AND chargingstate.id = @referenceID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@referenceID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            // fast_charger_brand/fast_charger_type are empty for Fleet API users (#1752)
                            bool isSuC = dr[0] != DBNull.Value && dr[1] != DBNull.Value
                                && dr[0].ToString().Equals("Tesla", StringComparison.Ordinal)
                                && (dr[1].ToString().Equals("Tesla", StringComparison.Ordinal) || dr[1].ToString().Equals("Combo", StringComparison.Ordinal));
                            // fallback: Supercharger geofence address, prefix is set in Geofence.cs (#1752)
                            if (!isSuC && dr[2] != DBNull.Value)
                            {
                                isSuC = dr[2].ToString().IndexOf("Supercharger", StringComparison.OrdinalIgnoreCase) >= 0;
                            }
                            if (isSuC)
                            {
                                Tools.DebugLog("ChargingStateLocationIsSuC: true");
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during DBHelper.ChargingStateLocationIsSuC(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.ChargingStateLocationIsSuC()");
            }
            Tools.DebugLog("ChargingStateLocationIsSuC: false");
            return false;
        }

        internal void UpdateChargePrice(int ChargingStateID, bool fromID = false)
        {
            string ref_cost_currency = string.Empty;
            double ref_cost_per_kwh = double.NaN;
            bool ref_cost_per_kwh_found = false;
            double ref_cost_per_minute = double.NaN;
            bool ref_cost_per_minute_found = false;
            double ref_cost_per_session = double.NaN;
            bool ref_cost_per_session_found = false;
            bool freeSuC = false;
            if (fromID)
            {
                GetChargeCostDataFromID(
                    ChargingStateID,
                    ref ref_cost_currency,
                    ref ref_cost_per_kwh,
                    ref ref_cost_per_kwh_found,
                    ref ref_cost_per_minute,
                    ref ref_cost_per_minute_found,
                    ref ref_cost_per_session,
                    ref ref_cost_per_session_found,
                    ref freeSuC
                    );
            }
            else
            {
                GetChargeCostDataFromReference(
                    ChargingStateID,
                    ref ref_cost_currency,
                    ref ref_cost_per_kwh,
                    ref ref_cost_per_kwh_found,
                    ref ref_cost_per_minute,
                    ref ref_cost_per_minute_found,
                    ref ref_cost_per_session,
                    ref ref_cost_per_session_found);
            }
            UpdateChargePrice(
                ChargingStateID,
                ref_cost_currency,
                ref_cost_per_kwh,
                ref_cost_per_kwh_found,
                ref_cost_per_minute,
                ref_cost_per_minute_found,
                ref_cost_per_session,
                ref_cost_per_session_found,
                freeSuC);
        }

        private void UpdateChargePrice(
            int ChargingStateID,
            string ref_cost_currency,
            double ref_cost_per_kwh,
            bool ref_cost_per_kwh_found,
            double ref_cost_per_minute,
            bool ref_cost_per_minute_found,
            double ref_cost_per_session,
            bool ref_cost_per_session_found,
            bool freeSuC)
        {
            if (freeSuC)
            {
                // do not recalculate cost_total
                // GetChargingHistoryV2Service will set the correct values
                // for cost_total (0.0) and cost_freesuc_savings_total
                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_total = @cost_total
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                        {
                            cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                            cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                            cmd.Parameters.AddWithValue("@cost_total", (double)0.0);
                            int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                            car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_total 0.0 (freeSuC and/or charging credits)");
                        }
                    }
                }
                catch (Exception ex)
                {
                    car.CreateExceptionlessClient(ex).Submit();

                    Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                    Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                }
            }
            else if (ref_cost_per_kwh_found || ref_cost_per_minute_found || ref_cost_per_session_found)
            {
                double cost_total = double.NaN;
                double charge_energy_added = double.NaN;
                DateTime startDate = DateTime.MinValue;
                DateTime endDate = DateTime.MinValue;

                // read values from ChargingStateID
                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    case when cost_kwh_meter_invoice is not null then cost_kwh_meter_invoice else charge_energy_added end,
    startdate,
    enddate
FROM
    chargingstate
WHERE
    CarID = @CarID
    AND id = @referenceID", con))
                        {
                            cmd.Parameters.Add("@CarID", MySqlDbType.UByte).Value = car.CarInDB;
                            cmd.Parameters.Add("@referenceID", MySqlDbType.Int32).Value = ChargingStateID;
                            MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                            if (dr.Read() && dr[0] != DBNull.Value)
                            {
                                if (double.TryParse(dr[0].ToString(), out charge_energy_added)
                                    && DateTime.TryParse(dr[1].ToString(), out startDate)
                                    && DateTime.TryParse(dr[2].ToString(), out endDate))
                                {
                                    cost_total = 0.0;
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    car.CreateExceptionlessClient(ex).Submit();

                    Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                    Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                }

                // calculate and update cost_per_kwh
                if (ref_cost_per_kwh_found)
                {
                    car.Log($"UpdateChargePrice id:{ChargingStateID} cost_per_kwh:{charge_energy_added}kWh * {ref_cost_per_kwh}{ref_cost_currency} = {ref_cost_per_kwh * charge_energy_added}");
                    if (!double.IsNaN(cost_total))
                    {
                        cost_total += ref_cost_per_kwh * charge_energy_added;
                    }
                    else
                    {
                        cost_total = ref_cost_per_kwh * charge_energy_added;
                    }
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_per_kwh = @cost_per_kwh
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                                cmd.Parameters.AddWithValue("@cost_per_kwh", ref_cost_per_kwh);
                                int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_per_kwh {ref_cost_per_kwh}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();

                        Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                        Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                    }
                }

                // calculate and update cost_per_minute
                if (ref_cost_per_minute_found)
                {
                    double duration = (endDate - startDate).TotalMinutes;
                    car.Log($"UpdateChargePrice id:{ChargingStateID} cost_per_minute:{duration}min * {ref_cost_per_minute}{ref_cost_currency} = {ref_cost_per_minute * duration}");
                    if (!double.IsNaN(cost_total))
                    {
                        cost_total += ref_cost_per_minute * duration;
                    }
                    else
                    {
                        cost_total = ref_cost_per_minute * duration;
                    }
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_per_minute = @cost_per_minute
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                                cmd.Parameters.AddWithValue("@cost_per_minute", ref_cost_per_minute);
                                int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_per_minute {ref_cost_per_minute}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();

                        Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                        Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                    }
                }

                // calculate and update cost_per_session
                if (ref_cost_per_session_found)
                {
                    car.Log($"UpdateChargePrice id:{ChargingStateID} cost_per_session:{ref_cost_per_session}{ref_cost_currency}");
                    if (!double.IsNaN(cost_total))
                    {
                        cost_total += ref_cost_per_session;
                    }
                    else
                    {
                        cost_total = ref_cost_per_session;
                    }
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_per_session = @cost_per_session
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                                cmd.Parameters.AddWithValue("@cost_per_session", ref_cost_per_session);
                                int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_per_session {ref_cost_per_session}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();

                        Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                        Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                    }
                }

                // update cost_total
                if (!double.IsNaN(cost_total))
                {
                    car.Log($"UpdateChargePrice id:{ChargingStateID} cost_total:{cost_total}{ref_cost_currency}");
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_total = @cost_total
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                                cmd.Parameters.AddWithValue("@cost_total", cost_total);
                                int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_total {cost_total}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();

                        Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                        Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                    }
                }

                // update cost_currency
                if (!string.IsNullOrEmpty(ref_cost_currency))
                {
                    car.Log($"UpdateChargePrice id:{ChargingStateID} cost_currency:{ref_cost_currency}");
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    cost_currency = @cost_currency
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                                cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                                cmd.Parameters.AddWithValue("@cost_currency", ref_cost_currency);
                                int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                car.Log($"UpdateChargePrice: {rowsUpdated} rows updated to cost_currency {ref_cost_currency}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).AddObject(ref_cost_currency, "ref_cost_currency").Submit();

                        Tools.DebugLog($"Exception during DBHelper.UpdateChargePrice(): {ex}");
                        Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargePrice()");
                    }
                }
            }
            else
            {
                Tools.DebugLog($"UpdateChargePrice: nothing to do ref_cost_per_kwh_found:{ref_cost_per_kwh_found} ref_cost_per_minute_found:{ref_cost_per_minute_found} ref_cost_per_session_found:{ref_cost_per_session_found}");
            }
        }

        internal void UpdateUnplugDate()
        {
            int ChargingStateID = GetMaxChargingstateId(out _, out _, out DateTime unplugDate, out DateTime EndDate);
            if (unplugDate == DateTime.MinValue && EndDate != DateTime.MinValue)
            {
                // UnplugDate is unset, so update it!
                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    unplugdate = @EndDate
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                        {
                            cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                            cmd.Parameters.AddWithValue("@EndDate", EndDate);
                            cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                            int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                            car.Log($"UpdateUnplugDate({ChargingStateID}): {rowsUpdated} rows updated to EndDate {EndDate}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    car.CreateExceptionlessClient(ex).Submit();

                    Tools.DebugLog($"Exception during DBHelper.UpdateUnplugDate(): {ex}");
                    Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateUnplugDate()");
                }
            }
        }

        private void UpdateChargeEnergyAdded(int ChargingStateID, double charge_energy_added)
        {
            try
            {
                if (Double.IsNaN(charge_energy_added))
                {
                    return;
                }

                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    charge_energy_added = @charge_energy_added
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@charge_energy_added", charge_energy_added);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                        car.Log($"UpdateChargeEnergyAdded({ChargingStateID}): {rowsUpdated} rows updated to charge_energy_added {charge_energy_added}");
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during DBHelper.UpdateChargeEnergyAdded(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargeEnergyAdded()");
            }
        }

        private void UpdateChargeEnergyAdded(int ChargingStateID)
        {
            double charge_energy_added = 0.0;
            bool charge_energy_added_found = false;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    charging.charge_energy_added
FROM
    charging
WHERE
    charging.CarId = @CarID
    AND charging.id >=(
        SELECT
            StartChargingID
        FROM
            chargingstate
        WHERE
            id = @ChargingStateID
    ) AND charging.id <=(
        SELECT
        EndChargingID
        FROM
            chargingstate
        WHERE
            id = @ChargingStateID
    )
ORDER BY
    id ASC", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        double last_charge_energy_added = 0.0;
                        while (dr.Read())
                        {
                            if (double.TryParse(dr[0].ToString(), out double new_charge_energy_added))
                            {
                                if (new_charge_energy_added < last_charge_energy_added)
                                {
                                    Tools.DebugLog($"UpdateChargeEnergyAdded c_e_a dropped from {last_charge_energy_added} to {new_charge_energy_added}");
                                    charge_energy_added += last_charge_energy_added;
                                }
                                last_charge_energy_added = new_charge_energy_added;
                            }
                        }
                        charge_energy_added += last_charge_energy_added;
                        charge_energy_added_found = true;
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Logfile.ExceptionWriter(ex, "UpdateChargeEnergyAdded");
                car.Log(ex.ToString());
            }

            if (charge_energy_added_found)
            {
                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    charge_energy_added = @charge_energy_added
WHERE
    CarID = @CarID
    AND id = @ChargingStateID", con))
                        {
                            cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                            cmd.Parameters.AddWithValue("@charge_energy_added", charge_energy_added);
                            cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                            int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                            car.Log($"UpdateChargeEnergyAdded({ChargingStateID}): {rowsUpdated} rows updated to charge_energy_added {charge_energy_added}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    car.CreateExceptionlessClient(ex).Submit();

                    Tools.DebugLog($"Exception during DBHelper.UpdateChargeEnergyAdded(): {ex}");
                    Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargeEnergyAdded()");
                }
            }
            else
            {
                Tools.DebugLog($"UpdateChargeEnergyAdded error - could not calculate charge_energy_added for ID {ChargingStateID}");
            }
            RecalculateChargeEnergyAdded(ChargingStateID);
        }

        private int FindReferenceChargingState(int ChargingStateID, string name, out string ref_cost_currency, out double ref_cost_per_kwh, out bool ref_cost_per_kwh_found, out double ref_cost_per_session, out bool ref_cost_per_session_found, out double ref_cost_per_minute, out bool ref_cost_per_minute_found)
        {
            int referenceID = int.MinValue;
            ref_cost_currency = string.Empty;
            ref_cost_per_kwh = double.NaN;
            ref_cost_per_kwh_found = false;
            ref_cost_per_minute = double.NaN;
            ref_cost_per_minute_found = false;
            ref_cost_per_session = double.NaN;
            ref_cost_per_session_found = false;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id, 
    chargingstate.cost_currency,
    chargingstate.cost_per_kwh,
    chargingstate.cost_per_session,
    chargingstate.cost_per_minute
FROM
    chargingstate,
    pos  
WHERE
    chargingstate.pos = pos.id
    AND pos.address = @addr
    AND chargingstate.cost_total IS NOT NULL
    AND TIMESTAMPDIFF(MINUTE, chargingstate.StartDate, chargingstate.EndDate) > 3
    AND chargingstate.EndChargingID - chargingstate.StartChargingID > 4
    AND chargingstate.CarID = @CarID
    AND chargingstate.ID <= @ChargingStateID
ORDER BY
    id DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@addr", name);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            _ = int.TryParse(dr[0].ToString(), out referenceID);
                            if (dr[1] != DBNull.Value)
                            {
                                ref_cost_currency = dr.GetString(1);
                            }
                            if (double.TryParse(dr[2].ToString(), out ref_cost_per_kwh))
                            {
                                ref_cost_per_kwh_found = true;
                            }
                            if (double.TryParse(dr[3].ToString(), out ref_cost_per_session))
                            {
                                ref_cost_per_session_found = true;
                            }
                            if (double.TryParse(dr[4].ToString(), out ref_cost_per_minute))
                            {
                                ref_cost_per_minute_found = true;
                            }
                            Tools.DebugLog($"FindReferenceChargingState({ChargingStateID}, {name}) id:{dr[0]} currency:{dr[1]} cost_per_kwh:{dr[2]} cost_per_session:{dr[3]} cost_per_minute:{dr[4]}");
                        }
                        else
                        {
                            Tools.DebugLog("FindReferenceChargingState dr.read failed");
                        }
                        con.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during FindReferenceChargingState(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during FindReferenceChargingState()");
            }
            return referenceID;
        }

        private int GetChargeCostDataFromID(
            int ChargingStateID,
            ref string ref_cost_currency,
            ref double ref_cost_per_kwh,
            ref bool ref_cost_per_kwh_found,
            ref double ref_cost_per_minute,
            ref bool ref_cost_per_minute_found,
            ref double ref_cost_per_session,
            ref bool ref_cost_per_session_found,
            ref bool freeSuC
            )
        {
            int referenceID = int.MinValue;
            ref_cost_currency = string.Empty;
            ref_cost_per_kwh = double.NaN;
            ref_cost_per_kwh_found = false;
            ref_cost_per_minute = double.NaN;
            ref_cost_per_minute_found = false;
            ref_cost_per_session = double.NaN;
            ref_cost_per_session_found = false;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id, 
    chargingstate.cost_currency,
    chargingstate.cost_per_kwh,
    chargingstate.cost_per_session,
    chargingstate.cost_per_minute,
    chargingstate.cost_freesuc_savings_total
FROM
    chargingstate
WHERE
    chargingstate.CarID = @CarID
    AND chargingstate.ID = @ChargingStateID
", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            _ = int.TryParse(dr[0].ToString(), out referenceID);
                            if (dr[1] != DBNull.Value)
                            {
                                ref_cost_currency = dr.GetString(1);
                            }
                            if (double.TryParse(dr[2].ToString(), out ref_cost_per_kwh))
                            {
                                ref_cost_per_kwh_found = true;
                            }
                            if (double.TryParse(dr[3].ToString(), out ref_cost_per_session))
                            {
                                ref_cost_per_session_found = true;
                            }
                            if (double.TryParse(dr[4].ToString(), out ref_cost_per_minute))
                            {
                                ref_cost_per_minute_found = true;
                            }
                            if (double.TryParse(dr[5].ToString(), out double cost_freesuc_savings_total)
                                && cost_freesuc_savings_total > 0
                                )
                            {
                                Tools.DebugLog($"cost_freesuc_savings_total:{cost_freesuc_savings_total} --> freeSuC");
                                freeSuC = true;
                            }
                            Tools.DebugLog($"GetChargeCostDataFromID raw    {ChargingStateID}, id:{dr[0]} currency:{dr[1]} cost_per_kwh:{dr[2]} cost_per_session:{dr[3]} cost_per_minute:{dr[4]}");
                            Tools.DebugLog($"GetChargeCostDataFromID parsed {ChargingStateID}, id:{referenceID} currency:{ref_cost_currency} cost_per_kwh:{ref_cost_per_kwh} cost_per_session:{ref_cost_per_session} cost_per_minute:{ref_cost_per_minute}");
                            Tools.DebugLog($"GetChargeCostDataFromID bool   {ChargingStateID}, id:{referenceID} ref_cost_per_kwh_found:{ref_cost_per_kwh_found} ref_cost_per_session_found:{ref_cost_per_session_found} ref_cost_per_minute_found:{ref_cost_per_minute_found}");
                        }
                        else
                        {
                            Tools.DebugLog("GetChargeCostDataFromID dr.read failed");
                        }
                        con.Close();
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during GetChargeCostDataFromID(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during GetChargeCostDataFromID()");
            }
            return referenceID;
        }

        internal static bool GetStartValuesFromChargingState(int ChargingStateID, out DateTime startDate, out int startChargingID, out int posID, out string posName, out object meter_vehicle_kwh_start, out object meter_utility_kwh_start)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.StartDate,
    chargingstate.StartChargingID,
    chargingstate.pos,
    pos.address,
    chargingstate.meter_vehicle_kwh_start,
    chargingstate.meter_utility_kwh_start
FROM
    chargingstate
JOIN
    pos ON chargingstate.pos = pos.id
WHERE
    chargingstate.id = @ChargingStateID", con))
                    {
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read()
                            && dr[0] != DBNull.Value
                            && dr[1] != DBNull.Value
                            && dr[2] != DBNull.Value
                            && dr[3] != DBNull.Value
                            )
                        {
                            if (DateTime.TryParse(dr[0].ToString(), out startDate)
                                && int.TryParse(dr[1].ToString(), out startChargingID)
                                && int.TryParse(dr[2].ToString(), out posID)
                                )
                            {
                                posName = dr[3].ToString();
                                meter_vehicle_kwh_start = dr[4];
                                meter_utility_kwh_start = dr[5];
                                Tools.DebugLog($"GetStartValuesFromChargingState -> ChargingStateID:{ChargingStateID} startDate:{startDate} startdID:{startChargingID} posID:{posID} posName:{posName} meter_vehicle_kwh_start:{meter_vehicle_kwh_start} meter_utility_kwh_start:{meter_utility_kwh_start}");
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Tools.DebugLog($"Exception during GetStartValuesFromChargingState(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during GetStartValuesFromChargingState()");
            }
            startDate = DateTime.MinValue;
            startChargingID = int.MinValue;
            posID = int.MinValue;
            posName = string.Empty;
            meter_vehicle_kwh_start = DBNull.Value;
            meter_utility_kwh_start = DBNull.Value;
            return false;
        }

        private double GetOdometerFromChargingstate(int openChargingState)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    pos.odometer
FROM
    chargingstate,
    pos
WHERE
    pos.CarID = @CarID
    AND chargingstate.id = @ChargingStateID
    AND chargingstate.Pos = pos.id", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", openChargingState);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (double.TryParse(dr[0].ToString(), out double odometer))
                            {
                                return odometer;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during CloseChargingState(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during CloseChargingState()");
            }
            return double.NaN;
        }

        private Queue<int> FindOpenChargingStates()
        {
            Queue<int> openChargingStates = new Queue<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    chargingstate
WHERE
    CarID = @CarID
    AND EndDate IS NULL
ORDER BY
    StartDate ASC", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int id))
                            {
                                openChargingStates.Enqueue(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during FindOpenChargingStates(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during FindOpenChargingStates()");
            }
            return openChargingStates;
        }

        private Queue<int> FindSimilarChargingStates(int referenceID)
        {
            Queue<int> chargingStates = new Queue<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id
FROM
    chargingstate,
    pos
WHERE
    chargingstate.CarID = @CarID
    AND chargingstate.Pos = pos.id
    AND chargingstate.id <> @referenceID
    AND pos.odometer =(
        SELECT
            pos.odometer
        FROM
            chargingstate,
            pos
        WHERE
            pos.CarID = @CarID
            AND chargingstate.id = @referenceID
            AND chargingstate.Pos = pos.id
    ) AND chargingstate.conn_charge_cable =(
        SELECT
            conn_charge_cable
        FROM
            chargingstate
        WHERE
            chargingstate.CarID = @CarID
            AND id = @referenceID
    ) AND chargingstate.fast_charger_type =(
        SELECT
            fast_charger_type
        FROM
            chargingstate
        WHERE
            chargingstate.CarID = @CarID
            AND id = @referenceID
    )  AND chargingstate.wheel_type =(
        SELECT
            wheel_type
        FROM
            chargingstate
        WHERE
            chargingstate.CarID = @CarID
            AND id = @referenceID
    )
ORDER BY
    chargingstate.id ASC", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@referenceID", referenceID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int id))
                            {
                                chargingStates.Enqueue(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during FindChargingStatesByOdometer(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during FindChargingStatesByOdometer()");
            }
            return chargingStates;
        }

        public void UpdateMaxChargerPower()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    StartChargingID,
    EndChargingID
FROM
    chargingstate
WHERE
    CarID = @CarID
ORDER BY
    id DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            int id = Convert.ToInt32(dr["id"], Tools.ciEnUS);
                            int StartChargingID = Convert.ToInt32(dr["StartChargingID"], Tools.ciEnUS);
                            int EndChargingID = Convert.ToInt32(dr["EndChargingID"], Tools.ciEnUS);

                            UpdateMaxChargerPower(id, StartChargingID, EndChargingID);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                car.Log(ex.Message);
            }
        }

        public void UpdateMaxChargerPower(int chargingstateid)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    StartChargingID,
    EndChargingID
FROM
    chargingstate
WHERE
    CarID=@CarID
    AND id=@id
ORDER BY
    id DESC", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@id", chargingstateid);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            int id = Convert.ToInt32(dr["id"], Tools.ciEnUS);
                            int StartChargingID = Convert.ToInt32(dr["StartChargingID"], Tools.ciEnUS);
                            int EndChargingID = Convert.ToInt32(dr["EndChargingID"], Tools.ciEnUS);

                            UpdateMaxChargerPower(id, StartChargingID, EndChargingID);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                car.Log(ex.Message);
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        internal static bool IndexExists(string index, string table)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    *
FROM
    information_schema.statistics
WHERE
    TABLE_SCHEMA = '{Database}'
    AND table_name = '{table}'
    AND INDEX_NAME ='{index}'", con))
                {
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void UpdateMaxChargerPower(int id, int startChargingID, int endChargingID)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(charger_power)
FROM
    charging
WHERE
    id >= @startChargingID
    AND id <= @endChargingID
    AND CarID = @CarID", con))
                {
                    cmd.Parameters.AddWithValue("@startChargingID", startChargingID);
                    cmd.Parameters.AddWithValue("@endChargingID", endChargingID);
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        if (dr[0] != DBNull.Value)
                        {
                            int max_charger_power = Convert.ToInt32(dr[0], Tools.ciEnUS);
                            ExecuteSQLQuery($@"
UPDATE
    chargingstate
SET
    max_charger_power = {max_charger_power}
WHERE
    id = {id}");
                        }
                    }
                }
            }
        }

        internal void GetEconomy_Wh_km(WebHelper wh)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    COUNT(*) AS anz,
    ROUND(charging_End.charge_energy_added / (charging_End.ideal_battery_range_km - charging.ideal_battery_range_km), 3) AS economy_Wh_km
FROM
    charging
INNER JOIN
    chargingstate
ON
    charging.id = chargingstate.StartChargingID
LEFT OUTER JOIN
    charging AS charging_End
ON
    chargingstate.EndChargingID = charging_End.id
WHERE
    TIMESTAMPDIFF(MINUTE, chargingstate.StartDate, chargingstate.EndDate) > 100
    AND chargingstate.EndChargingID - chargingstate.StartChargingID > 4
    AND charging_End.battery_level <= 90
    AND chargingstate.CarID = @CarID
    AND charging_End.charge_energy_added > 5
GROUP BY
    economy_Wh_km
ORDER BY
    anz DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            int anz = Convert.ToInt32(dr["anz"], Tools.ciEnUS);
                            double wh_km = (double)dr["economy_Wh_km"];

                            car.Log($"Economy from DB: {wh_km} Wh/km - count: {anz}");

                            wh.car.DBWhTR = wh_km;
                            wh.car.DBWhTRcount = anz;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                car.Log(ex.ToString());
            }
        }

        internal double GetLatestOdometer()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    EndKm
FROM
    trip
WHERE
    CarID = @carid
ORDER BY
    StartDate DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            return (double)dr[0];
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Logfile.ExceptionWriter(ex, "getLatestOdometer");
            }

            return 0;
        }

        internal static void UpdateAllChargingMaxPower()
        {
            Tools.DebugLog("UpdateAllChargingMaxPower()");
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    StartChargingID,
    EndChargingID,
    CarId
FROM
    chargingstate
WHERE
    max_charger_power IS NULL", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            int id = Convert.ToInt32(dr["id"], Tools.ciEnUS);
                            int StartChargingID = Convert.ToInt32(dr["StartChargingID"], Tools.ciEnUS);
                            int EndChargingID = Convert.ToInt32(dr["EndChargingID"], Tools.ciEnUS);
                            int carid = dr["CarId"] as Int32? ?? 1;

                            Car c = Car.GetCarByID(carid);
                            if (c != null)
                            {
                                c.DbHelper.UpdateMaxChargerPower(id, StartChargingID, EndChargingID);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Logfile.Log(ex.Message);
            }
        }

        internal void GetLastTrip()
        {
            try
            {
                // Start from empty trip data so stale values (e.g. from a short/ghost trip)
                // never survive when a column is NULL or no valid trip exists.
                car.CurrentJSON.current_trip_start = DateTime.MinValue;
                car.CurrentJSON.current_trip_end = DateTime.MinValue;
                car.CurrentJSON.current_trip_km_start = 0;
                car.CurrentJSON.current_trip_km_end = 0;
                car.CurrentJSON.current_trip_max_speed = 0;
                car.CurrentJSON.current_trip_max_power = 0;
                car.CurrentJSON.current_trip_start_range = 0;
                car.CurrentJSON.current_trip_end_range = 0;

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    *
FROM
    trip
WHERE
    CarID = @carid
ORDER BY
    StartDate DESC
LIMIT 1", con)
                    {
                        CommandTimeout = 6000
                    })
                    {
                        cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);

                        if (dr.Read())
                        {
                            car.CurrentJSON.current_trip_start = (DateTime)dr["StartDate"];
                            car.CurrentJSON.current_trip_end = (DateTime)dr["EndDate"];

                            if (dr["StartKm"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_km_start = Convert.ToDouble(dr["StartKm"], Tools.ciEnUS);
                            }

                            if (dr["EndKm"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_km_end = Convert.ToDouble(dr["EndKm"], Tools.ciEnUS);
                            }

                            if (dr["speed_max"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_max_speed = Convert.ToDouble(dr["speed_max"], Tools.ciEnUS);
                            }

                            if (dr["power_max"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_max_power = Convert.ToDouble(dr["power_max"], Tools.ciEnUS);
                            }

                            if (dr["StartRange"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_start_range = Convert.ToDouble(dr["StartRange"], Tools.ciEnUS);
                            }

                            if (dr["EndRange"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_trip_end_range = Convert.ToDouble(dr["EndRange"], Tools.ciEnUS);
                            }
                        }
                        dr.Close();
                    }

                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    ideal_battery_range_km,
    battery_range_km,
    battery_level,
    lat,
    lng
FROM
    pos
WHERE
    CarID = @CarID
ORDER BY
    id DESC
LIMIT 1", con)
                    {
                        CommandTimeout = 6000
                    })
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr["ideal_battery_range_km"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_ideal_battery_range_km = Convert.ToDouble(dr["ideal_battery_range_km"], Tools.ciEnUS);
                            }

                            if (dr["battery_range_km"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_battery_range_km = Convert.ToDouble(dr["battery_range_km"], Tools.ciEnUS);
                            }

                            if (dr["battery_level"] != DBNull.Value)
                            {
                                car.CurrentJSON.current_battery_level = Convert.ToDouble(dr["battery_level"], Tools.ciEnUS);
                            }

                            if (dr["lat"] != DBNull.Value)
                            {
                                car.CurrentJSON.SetLatitude(Convert.ToDouble(dr["lat"], Tools.ciEnUS));
                            }

                            if (dr["lng"] != DBNull.Value)
                            {
                                car.CurrentJSON.SetLongitude(Convert.ToDouble(dr["lng"], Tools.ciEnUS));
                            }
                        }
                        dr.Close();
                    }

                    car.CurrentJSON.CreateCurrentJSON();
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                car.Log(ex.ToString());
            }
        }

        public async Task StartChargingStateAsync(WebHelper wh)
        {
            object meter_vehicle_kwh_start = DBNull.Value;
            object meter_utility_kwh_start = DBNull.Value;

            ElectricityMeterBase v = null;
            try
            {
                if (wh != null && !wh.fast_charger_present)
                {
                    v = ElectricityMeterBase.Instance(wh.car);
                    if (v != null)
                    {
                        meter_vehicle_kwh_start = v.GetVehicleMeterReading_kWh();
                        meter_utility_kwh_start = v.GetUtilityMeterReading_kWh();

                        car.Log("Meter: " + v.ToString());
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Logfile.Log(ex.ToString());
            }

            int posid = GetMaxPosid();

            if (car.FleetAPI)
            {
                await car.webhelper.IsChargingAsync(); // insert a charging row in DB
                UpdatePosFromCurrentJSON(posid);
            }

            bool fast_charger_present = wh.fast_charger_present;
            if (car.telemetryParser?.dcCharging == true)
                fast_charger_present = true;

            int chargeID = GetMaxChargeid(out DateTime chargeStart, out double? _);
            long chargingstateid = 0;
            if (wh != null)
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    chargingstate(
        CarID,
        StartDate,
        Pos,
        StartChargingID,
        fast_charger_brand,
        fast_charger_type,
        conn_charge_cable,
        fast_charger_present,
        meter_vehicle_kwh_start,
        meter_utility_kwh_start,
        wheel_type
    )
VALUES(
    @CarID,
    @StartDate,
    @Pos,
    @StartChargingID,
    @fast_charger_brand,
    @fast_charger_type,
    @conn_charge_cable,
    @fast_charger_present,
    @meter_vehicle_kwh_start,
    @meter_utility_kwh_start,
    @wheel_type
)", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", wh.car.CarInDB);
                        cmd.Parameters.AddWithValue("@StartDate", chargeStart);
                        cmd.Parameters.AddWithValue("@Pos", posid);
                        cmd.Parameters.AddWithValue("@StartChargingID", chargeID);
                        cmd.Parameters.AddWithValue("@fast_charger_brand", wh.fast_charger_brand);
                        cmd.Parameters.AddWithValue("@fast_charger_type", wh.fast_charger_type);
                        cmd.Parameters.AddWithValue("@conn_charge_cable", wh.conn_charge_cable);
                        cmd.Parameters.AddWithValue("@fast_charger_present",fast_charger_present);
                        cmd.Parameters.AddWithValue("@meter_vehicle_kwh_start", meter_vehicle_kwh_start);
                        cmd.Parameters.AddWithValue("@meter_utility_kwh_start", meter_utility_kwh_start);
                        cmd.Parameters.AddWithValue("@wheel_type", wh.car.wheel_type);
                        _ = SQLTracer.TraceNQ(cmd, out chargingstateid);
                    }
                }
            }
            if (wh != null)
            {
                wh.car.CurrentJSON.current_charging = true;
                wh.car.CurrentJSON.CreateCurrentJSON();
            }

            // Check for one minute if meter claims car is really not charging 
            if (v != null && v.IsCharging() != true)
            {
                _ =Task.Run(async () =>
                {
                    for (int x = 0; x < 10; x++)
                    {
                        if (v.IsCharging() == true)
                        {
                            car.Log("Meter: Charging!");
                            return;
                        }

                        car.Log("Meter: Not Charging!");
                        Thread.Sleep(6000);
                    }

                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        await con.OpenAsync();
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    meter_vehicle_kwh_start = NULL,
    meter_utility_kwh_start = NULL
WHERE
    id = @id", con))
                        {
                            cmd.Parameters.AddWithValue("@id", chargingstateid);
                            await cmd.ExecuteNonQueryAsync();
                        }
                    }
                }, car.cts.Token);
            }

            _ = Task.Run(async () =>
            {
                // give TL some time to enter charge state
                await Task.Delay(30000);
                // try to update chargingstate.pos
                // are we still charging?
                car.Log($"StartChargingState Task start");
                int latestPos = GetMaxPosidLatLng(out double poslat, out double poslng);
                car.Log($"StartChargingState Task latestPos: {latestPos}");
                if (car.GetCurrentState() == Car.TeslaState.Charge)
                {
                    // now get a new entry in pos
                    await wh.IsDrivingAsync(true);
                    // get lat, lng from max pos id
                    int newPos = GetMaxPosidLatLng(out poslat, out poslng);
                    car.Log($"StartChargingState Task newPos: {newPos}");
                    if (!double.IsNaN(poslat) && !double.IsNaN(poslng))
                    {
                        int chargingstateId = GetMaxChargingstateId(out double chglat, out double chglng, out _, out _);
                        if (!double.IsNaN(chglat) && !double.IsNaN(chglng))
                        {
                            car.Log($"StartChargingState Task (poslng, poslat, chglng, chglat) ({poslng}, {poslat}, {chglng}, {chglat})");
                            double distance = Geofence.GetDistance(poslng, poslat, chglng, chglat);
                            car.Log($"StartChargingState Task distance: {distance}");
                            if (distance > 10)
                            {
                                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                                {
                                    con.Open();
                                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    Pos = @latestPos
WHERE
    chargingstate.id = @chargingstateId", con))
                                    {
                                        cmd.Parameters.AddWithValue("@latestPos", newPos);
                                        cmd.Parameters.AddWithValue("@chargingstateId", chargingstateId);
                                        int updatedRows = SQLTracer.TraceNQ(cmd, out _);
                                        car.Log($"updated chargingstate {chargingstateId} to pos.id {newPos}");
                                    }
                                }
                            }
                        }
                        else
                        {
                            car.Log($"StartChargingState Task chglat: {chglat} chglng: {chglng}");
                        }
                    }
                    else
                    {
                        car.Log($"StartChargingState Task poslat: {poslat} poslng: {poslng}");
                    }

                    Tools.DebugLog("fast_charger_present: " + wh.fast_charger_present.ToString());
                    Tools.DebugLog("fast_charger_brand: " + wh.fast_charger_brand.ToString());
                    if (wh.fast_charger_present && wh.fast_charger_brand == "Tesla")
                    {
                        if (!String.IsNullOrEmpty(car.SuCBingoUser) && !String.IsNullOrEmpty(car.SuCBingoApiKey))
                        {
                            car.Log("SuperchargeBingo: Checkin!");
                            _ = GetMaxPosidLatLng(out poslat, out poslng);
                            _ = wh.SuperchargeBingoCheckin(poslat, poslng);
                        }
                        else
                        {
                            Tools.DebugLog("SuperchargeBingo: no credentials!");
                        }
                    }
                    else
                    {
                        Tools.DebugLog("SuperchargeBingo: not a tesla supecharger!");
                    }
                }
                else
                {
                    car.Log($"StartChargingState Task GetCurrentState(): {car.GetCurrentState()}");
                }
            }, car.cts.Token);
        }

        public void CloseDriveState(DateTime EndDate)
        {
            car.Log("CloseDriveState EndDate: " + EndDate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));


            int StartPos = 0;
            int MaxPosId = GetMaxPosid();
            DateTime StartDate = DateTime.MaxValue;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    StartPos, StartDate
FROM
    drivestate
WHERE
    EndDate IS NULL
    AND CarID = @carid", con))
                {
                    cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        StartPos = Convert.ToInt32(dr[0], Tools.ciEnUS);
                        StartDate = (DateTime)(dr[1]);

                        car.Log($"CloseDriveState StartDate: {StartDate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS)} / StartPos: {StartPos} ");
                    }
                    dr.Close();
                }
            }

            int rowsUpdated = 0;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    drivestate
SET
    EndDate = @EndDate,
    EndPos = @Pos
WHERE
    EndDate IS NULL
    AND CarID = @CarID", con))
                {
                    cmd.Parameters.AddWithValue("@EndDate", EndDate);
                    cmd.Parameters.AddWithValue("@Pos", MaxPosId);
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                }
            }

            if (rowsUpdated > 0)
            {
                Insert_active_route_energy_at_arrival(MaxPosId, true);
            }

            if (StartPos != 0)
            {
                UpdateDriveStatistics(StartPos, MaxPosId, true);

                if (StartDate != DateTime.MaxValue)
                    UpdateAllPOS_AP_Column(car.CarInDB, StartDate, EndDate);
            }

            car.CurrentJSON.current_driving = false;
            car.CurrentJSON.current_speed = 0;
            car.CurrentJSON.current_power = 0;

            if (rowsUpdated > 0)
            {
                // Reload the last valid trip from the trip view. Very short/ghost trips
                // (<= 0.1 km) are filtered out there and would otherwise stay in CurrentJSON
                // and show up as an empty "last trip" on the admin dashboard.
                GetLastTrip();
            }

            _ = Task.Factory.StartNew(() =>
            {
                if (StartPos > 0)
                {
                    UpdateTripElevation(StartPos, MaxPosId, car, " (Task)");

                    StaticMapService.GetSingleton().Enqueue(car.CarInDB, StartPos, MaxPosId, 0, 0, StaticMapProvider.MapMode.Dark, StaticMapProvider.MapSpecial.None);
                    StaticMapService.CreateParkingMapFromPosid(StartPos);
                    StaticMapService.CreateParkingMapFromPosid(MaxPosId);
                }
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        internal static void UpdateTripElevation(int startPosId, int endPosId, Car car, string comment = "")
        {
            if (Geofence.GetInstance().RacingMode)
            {
                return;
            }

            if (startPosId == 0 || endPosId == 0)
            {
                return;
            }

            Logfile.Log($"UpdateTripElevation{comment} start:{startPosId} end:{endPosId}");

            string inhalt = "";
            try
            {
                //SRTM.Logging.LogProvider.SetCurrentLogProvider(SRTM.Logging.Logger.)
                SRTM.SRTMData srtmData = new SRTM.SRTMData(FileManager.GetSRTMDataPath());

                using (DataTable dt = new DataTable())
                {
                    using (MySqlDataAdapter da = new MySqlDataAdapter(@"
SELECT
    id,
    lat,
    lng
FROM
    pos
WHERE
    id >= @startPos
    AND id <= @maxPosId
    AND altitude IS NULL
    AND lat IS NOT NULL
    AND lng IS NOT NULL", DBConnectionstring))
                    {
                        da.SelectCommand.Parameters.AddWithValue("@startPos", startPosId);
                        da.SelectCommand.Parameters.AddWithValue("@maxPosId", endPosId);
                        da.SelectCommand.CommandTimeout = 600;
                        _ = SQLTracer.TraceDA(dt, da);

                        int x = 0;

                        foreach (DataRow dr in dt.Rows)
                        {
                            string sql = null;
                            try
                            {
                                double latitude = (double)dr[1];
                                double longitude = (double)dr[2];

                                if (latitude > 90 || latitude < -90 || longitude > 180 || longitude < -180 || (latitude == 0 && longitude == 0))
                                    continue;

                                int? height = srtmData.GetElevation(latitude, longitude);

                                if (height != null && height < 8000 && height > -428)
                                {
                                    ExecuteSQLQuery($@"
UPDATE
    pos
SET
    altitude = {height}
WHERE
    id = {dr[0]}");
                                }
                                else
                                {
                                    if (Tools.UseOpenTopoData() && long.TryParse($"{dr[0]}", out long posID))
                                    {
                                        OpenTopoDataService.GetSingleton().Enqueue(posID, latitude, longitude);
                                    }
                                }

                                x++;

                                if (x > 250)
                                {
                                    x = 0;
                                    Logfile.Log($"UpdateTripElevation ID:{dr[0]}");
                                }
                            }
                            catch (Exception ex)
                            {
                                if (car != null)
                                {
                                    car.CreateExceptionlessClient(ex).Submit();
                                }
                                else
                                {
                                    ex.ToExceptionless().FirstCarUserID().Submit();
                                }

                                Logfile.ExceptionWriter(ex, sql ?? "NULL");
                            }
                        }
                    }
                    dt.Clear();
                }
            }
            catch (Exception ex)
            {
                if (car != null)
                {
                    car.CreateExceptionlessClient(ex).Submit();
                }
                else
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                }

                Logfile.ExceptionWriter(ex, inhalt);
                Logfile.Log(ex.ToString());
            }

            Logfile.Log($"UpdateTripElevation finished start:{startPosId} end:{endPosId}");

            _ = Task.Factory.StartNew(() =>
            {
                if (startPosId > 0 && car != null)
                {
                    car.DbHelper.UpdateDriveHeightStatistics(startPosId, endPosId);
                }
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        internal void UpdateDriveHeightStatistics(int startPosId, int endPosId)
        {
            int driveId = GetDriveStateByStartPosEndPos(startPosId, endPosId);
            if (driveId < 0)
            {
                Tools.DebugLog($"no drivestate found for startPosId:{startPosId} endPosId:{endPosId}");
                return;
            }
            // wait until all pos altitude values are filled
            while (OpenTopoDataService.GetSingleton().GetQueueLength() > 0)
            {
                Thread.Sleep(60000);
            }
            decimal meters_up = decimal.Zero;
            decimal meters_down = decimal.Zero;
            decimal distance_up_km = decimal.Zero;
            decimal distance_down_km = decimal.Zero;
            decimal distance_flat_km = decimal.Zero;
            decimal height_max = decimal.Zero;
            decimal height_min = decimal.Zero;
            decimal odo_start = decimal.Zero;
            decimal odo_end = decimal.Zero;
            decimal last_altitude = decimal.Zero;
            decimal last_odo = decimal.Zero;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT DISTINCT
    altitude,
    odometer
FROM
    pos
WHERE
    id >= @StartPos
    AND id <= @EndPos
    AND CarID = @CarID
    AND CAST(odometer as INT) <> CAST(odometer as DOUBLE)
ORDER BY
    odometer", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@StartPos", startPosId);
                        cmd.Parameters.AddWithValue("@EndPos", endPosId);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read()
                            && decimal.TryParse(dr[0].ToString(), out decimal altitude)
                            && decimal.TryParse(dr[1].ToString(), out decimal odometer)
                            && odo_start == decimal.Zero)
                        {
                            // initialize
                            odo_start = odometer;
                            last_odo = odometer;
                            height_max = altitude;
                            height_min = altitude;
                            last_altitude = altitude;
                        }
                        while (dr.Read())
                        {
                            if (decimal.TryParse(dr[0].ToString(), out decimal altitude)
                                && decimal.TryParse(dr[1].ToString(), out decimal odometer))
                            {
                                if (last_altitude == altitude)
                                {
                                    distance_flat_km += odometer - last_odo;
                                }
                                else if (last_altitude > altitude)
                                {
                                    distance_down_km += odometer - last_odo;
                                    meters_down += last_altitude - altitude;
                                }
                                else if (last_altitude < altitude)
                                {
                                    distance_up_km += odometer - last_odo;
                                    meters_up += altitude - last_altitude;
                                }
                                last_altitude = altitude;
                                last_odo = odometer;
                                odo_end = odometer;
                                if (altitude > height_max)
                                {
                                    height_max = altitude;
                                }
                                if (altitude < height_min)
                                {
                                    height_min = altitude;
                                }
                            }
                        }
                        decimal odo_distance = odo_end - odo_start;
                        decimal computed_distance = distance_down_km + distance_up_km + distance_flat_km;
                        if (computed_distance != 0)
                        {
                            decimal correction_factor = odo_distance / computed_distance;
                            distance_flat_km *= correction_factor;
                            distance_up_km *= correction_factor;
                            distance_down_km *= correction_factor;
                        }
                        Tools.DebugLog($"UpdateDriveHeightStatistics: driveId:{driveId} odo_distance:{odo_distance} computed_distance:{computed_distance} distance_flat_km:{distance_flat_km} distance_up_km:{distance_up_km} distance_down_km:{distance_down_km} meters_up:{meters_up} meters_down:{meters_down} height_max:{height_max} height_min:{height_min}");
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog(ex.ToString());
            }
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE 
    drivestate 
SET 
    meters_up = @meters_up,
    meters_down = @meters_down,
    distance_up_km = @distance_up_km,
    distance_down_km = @distance_down_km,
    distance_flat_km = @distance_flat_km,
    height_max = @height_max,
    height_min = @height_min
WHERE 
    CarID = @CarID
    AND id = @driveid", con))
                    {
                        cmd.Parameters.AddWithValue("@driveid", driveId);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@meters_up", meters_up);
                        cmd.Parameters.AddWithValue("@meters_down", meters_down);
                        cmd.Parameters.AddWithValue("@distance_up_km", distance_up_km);
                        cmd.Parameters.AddWithValue("@distance_down_km", distance_down_km);
                        cmd.Parameters.AddWithValue("@distance_flat_km", distance_flat_km);
                        cmd.Parameters.AddWithValue("@height_max", height_max);
                        cmd.Parameters.AddWithValue("@height_min", height_min);
                        int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                        car.Log($"UpdateDriveHeightStatistics({driveId}): {rowsUpdated} rows updated");
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();

                Tools.DebugLog($"Exception during DBHelper.UpdateDriveHeightStatistics(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateDriveHeightStatistics()");
            }
        }

        private static int GetDriveStateByStartPosEndPos(int startPosId, int endPosId)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    drivestate
WHERE
    StartPos = @StartPos
    AND EndPos = @EndPos", con))
                    {
                        cmd.Parameters.AddWithValue("@StartPos", startPosId);
                        cmd.Parameters.AddWithValue("@EndPos", endPosId);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (int.TryParse(dr[0].ToString(), out int driveId))
                            {
                                return driveId;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Tools.DebugLog(ex.ToString());
            }
            return -1;
        }

        public void UpdateAllDriveHeightStatistics()
        {
            Tools.DebugLog("UpdateAllDriveHeightStatistics()");
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    StartPos,
    EndPos
FROM
    drivestate
WHERE
    EndPos > StartPos
    AND meters_up IS NULL
    AND CarID = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (int.TryParse(dr[0].ToString(), out int startPosId)
                                && int.TryParse(dr[1].ToString(), out int endPosId))
                            {
                                UpdateDriveHeightStatistics(startPosId, endPosId);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Tools.DebugLog(ex.ToString());
            }
        }

        public static void UpdateElevationForAllPoints()
        {
            Tools.DebugLog("UpdateElevationForAllPoints()");
            try
            {
                foreach (string f in System.IO.Directory.EnumerateFiles(FileManager.GetSRTMDataPath(), "*.txt"))
                {
                    try
                    {
                        if (new System.IO.FileInfo(f).Length < 100)
                        {
                            Logfile.Log("Found Empty SRTM File: " + f);

                            System.IO.File.Delete(f);
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log(ex.ToString());
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        internal static void UpdateAddress(Car c, int posid)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("select lat, lng from pos where id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", posid);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            double lat = Convert.ToDouble(dr[0], Tools.ciEnUS);
                            double lng = Convert.ToDouble(dr[1], Tools.ciEnUS);
                            dr.Close();

                            WebHelper.ReverseGecocodingAsync(c, lat, lng).ContinueWith(task =>
                            {
                                try
                                {
                                    using (MySqlConnection con2 = new MySqlConnection(DBConnectionstring))
                                    {
                                        con2.Open();
                                        using (MySqlCommand cmd2 = new MySqlCommand(@"
UPDATE
  pos
SET
  address = @adress
WHERE
  id = @id", con2))
                                        {
                                            cmd2.Parameters.AddWithValue("@id", posid);
                                            string address = task.Result;
                                            if (address.Length > 250)
                                                address = address.Substring(0, 250);

                                            cmd2.Parameters.AddWithValue("@adress", address);
                                            if (task.Result.Length > 250)
                                            {
                                                var exl = (new Exception()).ToExceptionless().FirstCarUserID();
                                                exl.AddObject(task.Result, $"ReverseGecocodingAsync returned long (l:{task.Result.Length}) address for lat:{lat} lng:{lng}");
                                                exl.Submit();
                                            }
                                            _ = SQLTracer.TraceNQ(cmd2, out _);
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    ex.ToExceptionless().FirstCarUserID().Submit();
                                    Logfile.Log(ex.ToString());
                                }
                            }, TaskScheduler.Default);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        DateTime? GetDatumFromPos(int PosId)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("select Datum from pos where id = @id", con))
                {
                    cmd.Parameters.AddWithValue("@id", PosId);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        return (DateTime)dr[0];
                    }
                }
            }

            return null;
        }

        public void UpdateDriveStatistics(int startPos, int endPos, bool logging = false)
        {
            try
            {
                Tools.SetThreadEnUS();

                if (logging)
                {
                    LogStatistics($"UpdateDriveStatistics StartPos: {startPos} - EndPos: {endPos}");
                }

                DateTime? startDT = GetDatumFromPos(startPos);
                DateTime? endDT = GetDatumFromPos(endPos);
                int ap_sec_sum = -1;
                int ap_sec_max = -1;
                double TPMS_FL = -1;
                double TPMS_FR = -1;
                double TPMS_RL = -1;
                double TPMS_RR = -1;


                if (logging)
                {
                    LogStatistics($"UpdateDriveStatistics startDT: {startDT?.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS)} - endDT: {endDT?.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS)}");
                }

                if (startDT != null && endDT != null)
                {
                    GetAutopilotSeconds((DateTime)startDT, (DateTime)endDT, out ap_sec_sum, out ap_sec_max);
                    GetAVG_TPMS((DateTime)startDT, (DateTime)endDT, out TPMS_FL, out TPMS_FR, out TPMS_RL, out TPMS_RR);
                }

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    avg(outside_temp) as outside_temp_avg,
    max(speed) as speed_max,
    max(power) as power_max,
    min(power) as power_min,
    avg(power) as power_avg
FROM
    pos
WHERE
    id BETWEEN @startpos AND @endpos
    AND CarID=@CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@startpos", startPos);
                        cmd.Parameters.AddWithValue("@endpos", endPos);
                        cmd.Parameters.AddWithValue("@CarID", CarIDForStatistics);
                        cmd.CommandTimeout = 6000;
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            using (MySqlConnection con2 = new MySqlConnection(DBConnectionstring))
                            {
                                con2.Open();
                                using (MySqlCommand cmd2 = new MySqlCommand(@"
                                    UPDATE
                                        drivestate
                                    SET
                                        outside_temp_avg  = @outside_temp_avg,
                                        speed_max = @speed_max,
                                        power_max = @power_max,
                                        power_min = @power_min,
                                        power_avg = @power_avg,
                                        AP_sec_sum = @ap_sec_sum,
                                        AP_sec_max = @AP_sec_max,
                                        TPMS_FL = @TPMS_FL,
                                        TPMS_FR = @TPMS_FR,
                                        TPMS_RL = @TPMS_RL,
                                        TPMS_RR = @TPMS_RR
                                    WHERE
                                        StartPos = @StartPos
                                        AND EndPos = @EndPos  ", con2))
                                {
                                    cmd2.Parameters.AddWithValue("@StartPos", startPos);
                                    cmd2.Parameters.AddWithValue("@EndPos", endPos);

                                    cmd2.Parameters.AddWithValue("@outside_temp_avg", dr["outside_temp_avg"]);
                                    cmd2.Parameters.AddWithValue("@speed_max", dr["speed_max"]);
                                    cmd2.Parameters.AddWithValue("@power_max", dr["power_max"]);
                                    cmd2.Parameters.AddWithValue("@power_min", dr["power_min"]);
                                    cmd2.Parameters.AddWithValue("@power_avg", dr["power_avg"]);

                                    if (ap_sec_sum != -1 && ap_sec_max != -1)
                                    {
                                        cmd2.Parameters.AddWithValue("@ap_sec_sum", ap_sec_sum);
                                        cmd2.Parameters.AddWithValue("@AP_sec_max", ap_sec_max);
                                    }
                                    else
                                    {
                                        cmd2.Parameters.AddWithValue("@ap_sec_sum", DBNull.Value);
                                        cmd2.Parameters.AddWithValue("@AP_sec_max", DBNull.Value);
                                    }

                                    cmd2.Parameters.AddWithValue("@TPMS_FL", TPMS_FL > 0 ? (object)TPMS_FL : (object)DBNull.Value);
                                    cmd2.Parameters.AddWithValue("@TPMS_FR", TPMS_FR > 0 ? (object)TPMS_FR : (object)DBNull.Value);
                                    cmd2.Parameters.AddWithValue("@TPMS_RL", TPMS_RL > 0 ? (object)TPMS_RL : (object)DBNull.Value);
                                    cmd2.Parameters.AddWithValue("@TPMS_RR", TPMS_RR > 0 ? (object)TPMS_RR : (object)DBNull.Value);


                                    _ = SQLTracer.TraceNQ(cmd2, out _);
                                }
                            }
                        }
                    }
                }

                // If Startpos doesn't have an "ideal_battery_rage_km", it will be updated from the first valid dataset
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    *
FROM
    pos
WHERE
    id = @startpos", con))
                    {
                        cmd.Parameters.AddWithValue("@startpos", startPos);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr["ideal_battery_range_km"] == DBNull.Value)
                            {
                                DateTime dt1 = (DateTime)dr["Datum"];
                                dr.Close();

                                using (MySqlCommand cmd2 = new MySqlCommand(@"
SELECT
    *
FROM
    pos
WHERE
    id > @startPos
    AND ideal_battery_range_km IS NOT NULL
    AND battery_level IS NOT NULL
    AND CarID = @CarID
ORDER BY
    id ASC
LIMIT 1", con))
                                {
                                    cmd2.Parameters.AddWithValue("@startPos", startPos);
                                    cmd2.Parameters.AddWithValue("@CarID", CarIDForStatistics);
                                    dr = SQLTracer.TraceDR(cmd2);

                                    if (dr.Read())
                                    {
                                        DateTime dt2 = (DateTime)dr["Datum"];
                                        TimeSpan ts = dt2 - dt1;

                                        object ideal_battery_range_km = dr["ideal_battery_range_km"];
                                        object battery_level = dr["battery_level"];

                                        if (ts.TotalSeconds < 120)
                                        {
                                            dr.Close();

                                            using (var cmd3 = new MySqlCommand(@"
UPDATE
    pos
SET
    ideal_battery_range_km = @ideal_battery_range_km,
    battery_level = @battery_level
WHERE
    id = @startPos", con))
                                            {
                                                cmd3.Parameters.AddWithValue("@startPos", startPos);
                                                cmd3.Parameters.AddWithValue("@ideal_battery_range_km", ideal_battery_range_km.ToString());
                                                cmd3.Parameters.AddWithValue("@battery_level", battery_level.ToString());
                                                _ = SQLTracer.TraceNQ(cmd3, out _);

                                                LogStatistics($"Trip from {dt1} ideal_battery_range_km updated!");
                                            }
                                        }
                                        else
                                        {
                                            // Logfile.Log($"Trip from {dt1} ideal_battery_range_km is NULL, but last valid data is too old: {dt2}!");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }


                // If Endpos doesn't have an "ideal_battery_rage_km", it will be updated from the last valid dataset
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    *
FROM
    pos
WHERE
    id = @endpos", con))
                    {
                        cmd.Parameters.AddWithValue("@endpos", endPos);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr["ideal_battery_range_km"] == DBNull.Value)
                            {
                                DateTime dt1 = (DateTime)dr["Datum"];
                                dr.Close();

                                using (var cmd2 = new MySqlCommand(@"
SELECT
    *
FROM
    pos
WHERE
    id < @endpos
    AND ideal_battery_range_km IS NOT NULL
    AND battery_level IS NOT NULL
    AND CarID = @CarID
ORDER BY
    id DESC
LIMIT 1", con))
                                {
                                    cmd2.Parameters.AddWithValue("@endpos", endPos);
                                    cmd2.Parameters.AddWithValue("@CarID", CarIDForStatistics);
                                    dr = SQLTracer.TraceDR(cmd2);

                                    if (dr.Read())
                                    {
                                        DateTime dt2 = (DateTime)dr["Datum"];
                                        TimeSpan ts = dt1 - dt2;

                                        object ideal_battery_range_km = dr["ideal_battery_range_km"];
                                        object battery_level = dr["battery_level"];

                                        if (ts.TotalSeconds < 120)
                                        {
                                            dr.Close();

                                            using (var cmd3 = new MySqlCommand(@"
UPDATE
    pos
SET
    ideal_battery_range_km = @ideal_battery_range_km,
    battery_level = @battery_level
WHERE
    id = @endpos", con))
                                            {
                                                cmd3.Parameters.AddWithValue("@endpos", endPos);
                                                cmd3.Parameters.AddWithValue("@ideal_battery_range_km", ideal_battery_range_km.ToString());
                                                cmd3.Parameters.AddWithValue("@battery_level", battery_level.ToString());
                                                _ = SQLTracer.TraceNQ(cmd3, out _);

                                                LogStatistics($"Trip from {dt1} ideal_battery_range_km updated!");
                                            }
                                        }
                                        else
                                        {
                                            // Logfile.Log($"Trip from {dt1} ideal_battery_range_km is NULL, but last valid data is too old: {dt2}!");
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (car != null)
                {
                    car.CreateExceptionlessClient(ex).Submit();
                    car.Log(ex.ToString());
                }
                else
                {
                    // UpdateDriveStatistics() was called without a car thread, e.g. from a migration
                    ex.ToExceptionless().FirstCarUserID().AddObject(carInDBWithoutCar, "CarID").Submit();
                    Logfile.Log(ex.ToString());
                }
            }
        }

        internal static Tuple<string, string> GetTPMSQueryRange(DateTime startDT, DateTime endDT)
        {
            // The query window covers the trip itself plus a small margin for tire pressure samples which
            // were recorded shortly before the first / after the last position. endDT was previously
            // incorrectly derived from startDT, so longer trips did not find their TPMS datasets.
            return new Tuple<string, string>(
                startDT.AddHours(-1).ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS),
                endDT.AddHours(1).ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));
        }

        private void GetAVG_TPMS(DateTime startDT, DateTime endDT, out double tPMS_FL, out double tPMS_FR, out double tPMS_RL, out double tPMS_RR)
        {
            // car.Log($"GetAVG_TPMS {startDT.ToString()}");
            tPMS_FL = -1;
            tPMS_FR = -1;
            tPMS_RL = -1;
            tPMS_RR = -1;

            if (startDT < new DateTime(2022, 11, 20)) // Feature was introduced later
                return;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"Select avg(Pressure) as p, Tireid from TPMS 
                        where TPMS.Datum > @startdate and TPMS.Datum < @enddate and TPMS.CarId = @carid group by Tireid", con))
                {
                    Tuple<string, string> queryRange = GetTPMSQueryRange(startDT, endDT);
                    cmd.Parameters.AddWithValue("@startdate", queryRange.Item1);
                    cmd.Parameters.AddWithValue("@enddate", queryRange.Item2);
                    cmd.Parameters.AddWithValue("@carid", CarIDForStatistics);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    while (dr.Read())
                    {
                        int Tireid = Convert.ToInt32(dr["Tireid"]);
                        double p = Convert.ToDouble(dr["p"]);
                        switch (Tireid)
                        {
                            case 1: tPMS_FL = p; break;
                            case 2: tPMS_FR = p; break;
                            case 3: tPMS_RL = p; break;
                            case 4: tPMS_RR = p; break;
                        }
                    }
                }
            }
        }

        public static bool UpdateIncompleteTrips()
        {
            Tools.DebugLog("UpdateIncompleteTrips()");
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"SELECT pos_start.id as StartPos, pos_end.id as EndPos
                         FROM drivestate
                         JOIN pos pos_start ON drivestate . StartPos = pos_start. id
                         JOIN pos pos_end ON  drivestate . EndPos = pos_end. id
                         WHERE
                         (pos_end. odometer - pos_start. odometer ) > 0.1 and
                         (( pos_start. ideal_battery_range_km is null) or ( pos_end. ideal_battery_range_km is null))", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);

                        while (dr.Read())
                        {
                            try
                            {
                                int StartPos = Convert.ToInt32(dr[0], Tools.ciEnUS);
                                int EndPos = Convert.ToInt32(dr[1], Tools.ciEnUS);

                                // TODO UpdateDriveStatistics(StartPos, EndPos, false);
                            }
                            catch (Exception ex)
                            {
                                ex.ToExceptionless().FirstCarUserID().Submit();
                                Logfile.Log(ex.ToString());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "UpdateIncompleteTrips");
            }

            return false;
        }

        public static void UpdateAllDrivestateData()
        {
            Logfile.Log("UpdateAllDrivestateData start");
            try
            {

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("select StartPos,EndPos, carid from drivestate", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            try
                            {
                                int StartPos = Convert.ToInt32(dr[0], Tools.ciEnUS);
                                
                                if (dr[1] == DBNull.Value) // unfinished trips won't be updated
                                    continue;

                                int EndPos = Convert.ToInt32(dr[1], Tools.ciEnUS);
                                int CarId = Convert.ToInt32(dr[2], Tools.ciEnUS);

                                Car c = Car.GetCarByID(CarId);
                                if (c != null)
                                {
                                    c.DbHelper.UpdateDriveStatistics(StartPos, EndPos, false);
                                }
                            }
                            catch (Exception ex)
                            {
                                ex.ToExceptionless().FirstCarUserID().Submit();
                                Logfile.Log(ex.ToString());
                            }
                        }
                    }

                    KVS.InsertOrUpdate("UpdateAllDrivestateData", 2);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            Logfile.Log("UpdateAllDrivestateData end");
        }

        public void StartDriveState(DateTime now)
        {
            // driving means that charging must be over
            UpdateUnplugDate();
            int posID = 0;

            if (car.FleetAPI) // maxpos in Fleetapi is useless because lat & lng = 0
            {
                posID = car.telemetryParser.lastposid;
                if (posID > 0)
                {
                    DBHelper.UpdateAddress(car, posID);
                    UpdatePosFromCurrentJSON(posID);
                }
            }

            if (posID == 0)
                posID = GetMaxPosid();
            
            if (!InsertDrivestate(now, posID)) // if starting a drive state is failing because of duplicate startposid, the pos will be duplicated and retry
            {
                posID = (int)DBHelper.DuplicatePos(posID);
                car.Log("DuplicatePos: " + posID);
                if (posID > 0)
                    InsertDrivestate(now, posID);
            }

            Insert_active_route_energy_at_arrival(posID, true);

            car.CurrentJSON.current_driving = true;
            car.CurrentJSON.current_charge_energy_added = 0;
            car.CurrentJSON.current_trip_start = DateTime.Now;
            car.CurrentJSON.current_trip_end = DateTime.MinValue;
            car.CurrentJSON.current_trip_km_start = 0;
            car.CurrentJSON.current_trip_km_end = 0;
            car.CurrentJSON.current_trip_max_speed = 0;
            car.CurrentJSON.current_trip_max_power = 0;
            car.CurrentJSON.current_trip_start_range = 0;
            car.CurrentJSON.current_trip_end_range = 0;

            car.CurrentJSON.CreateCurrentJSON();
        }

        private bool InsertDrivestate(DateTime now, int posID)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("insert drivestate (StartDate, StartPos, CarID, wheel_type) values (@StartDate, @Pos, @CarID, @wheel_type)", con))
                    {
                        cmd.Parameters.AddWithValue("@StartDate", now);
                        cmd.Parameters.AddWithValue("@Pos", posID);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@wheel_type", car.wheel_type);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                        return true;
                    }
                }
            }
            catch (MySqlException ex)
            {
                if (ex.ErrorCode == -2147467259) // Duplicate entry
                {
                    car.Log(ex.Message);
                    return false;
                }

                car.Log(ex.ToString());
                car.SendException2Exceptionless(ex);
            }
            return false;
        }

        private void UpdatePosFromCurrentJSON(int posID)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
                    UPDATE
                        pos
                    SET
                        power = 1,
                        odometer = @odometer,
                        ideal_battery_range_km = @ideal_battery_range_km,
                        outside_temp = @outside_temp,
                        battery_level = @battery_level,
                        battery_range_km = @battery_range_km
                    WHERE
                        id = @id and power is null and odometer is null", con))
                {
                    cmd.Parameters.AddWithValue("@id", posID);
                    cmd.Parameters.AddWithValue("@odometer", car.CurrentJSON.current_odometer);
                    cmd.Parameters.AddWithValue("@ideal_battery_range_km", car.CurrentJSON.current_ideal_battery_range_km);
                    cmd.Parameters.AddWithValue("@outside_temp", car.CurrentJSON.current_outside_temperature);
                    cmd.Parameters.AddWithValue("@battery_level", car.CurrentJSON.current_battery_level);
                    cmd.Parameters.AddWithValue("@battery_range_km", car.CurrentJSON.current_battery_range_km);
                    int x = SQLTracer.TraceNQ(cmd, out _);

                    car.Log($"UpdatePosFromCurrentJSON {posID} - affected: {x}");
                }
            }
        }

        int last_active_route_energy_at_arrival = int.MinValue;

        public async Task<int> InsertPosAsync(string timestamp, double latitude, double longitude, int speed, decimal? power, double? odometer, double idealBatteryRangeKm, double batteryRangeKm, double batteryLevel, double? insideTemp, double? outsideTemp, string altitude)
        {
            int posid = 0;
            //double? inside_temp = car.CurrentJSON.current_inside_temperature;
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                await con.OpenAsync();

                using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    pos(
        CarID,
        Datum,
        lat,
        lng,
        speed,
        POWER,
        odometer,
        ideal_battery_range_km,
        battery_range_km,
        outside_temp,
        altitude,
        battery_level,
        inside_temp,
        battery_heater,
        is_preconditioning,
        sentry_mode
    )
VALUES(
    @CarID,
    @Datum,
    @lat,
    @lng,
    @speed,
    @power,
    @odometer,
    @ideal_battery_range_km,
    @battery_range_km,
    @outside_temp,
    @altitude,
    @battery_level,
    @inside_temp,
    @battery_heater,
    @is_preconditioning,
    @sentry_mode
)", con))
                {
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    cmd.Parameters.AddWithValue("@Datum", UnixToDateTime(long.Parse(timestamp, Tools.ciEnUS)));
                    cmd.Parameters.AddWithValue("@lat", latitude);
                    cmd.Parameters.AddWithValue("@lng", longitude);
                    cmd.Parameters.AddWithValue("@speed", (int)Tools.MphToKmhRounded(speed));
                    
                    if (power == null)
                        cmd.Parameters.AddWithValue("@power", DBNull.Value);
                    else
                        cmd.Parameters.AddWithValue("@power", Convert.ToInt32(power * 1.35962M));
                    
                    cmd.Parameters.AddWithValue("@odometer", odometer ?? (object)DBNull.Value);

                    if (idealBatteryRangeKm == -1)
                    {
                        cmd.Parameters.AddWithValue("@ideal_battery_range_km", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@ideal_battery_range_km", idealBatteryRangeKm);
                    }

                    if (batteryRangeKm == -1)
                    {
                        cmd.Parameters.AddWithValue("@battery_range_km", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@battery_range_km", batteryRangeKm);
                    }

                    if (outsideTemp == null)
                    {
                        cmd.Parameters.AddWithValue("@outside_temp", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@outside_temp", (double)outsideTemp);
                    }

                    if (altitude != null && altitude.Length == 0)
                    {
                        cmd.Parameters.AddWithValue("@altitude", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@altitude", altitude);
                    }

                    if (batteryLevel == -1)
                    {
                        cmd.Parameters.AddWithValue("@battery_level", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@battery_level", batteryLevel);
                    }

                    if (insideTemp == null)
                    {
                        cmd.Parameters.AddWithValue("@inside_temp", DBNull.Value);
                    }
                    else
                    {
                        cmd.Parameters.AddWithValue("@inside_temp", (double)insideTemp);
                    }

                    cmd.Parameters.AddWithValue("@battery_heater", car.CurrentJSON.current_battery_heater ? 1 : 0);
                    cmd.Parameters.AddWithValue("@is_preconditioning", car.CurrentJSON.current_is_preconditioning ? 1 : 0);
                    cmd.Parameters.AddWithValue("@sentry_mode", car.CurrentJSON.current_is_sentry_mode ? 1 : 0);

                    _ = SQLTracer.TraceNQ(cmd, out long posID);

                    Insert_active_route_energy_at_arrival(posID);

                    using (MySqlCommand cmdid = new MySqlCommand("SELECT LAST_INSERT_ID()", con))
                    {
                        posid = Convert.ToInt32(await cmdid.ExecuteScalarAsync());
                    }

                    try
                    {
                        car.CurrentJSON.current_speed = (int)(speed * 1.609344M);
                        
                        if (power != null)
                            car.CurrentJSON.current_power = (int)(power * 1.35962M);

                        car.CurrentJSON.SetPosition(latitude, longitude, long.Parse(timestamp, Tools.ciEnUS));

                        if (odometer != null && odometer > 0)
                        {
                            car.CurrentJSON.current_odometer = odometer.Value;
                        }

                        if (idealBatteryRangeKm >= 0)
                        {
                            car.CurrentJSON.current_ideal_battery_range_km = idealBatteryRangeKm;
                        }

                        if (batteryRangeKm >= 0)
                        {
                            car.CurrentJSON.current_battery_range_km = batteryRangeKm;
                        }

                        if (car.CurrentJSON.current_trip_km_start == 0)
                        {
                            if (odometer != null)
                                car.CurrentJSON.current_trip_km_start = odometer.Value;
                            else
                                car.Log("current_trip_km_start not set !!!");

                            car.CurrentJSON.current_trip_start_range = car.CurrentJSON.current_ideal_battery_range_km;
                        }

                        car.CurrentJSON.current_trip_max_speed = Math.Max(car.CurrentJSON.current_trip_max_speed, car.CurrentJSON.current_speed);
                        car.CurrentJSON.current_trip_max_power = Math.Max(car.CurrentJSON.current_trip_max_power, car.CurrentJSON.current_power);

                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();
                        car.Log(ex.ToString());
                    }
                }
            }

            car.CurrentJSON.CreateCurrentJSON();

            return posid;
        }

        private void Insert_active_route_energy_at_arrival(long posID, bool force = false)
        {
            int active_route_energy_at_arrival = int.MinValue;
            if (force)
            {
                last_active_route_energy_at_arrival = -1;
            }
            if (car.GetTeslaAPIState().GetInt("active_route_energy_at_arrival", out active_route_energy_at_arrival))
            {
                if (last_active_route_energy_at_arrival != active_route_energy_at_arrival)
                {
                    try
                    {
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
INSERT active_route_energy_at_arrival
(
    posID,
    val
)
VALUES (
    @posID,
    @val
)", con))
                            {
                                cmd.Parameters.AddWithValue("@posID", posID);
                                cmd.Parameters.AddWithValue("@val", active_route_energy_at_arrival);
                                _ = SQLTracer.TraceNQ(cmd, out _);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        car.CreateExceptionlessClient(ex).Submit();
                        car.Log(ex.ToString());
                    }
                    last_active_route_energy_at_arrival = active_route_energy_at_arrival;
                }
            }
        }

        private Address GetAddressFromChargingState(int ChargingStateID)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    pos.lat,
    pos.lng
FROM
    chargingstate,
    pos
WHERE
    chargingstate.CarID = @CarID
    AND chargingstate.Pos = pos.id
    AND chargingstate.id = @ChargingStateID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", ChargingStateID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read() && dr[0] != DBNull.Value && dr[1] != DBNull.Value)
                        {
                            if (double.TryParse(dr[0].ToString(), out double lat)
                                && double.TryParse(dr[1].ToString(), out double lng))
                            {
                                Address addr = Geofence.GetInstance().GetPOI(lat, lng, false);
                                // works well enough, no debug output needed at the moment Tools.DebugLog("GetAddressFromChargingState: " + addr);
                                return addr;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Tools.DebugLog($"Exception during GetAddressFromChargingState(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during GetAddressFromChargingState()");
            }
            return null;
        }

        private DateTime lastChargingInsert = DateTime.Today;


        internal void InsertCharging(string timestamp, string battery_level, string charge_energy_added, string charger_power, double ideal_battery_range, double battery_range, string charger_voltage, string charger_phases, string charger_actual_current, double? outside_temp, bool forceinsert, string charger_pilot_current, string charge_current_request)
        {
            Tools.SetThreadEnUS();

            if (charger_phases.Length == 0)
            {
                charger_phases = "1";
            }

            double kmIdeal_Battery_Range = Tools.MlToKm(ideal_battery_range, 1);
            double kmBattery_Range = Tools.MlToKm(battery_range, 1);

            double powerkW = Convert.ToDouble(charger_power, Tools.ciEnUS);

            int power = Convert.ToInt32(charger_power, Tools.ciEnUS);
            int voltage = int.Parse(charger_voltage, Tools.ciEnUS);
            int actual_current = Convert.ToInt32(charger_actual_current, Tools.ciEnUS);
            int requested_current = Convert.ToInt32(charge_current_request, Tools.ciEnUS);
            int current_calculated = CalculateCurrent(actual_current, requested_current);
            int phases_calculated = CalculatePhases(power, voltage, current_calculated);
            int power_calculated = CalculatePower(voltage, phases_calculated, current_calculated);

            // default waitbetween2pointsdb
            double waitbetween2pointsdb = 1000.0 / powerkW;
            // if charging started less than 5 minutes ago, insert one charging data point every ~60 seconds
            try
            {
                // get charging_state, must not be older than 5 minutes = 300 seconds = 300000 milliseconds
                if (car.GetTeslaAPIState().GetState("charging_state", out Dictionary<TeslaAPIState.Key, object> charging_state, 300000))
                {
                    if (charging_state[TeslaAPIState.Key.Value].ToString() == "Charging")
                    {
                        // check if charging_state value Charging is not older than 5 minutes
                        long now = (long)DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1)).TotalMilliseconds;
                        if (long.TryParse(charging_state[TeslaAPIState.Key.ValueLastUpdate].ToString(), out long valueLastUpdate))
                        {
                            if (now - valueLastUpdate < 300000)
                            {
                                // charging_state changed to Charging less than 5 minutes ago
                                // set waitbetween2pointsdb to 15 seconds
                                waitbetween2pointsdb = 15;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Tools.DebugLog("Exception waitbetween2pointsdb", ex);
            }

            double deltaSeconds = (DateTime.Now - lastChargingInsert).TotalSeconds;

            if (forceinsert || deltaSeconds > waitbetween2pointsdb)
            {
                lastChargingInsert = DateTime.Now;

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    charging(
        CarID,
        Datum,
        battery_level,
        charge_energy_added,
        charger_power,
        charger_power_calc_w,
        ideal_battery_range_km,
        battery_range_km,
        charger_voltage,
        charger_phases,
        charger_phases_calc,
        charger_actual_current,
        charger_actual_current_calc,
        outside_temp,
        charger_pilot_current,
        charge_current_request,
        battery_heater
    )
VALUES(
    @CarID,
    @Datum,
    @battery_level,
    @charge_energy_added,
    @charger_power,
    @charger_power_calc_w,
    @ideal_battery_range_km,
    @battery_range_km,
    @charger_voltage,
    @charger_phases,
    @charger_phases_calc,
    @charger_actual_current,
    @charger_actual_current_calc,
    @outside_temp,
    @charger_pilot_current,
    @charge_current_request,
    @battery_heater
)", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@Datum", UnixToDateTime(long.Parse(timestamp, Tools.ciEnUS)).ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));
                        cmd.Parameters.AddWithValue("@battery_level", battery_level);
                        cmd.Parameters.AddWithValue("@charge_energy_added", charge_energy_added);
                        cmd.Parameters.AddWithValue("@charger_power", charger_power);
                        cmd.Parameters.AddWithValue("@charger_power_calc_w", power_calculated);
                        cmd.Parameters.AddWithValue("@ideal_battery_range_km", kmIdeal_Battery_Range);
                        cmd.Parameters.AddWithValue("@battery_range_km", kmBattery_Range);
                        cmd.Parameters.AddWithValue("@charger_voltage", voltage);
                        cmd.Parameters.AddWithValue("@charger_phases", charger_phases);
                        cmd.Parameters.AddWithValue("@charger_phases_calc", phases_calculated);
                        cmd.Parameters.AddWithValue("@charger_actual_current", charger_actual_current);
                        cmd.Parameters.AddWithValue("@charger_actual_current_calc", current_calculated);
                        cmd.Parameters.AddWithValue("@battery_heater", car.CurrentJSON.current_battery_heater ? 1 : 0);

                        if (charger_pilot_current != null && int.TryParse(charger_pilot_current, out int i))
                        {
                            cmd.Parameters.AddWithValue("@charger_pilot_current", i);
                        }
                        else
                        {
                            cmd.Parameters.AddWithValue("@charger_pilot_current", DBNull.Value);
                        }

                        if (charge_current_request != null && int.TryParse(charge_current_request, out i))
                        {
                            cmd.Parameters.AddWithValue("@charge_current_request", i);
                        }
                        else
                        {
                            cmd.Parameters.AddWithValue("@charge_current_request", DBNull.Value);
                        }

                        if (outside_temp == null)
                        {
                            cmd.Parameters.AddWithValue("@outside_temp", DBNull.Value);
                        }
                        else
                        {
                            cmd.Parameters.AddWithValue("@outside_temp", (double)outside_temp);
                        }
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }

            try
            {
                if (Convert.ToInt32(battery_level, Tools.ciEnUS) >= 0)
                {
                    car.CurrentJSON.current_battery_level = Convert.ToDouble(battery_level, Tools.ciEnUS);
                }

                car.CurrentJSON.current_charge_energy_added = Convert.ToDouble(charge_energy_added, Tools.ciEnUS);
                if (kmIdeal_Battery_Range >= 0)
                {
                    car.CurrentJSON.current_ideal_battery_range_km = kmIdeal_Battery_Range;
                }

                if (kmBattery_Range >= 0)
                {
                    car.CurrentJSON.current_battery_range_km = kmBattery_Range;
                }
                car.CurrentJSON.current_charger_power = power;
                car.CurrentJSON.current_charger_voltage = voltage;
                car.CurrentJSON.current_charger_actual_current = actual_current;
                car.CurrentJSON.current_charge_current_request = requested_current;
                car.CurrentJSON.current_charger_phases = Convert.ToInt32(charger_phases, Tools.ciEnUS);
                car.CurrentJSON.current_charger_actual_current_calc = current_calculated;
                car.CurrentJSON.current_charger_phases_calc = phases_calculated;
                car.CurrentJSON.current_charger_power_calc_w = power_calculated;
                car.CurrentJSON.CreateCurrentJSON();
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        public static int CalculateCurrent(int actualCurrent, int requestedCurrent)
        {
            if (actualCurrent < 1 || requestedCurrent < 1)
                return 0;

            if (actualCurrent > requestedCurrent && requestedCurrent < 6)
                return requestedCurrent;

            return actualCurrent;
        }

        public static int CalculatePhases(int power, int voltage, int current)
        {
            if (power <= 0 || voltage <= 0 || current <= 0 )
                return 0;

            int phases = Convert.ToInt32(Math.Truncate(Math.Truncate((power * 1000.0 + 500) / voltage / current))+0.3);
            
            if (phases > 3)
                return 3;

            if (phases < 1)
                return 1;
            
            return phases;
        }
        
        public static int CalculatePower(int voltage, int phases, int current)
        {
            if (voltage < 0 || phases < 1 || current < 1)
                return 0;
                       
            return phases * voltage * current;
        }

        public static DateTime UnixToDateTime(long t)
        {
            DateTime dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            dt = dt.AddMilliseconds(t);
            dt = dt.ToLocalTime();
            return dt;

        }

        public static int CountPos()
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("Select max(id) from pos", con))
                {
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        object o = dr[0];
                        if (o == DBNull.Value)
                            return 0;

                        return Convert.ToInt32(dr[0], Tools.ciEnUS);
                    }
                }
            }

            return 0;
        }

        public int GetMaxPosid(bool withReverseGeocoding = true)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(id)
FROM
    pos
WHERE
    CarID = @CarID", con))
                {
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read() && dr[0] != DBNull.Value)
                    {
                        int pos = Convert.ToInt32(dr[0], Tools.ciEnUS);
                        if (withReverseGeocoding)
                        {
                            UpdateAddress(car, pos);
                        }

                        if (car.FleetAPI)
                            UpdatePosFromCurrentJSON(pos);

                        return pos;
                    }
                }
            }

            return 0;
        }

        public int GetMaxPosidLatLng(out double lat, out double lng)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    lat,
    lng
FROM
    pos
WHERE
    id IN(
        SELECT
            MAX(id)
        FROM
            pos
        WHERE
            CarID = @CarID
    )", con))
                {
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read() && dr[0] != DBNull.Value)
                    {
                        _ = double.TryParse(dr[1].ToString(), out lat);
                        _ = double.TryParse(dr[2].ToString(), out lng);
                        return Convert.ToInt32(dr[0], Tools.ciEnUS);
                    }
                }
            }
            lat = double.NaN;
            lng = double.NaN;
            return 0;
        }

        public int GetMaxChargeid(out DateTime chargeStart, out double? charge_energy_added)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    datum,
    charge_energy_added
FROM
    charging
WHERE
    CarID = @CarID
ORDER BY
    datum DESC
LIMIT 1", con))
                {
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read() && dr[0] != DBNull.Value && dr[1] != DBNull.Value)
                    {
                        if (!DateTime.TryParse(dr[1].ToString(), out chargeStart))
                        {
                            chargeStart = DateTime.Now;
                        }

                        charge_energy_added = Convert.ToDouble(dr[2]);

                        return Convert.ToInt32(dr[0], Tools.ciEnUS);
                    }
                }
            }
            chargeStart = DateTime.Now;
            charge_energy_added = null;
            return 0;
        }

        internal int GetMaxChargingstateId(out double lat, out double lng, out DateTime UnplugDate, out DateTime EndDate)
        {
            UnplugDate = DateTime.MinValue;
            EndDate = DateTime.MinValue;
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    chargingstate.id,
    lat,
    lng,
    UnplugDate,
    EndDate
FROM
    chargingstate
JOIN
    pos
ON
    chargingstate.pos = pos.id
WHERE
    chargingstate.id IN(
    SELECT
        MAX(id)
    FROM
        chargingstate
    WHERE
        carid = @CarID
)", con))
                {
                    cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read() && dr[0] != DBNull.Value && dr[1] != DBNull.Value && dr[2] != DBNull.Value)
                    {
                        if (!double.TryParse(dr[1].ToString(), out lat)) { lat = double.NaN; }
                        if (!double.TryParse(dr[2].ToString(), out lng)) { lng = double.NaN; }
                        if (!DateTime.TryParse(dr[3].ToString(), out UnplugDate)) { UnplugDate = DateTime.MinValue; }
                        if (!DateTime.TryParse(dr[4].ToString(), out EndDate)) { EndDate = DateTime.MinValue; }
                        return Convert.ToInt32(dr[0], Tools.ciEnUS);
                    }
                }
            }
            lat = double.NaN;
            lng = double.NaN;
            return 0;
        }

        internal void SetCarVersion(string car_version)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
INSERT
    car_version(
        StartDate,
        VERSION,
        CarID
    )
VALUES (
    @StartDate,
    @version,
    @CarID
)", con))
                    {
                        cmd.Parameters.AddWithValue("@StartDate", DateTime.Now);
                        cmd.Parameters.AddWithValue("@version", car_version);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, car_version);
            }
        }

        internal string GetLastCarVersion()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    VERSION
FROM
    car_version
WHERE
    CarId = @CarID
ORDER BY
    id DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            return dr[0].ToString();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, "GetLastCarVersion");
                car.Log(ex.ToString());
            }

            return "";
        }

        public static string GetVersion()
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("SELECT @@version", con))
                {
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        return dr[0].ToString();
                    }
                }
            }

            return "NULL";
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static bool TableExists(string table)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand($@"
                    SELECT
                        *
                    FROM
                        information_schema.tables
                    WHERE
                        table_name = '{table}'", con))
                {
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static string GetColumnType(string table, string column)
        {
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    DATA_TYPE
FROM
    INFORMATION_SCHEMA.COLUMNS
WHERE
    table_name = '{table}'
    AND COLUMN_NAME = '{column}'", con))
                {
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        return dr[0].ToString();
                    }
                }
            }

            return string.Empty;
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static bool ColumnExists(string table, string column)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SHOW COLUMNS FROM `" + table + "` LIKE '" + column + "';", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            return true;
                        }
                    }
                }
            } catch (MySqlException ex)
            {
                if (ex.Number == 1146)  // Table doesn't exist
                    return false;

                throw;
            }

            return false;
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static int ExecuteSQLQuery(string sql, int timeout = 30)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();

                    // a DDL waiting for the table metadata lock blocks every other statement on that table
                    // for the MariaDB default of 8 hours and stops the drive handling of Teslalogger. The
                    // index and column tasks of the update repeat the statement at the next start.
                    if (sql.TrimStart().StartsWith("alter", System.StringComparison.OrdinalIgnoreCase))
                    {
                        using (MySqlCommand lockCmd = new MySqlCommand("SET SESSION lock_wait_timeout = 120", con))
                            lockCmd.ExecuteNonQuery();
                    }

                    using (MySqlCommand cmd = new MySqlCommand(sql, con))
                    {
                        if (timeout != 30)
                        {
                            cmd.CommandTimeout = timeout;
                        }
                        return SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in: " + sql);
                Logfile.ExceptionWriter(ex, sql);
                throw;
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static async Task<int> ExecuteSQLQueryAsync(string sql, int timeout = 30)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    await con.OpenAsync();
                    using (MySqlCommand cmd = new MySqlCommand(sql, con))
                    {
                        if (timeout != 30)
                        {
                            cmd.CommandTimeout = timeout;
                        }
                        return await cmd.ExecuteNonQueryAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in: " + sql);
                Logfile.ExceptionWriter(ex, sql);
                throw;
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        public static object ExecuteSQLScalar(string sql, int timeout = 30)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(sql, con))
                    {
                        if (timeout != 30)
                        {
                            cmd.CommandTimeout = timeout;
                        }
                        return SQLTracer.TraceSc(cmd);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in: " + sql);
                Logfile.ExceptionWriter(ex, sql);
                throw;
            }
        }

        private void UpdateChargingstate(int chargingStateID, DateTime startDate, int startChargingID, object meter_vehicle_kwh_start, object meter_utility_kwh_start, double charge_energy_added = double.NaN)
        {
            try
            {
                car.Log($"Update Chargingstate {chargingStateID} with new StartDate: {startDate} /  StartChargingID: {startChargingID} / charge_energy_added: {charge_energy_added} meter_vehicle_kwh_start: {meter_vehicle_kwh_start} / meter_utility_kwh_start: {meter_utility_kwh_start}");

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    StartDate = @StartDate,
    StartChargingID = @StartChargingID,
    meter_vehicle_kwh_start = @meter_vehicle_kwh_start,
    meter_utility_kwh_start = @meter_utility_kwh_start
WHERE
    id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", chargingStateID);
                        cmd.Parameters.AddWithValue("@StartDate", startDate);
                        cmd.Parameters.AddWithValue("@StartChargingID", startChargingID);
                        cmd.Parameters.AddWithValue("@meter_vehicle_kwh_start", meter_vehicle_kwh_start);
                        cmd.Parameters.AddWithValue("@meter_utility_kwh_start", meter_utility_kwh_start);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                    switch (charge_energy_added)
                    {
                        case double.NegativeInfinity:
                            // handle special case: set charge_energy_added to DBNull
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    charge_energy_added = @charge_energy_added 
WHERE
    id = @id", con))
                            {
                                cmd.Parameters.AddWithValue("@id", chargingStateID);
                                cmd.Parameters.AddWithValue("@charge_energy_added", DBNull.Value);
                                _ = SQLTracer.TraceNQ(cmd, out _);
                            }
                            break;
                        case double.NaN:
                            // no value set --> do nothing
                            break;
                        default:
                            // some value set --> set value
                            using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    charge_energy_added = @charge_energy_added 
WHERE
    id = @id", con))
                            {
                                cmd.Parameters.AddWithValue("@id", chargingStateID);
                                cmd.Parameters.AddWithValue("@charge_energy_added", charge_energy_added);
                                _ = SQLTracer.TraceNQ(cmd, out _);
                            }
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, chargingStateID.ToString(Tools.ciEnUS));
                car.Log(ex.ToString());
            }
        }

        private void DeleteChargingstate(int chargingstate_id)
        {
            try
            {
                car.Log($"Delete Chargingstate {chargingstate_id}");

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
DELETE
FROM
    chargingstate
WHERE
    id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", chargingstate_id);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, chargingstate_id.ToString(Tools.ciEnUS));
                car.Log(ex.ToString());
            }
        }

        internal int GetScanMyTeslaSignalsLastWeek()
        {
            string cacheKey = "GetScanMyTeslaSignalsLastWeek_" + car.CarInDB;
            object cacheValue = MemoryCache.Default.Get(cacheKey);
            if (cacheValue != null)
            {
                return (int)cacheValue;
            }

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    COUNT(*)
FROM
    can
WHERE
    CarID = @CarID
    AND datum >= DATE(NOW()) - INTERVAL 7 DAY", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            int count = Convert.ToInt32(dr[0], Tools.ciEnUS);

                            MemoryCache.Default.Add(cacheKey, count, DateTime.Now.AddHours(4));
                            return count;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, "GetScanMyTeslaPacketsLastWeek");
                car.Log(ex.ToString());
            }
            return 0;
        }

        internal int GetScanMyTeslaPacketsLastWeek()
        {
            string cacheKey = "GetScanMyTeslaPacketsLastWeek_" + car.CarInDB;
            object cacheValue = MemoryCache.Default.Get(cacheKey);
            if (cacheValue != null)
            {
                return (int)cacheValue;
            }

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    COUNT(*)
FROM
    (
    SELECT
        COUNT(*) AS cnt
    FROM
        can
    WHERE
        CarID = @CarID
        AND datum >= DATE(NOW()) - INTERVAL 7 DAY
    GROUP BY
        UNIX_TIMESTAMP(datum)) AS T1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader r = SQLTracer.TraceDR(cmd);
                        if (r.Read())
                        {
                            int count = Convert.ToInt32(r[0], Tools.ciEnUS);

                            MemoryCache.Default.Add(cacheKey, count, DateTime.Now.AddHours(4));
                            return count;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, "GetScanMyTeslaPacketsLastWeek");
                car.Log(ex.ToString());
            }
            return 0;
        }

        public int GetAvgMaxRage()
        {
            string cacheKey = "GetAvgMaxRage_" + car.CarInDB;
            object cacheValue = MemoryCache.Default.Get(cacheKey);
            if (cacheValue != null)
            {
                return (int)cacheValue;
            }

            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    AVG(charging_End.ideal_battery_range_km / charging_End.battery_level * 100) AS 'TRmax'
FROM
    charging
INNER JOIN
    chargingstate
ON
    charging.id = chargingstate.StartChargingID
INNER JOIN
    pos
ON
    chargingstate.pos = pos.id
LEFT OUTER JOIN
    charging AS charging_End
ON
    chargingstate.EndChargingID = charging_End.id
WHERE
    chargingstate.CarID = @CarID
    AND chargingstate.StartDate > SUBDATE(NOW(), INTERVAL 60 DAY)
    AND TIMESTAMPDIFF(MINUTE, chargingstate.StartDate, chargingstate.EndDate) > 3
    AND pos.odometer > 1", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr[0] == DBNull.Value)
                            {
                                MemoryCache.Default.Add(cacheKey, 0, DateTime.Now.AddMinutes(5));
                                return 0;
                            }

                            int count = Convert.ToInt32(dr[0], Tools.ciEnUS);
                            MemoryCache.Default.Add(cacheKey, count, DateTime.Now.AddHours(1));
                            return count;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.ExceptionWriter(ex, "GetAvgMaxRage");
                car.Log(ex.ToString());
            }
            return 0;
        }

        virtual public async Task<string> UpdateCountryCodeAsync()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    lat,
    lng
FROM
    pos
WHERE
    id = (
        SELECT
            MAX(id)
        FROM
            pos
        WHERE
            CarID = @CarID
    )", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        var dr = await cmd.ExecuteReaderAsync();
                        if (await dr.ReadAsync())
                        {
                            double lat = Convert.ToDouble(dr[0], Tools.ciEnUS);
                            double lng = Convert.ToDouble(dr[1], Tools.ciEnUS);
                            dr.Close();

                            await WebHelper.ReverseGecocodingAsync(car, lat, lng, true, false);
                            return car.CurrentJSON.current_country_code;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }

            return "";
        }

        public static DataTable GetCarsByTokenAge(bool descending=false)
        {
            return GetCars($"tesla_token_expire {(descending?"DESC":"ASC")}");
        }

        public static DataTable GetCars()
        {
            return GetCars("id");
        }
        
        private static DataTable GetCars(string orderByCol)
        {
            DataTable dt = new DataTable();

            // defense against SQLInjection
            if(!Regex.IsMatch(orderByCol, @"^\w+$"))
            {
                orderByCol = "id";
            }

            try
            {
                using (MySqlDataAdapter da = new MySqlDataAdapter($@"
SELECT
    *
FROM
    cars
ORDER BY
    {orderByCol}", DBConnectionstring))
                {
                    _ = SQLTracer.TraceDA(dt, da);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return dt;
        }

        public static DataTable GetCarDT(int id)
        {
            DataTable dt = new DataTable();

            try
            {
                using (MySqlDataAdapter da = new MySqlDataAdapter(@"
                    SELECT
                        *
                    FROM
                        cars
                    where id="+id, DBConnectionstring))
                {
                    _ = SQLTracer.TraceDA(dt, da);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return dt;
        }

        public static DataRow GetCar(int id)
        {
            using (DataTable dt = new DataTable())
            {
                try
                {
                    using (MySqlDataAdapter da = new MySqlDataAdapter(@"
SELECT
    *
FROM
    cars
WHERE
    id = @id", DBConnectionstring))
                    {
                        da.SelectCommand.Parameters.AddWithValue("@id", id);
                        _ = SQLTracer.TraceDA(dt, da);

                        if (dt.Rows.Count == 1)
                        {
                            return dt.Rows[0];
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }
            }

            return null;
        }

        public static DataRow GetCar(string vin)
        {
            using (DataTable dt = new DataTable())
            {
                try
                {
                    using (MySqlDataAdapter da = new MySqlDataAdapter(@"
SELECT
    *
FROM
    cars
WHERE
    id = @id", DBConnectionstring))
                    {
                        da.SelectCommand.Parameters.AddWithValue("@vin", vin);
                        _ = SQLTracer.TraceDA(dt, da);

                        if (dt.Rows.Count == 1)
                        {
                            return dt.Rows[0];
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }
            }

            return null;
        }

        [SuppressMessage("Security", "CA2100:SQL-Abfragen auf Sicherheitsrisiken überprüfen", Justification = "<Pending>")]
        public void GetAvgConsumption(out double sumkm, out double avgkm, out double kwh100km, out double avgsocdiff, out double maxkm)
        {
            sumkm = 0;
            avgkm = 0;
            kwh100km = 0;
            avgsocdiff = 0;
            maxkm = 0;

            try
            {
                using (DataTable dt = new DataTable())
                {
                    string sql = @"
SELECT
    SUM(km_diff) AS sumkm,
    AVG(km_diff) AS avgkm,
    AVG(avg_consumption_kwh_100km) AS kwh100km,
    AVG(pos.battery_level - posend.battery_level) AS avgsocdiff,
    AVG(km_diff / (pos.battery_level - posend.battery_level) * 100) AS maxkm
FROM
    trip
JOIN
    pos
ON
    trip.startposid = pos.id
JOIN
    pos AS posend
ON
    trip.endposid = posend.id
WHERE
    km_diff BETWEEN 100 AND 800
    AND pos.battery_level IS NOT NULL
    AND trip.carid = " + car.CarInDB;

                    using (MySqlDataAdapter da = new MySqlDataAdapter(sql, DBConnectionstring))
                    {
                        _ = SQLTracer.TraceDA(dt, da);

                        if (dt.Rows.Count == 1)
                        {
                            var r = dt.Rows[0];

                            if (r["sumkm"] == DBNull.Value)
                            {
                                car.Log($"GetAvgConsumption: nothing found!!!");
                                return;
                            }

                            sumkm = Math.Round((double)r["sumkm"], 1);
                            avgkm = Math.Round((double)r["avgkm"], 1);
                            kwh100km = Math.Round((double)r["kwh100km"], 1);
                            avgsocdiff = Math.Round((double)r["avgsocdiff"], 1);
                            maxkm = Math.Round((double)r["maxkm"], 1);

                            car.Log($"GetAvgConsumption: sumkm: {sumkm}; avgkm: {avgkm}; kwh/100km: {kwh100km}; avgsocdiff: {avgsocdiff}; maxkm: {maxkm}");
                        }
                    }
                    dt.Clear();
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                car.Log(ex.ToString());
            }
        }

        DataTable GetLatestDC_Charging_with_50PercentSOC()
        {
            DataTable dt = new DataTable();
            string sql = @"
SELECT
    c1.Datum AS sd,
    c2.Datum AS ed,
    chargingstate.carid
FROM
    chargingstate
JOIN
    charging c1
ON
    c1.id = startchargingid
JOIN
    charging c2
ON
    c2.id = endchargingid
WHERE
    max_charger_power > 30
    AND c1.battery_level < 50
    AND c2.battery_level > 50
    AND chargingstate.carid = @carid
ORDER BY
    chargingstate.startdate DESC
LIMIT 5";

            using (MySqlDataAdapter da = new MySqlDataAdapter(sql, DBConnectionstring))
            {
                da.SelectCommand.Parameters.AddWithValue("@carid", car.CarInDB);
                _ = SQLTracer.TraceDA(dt, da);
            }

            return dt;
        }

        virtual public double GetVoltageAt50PercentSOC(out DateTime start, out DateTime ende)
        {
            start = DateTime.MinValue;
            ende = DateTime.MinValue;

            try
            {
                using (DataTable dt = GetLatestDC_Charging_with_50PercentSOC())
                {
                    string sql = @"
SELECT
    AVG(charger_voltage)
FROM
    charging
WHERE
    carid = @carid
    AND Datum BETWEEN @start AND @ende
    AND charger_voltage > 300";

                    foreach (DataRow dr in dt.Rows)
                    {
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(sql, con))
                            {
                                start = (DateTime)dr["sd"];
                                ende = (DateTime)dr["ed"];

                                cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                                cmd.Parameters.AddWithValue("@start", start);
                                cmd.Parameters.AddWithValue("@ende", ende);
                                object ret = SQLTracer.TraceSc(cmd);

                                if (ret == DBNull.Value)
                                {
                                    continue;
                                }

                                return Convert.ToDouble(ret, Tools.ciEnUS);
                            }
                        }
                    }
                    dt.Clear();
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }
            return 0;
        }

        public static object DBNullIfEmptyOrZero(object val)
        {
            if (val is String s && s.Length == 0)
                return DBNull.Value;

            if (val == null)
                return DBNull.Value;

            String temp = val.ToString();
            if (val.ToString() == "0" || val.ToString() == "0.00")
                return DBNull.Value;

            return val;
        }

        public static object DBNullIfEmpty(object val)
        {
            if (val is String s && s.Length == 0)
                return DBNull.Value;

            if (val == null)
                return DBNull.Value;

            if (val is Newtonsoft.Json.Linq.JValue j && !j.HasValues)
                return DBNull.Value;

            return val;
        }

        public static bool IsZero(string val)
        {
            if (val == null || val.Length == 0)
            {
                return false;
            }

            if (double.TryParse(val, out double v))
            {
                if (v == 0)
                {
                    return true;
                }
            }

            return false;
        }

        public static void EnableUTF8mb4()
        {
            // https://mathiasbynens.be/notes/mysql-utf8mb4
            // check database
            Enable_utf8mb4_check_database("teslalogger");
            // check tables
            Enable_utf8mb4_check_tables("teslalogger");
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        private static void Enable_utf8mb4_check_database(string dbname)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    default_character_set_name,
    default_collation_name
FROM
    information_schema.schemata
WHERE SCHEMA_NAME  = '{dbname}'", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr.HasRows && dr[0] != null && dr[1] != null)
                            {
                                if (!dr[0].ToString().Equals("utf8mb4", StringComparison.Ordinal)
                                    || !dr[1].ToString().Equals("utf8mb4_unicode_ci", StringComparison.Ordinal))
                                {
                                    Enable_utf8mb4_alter_database(dbname);
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        private static void Enable_utf8mb4_alter_database(string dbname)
        {
            // ALTER DATABASE database_name CHARACTER SET = utf8mb4 COLLATE = utf8mb4_unicode_ci;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    Logfile.Log($"ALTER DATABASE {dbname} CHARACTER SET = utf8mb4 COLLATE = utf8mb4_unicode_ci");
                    UpdateTeslalogger.AssertAlterDB();
                    _ = ExecuteSQLQuery($@"
ALTER DATABASE {dbname}
CHARACTER SET = utf8mb4
COLLATE = utf8mb4_unicode_ci", 300);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        private static void Enable_utf8mb4_check_tables(string dbname)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    TABLE_NAME,
    TABLE_COLLATION
FROM
    information_schema.TABLES
WHERE
    TABLE_SCHEMA = '{dbname}'
    AND TABLE_TYPE = 'BASE TABLE'", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (dr.HasRows && dr[0] != null && dr[1] != null)
                            {
                                if (!dr[1].ToString().Equals("utf8mb4_unicode_ci", StringComparison.Ordinal))
                                {
                                    Enable_utf8mb4_alter_table(dbname, dr[0].ToString());
                                }
                                // check columns in table
                                Enable_utf8mb4_check_columns(dbname, dr[0].ToString());
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        private static void Enable_utf8mb4_alter_table(string dbname, string tablename)
        {
            // ALTER TABLE table_name CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    Logfile.Log($"ALTER TABLE {dbname}.{tablename} CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
                    UpdateTeslalogger.AssertAlterDB();
                    _ = ExecuteSQLQuery($@"
ALTER TABLE {dbname}.{tablename}
CONVERT TO CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci", 3000);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities")]
        private static void Enable_utf8mb4_check_columns(string dbname, string tablename)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    COLUMN_NAME,
    CHARACTER_SET_NAME,
    COLLATION_NAME,
    COLUMN_TYPE
FROM
    INFORMATION_SCHEMA.COLUMNS
WHERE
    TABLE_SCHEMA = '{dbname}'
    AND TABLE_NAME = '{tablename}'
    AND DATA_TYPE = 'varchar'", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (dr.HasRows && dr[0] != null && dr[1] != null && dr[2] != null)
                            {
                                if (!dr[1].ToString().Equals("utf8mb4", StringComparison.Ordinal)
                                    || !dr[2].ToString().Equals("utf8mb4_unicode_ci", StringComparison.Ordinal))
                                {
                                    Enable_utf8mb4_alter_column(dbname, tablename, dr[0].ToString(), dr[3].ToString());
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        private static void Enable_utf8mb4_alter_column(string dbname, string tablename, string columnname, string columntype)
        {
            // ALTER TABLE `shiftstate` CHANGE `state` `state` VARCHAR(5) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL DEFAULT NULL;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    Logfile.Log($"ALTER TABLE {dbname}.{tablename} CHANGE {columnname} {columnname} {columntype} CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL DEFAULT NULL");
                    UpdateTeslalogger.AssertAlterDB();
                    _ = ExecuteSQLQuery($@"
ALTER TABLE {dbname}.{tablename}
CHANGE {columnname} {columnname} {columntype} CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NULL DEFAULT NULL", 3000);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        internal static void MigrateFloorRound()
        {
            string migrationstatusfile = "migrate_floor_round.txt";

            /*
             * DB stores speed in km/h
             * API has speed in mph
             * rounding takes place twice: car display in km/h -> API speed in mph -> mpt to km/h in TeslaLogger
             * 
             * migrate errors coming from older versions originating from floor() vs. round()
             * 
             */

            if (!File.Exists(migrationstatusfile))
            {
                try
                {
                    StringBuilder migrationlog = new StringBuilder();
                    Logfile.Log("MigrateFloorRound() start");
                    migrationlog.Append($"{DateTime.Now} MigrateFloorRound() start" + Environment.NewLine);

                    // add indexes to speed up things
                    Logfile.Log("MigrateFloorRound() ADD INDEX speed");
                    migrationlog.Append($"{DateTime.Now} ADD INDEX speed" + Environment.NewLine);
                    int sqlresult = ExecuteSQLQuery("ALTER TABLE pos ADD INDEX idx_migration_speed (speed)", 6000);
                    migrationlog.Append($"{DateTime.Now} sqlresult {sqlresult}" + Environment.NewLine);

                    // get max speed

                    int maxspeed_kmh = 0;

                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(speed)
FROM
    pos", con))
                        {
                            MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                            if (dr.Read() && dr[0] != DBNull.Value)
                            {
                                _ = int.TryParse(dr[0].ToString(), out maxspeed_kmh);
                            }
                        }
                        con.Close();
                    }

                    if (maxspeed_kmh == 0)
                    {
                        maxspeed_kmh = 500;
                    }

                    Logfile.Log($"maxspeed_kmh: {maxspeed_kmh}");
                    migrationlog.Append($"maxspeed_kmh: {maxspeed_kmh}" + Environment.NewLine);

                    // migrate floor round error for pos.speed

                    for (int speed_mph = (int)Math.Round(maxspeed_kmh * 0.62137119223733) + 1; speed_mph > 0; speed_mph--)
                    {
                        int speed_floor = (int)(speed_mph * 1.609344); // old conversion
                        int speed_round = (int)Tools.MphToKmhRounded(speed_mph); // new conversion
                        if (speed_floor != speed_round)
                        {
                            DateTime start = DateTime.Now;
                            Logfile.Log($"MigrateFloorRound(): speed {speed_floor} -> {speed_round}");
                            migrationlog.Append($"{DateTime.Now} speed {speed_floor} -> {speed_round}" + Environment.NewLine);
                            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                            {
                                con.Open();
                                using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    pos
SET
    speed = @speedround
WHERE
    speed = @speedfloor", con))
                                {
                                    cmd.Parameters.Add("speedround", MySqlDbType.Int32).Value = speed_round;
                                    cmd.Parameters.Add("speedfloor", MySqlDbType.Int32).Value = speed_floor;
                                    int updated_rows = SQLTracer.TraceNQ(cmd, out _);
                                    Logfile.Log($" rows updated: {updated_rows} duration: {(DateTime.Now - start).TotalMilliseconds}ms");
                                    migrationlog.Append($"{DateTime.Now} rows updated: {updated_rows} duration: {(DateTime.Now - start).TotalMilliseconds}ms" + Environment.NewLine);
                                }
                                con.Close();
                            }
                        }
                    }

                    // update all drivestate statistics
                    foreach (Car c in Car.Allcars)
                    {
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    StartPos,
    EndPos
FROM
    drivestate
WHERE
    CarID = @CarID", con))
                            {
                                cmd.Parameters.Add("@CarID", MySqlDbType.UByte).Value = c.CarInDB;
                                MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                                while (dr.Read())
                                {
                                    if (dr[0] != null && int.TryParse(dr[0].ToString(), out int startpos)
                                        && dr[1] != null && int.TryParse(dr[1].ToString(), out int endpos))
                                    {
                                        DateTime start = DateTime.Now;
                                        c.DbHelper.UpdateDriveStatistics(startpos, endpos, false);
                                        c.Log($"UpdateDriveStatistics: {startpos} -> {endpos} duration: {(DateTime.Now - start).TotalMilliseconds}ms");
                                        migrationlog.Append($"{DateTime.Now} {c.CarInDB}# UpdateDriveStatistics: {startpos} -> {endpos} duration: {(DateTime.Now - start).TotalMilliseconds}ms" + Environment.NewLine);
                                    }
                                }
                            }
                        }
                    }

                    // remove indexes
                    Logfile.Log("MigrateFloorRound() DROP INDEX speed");
                    migrationlog.Append($"{DateTime.Now} DROP INDEX speed" + Environment.NewLine);
                    sqlresult = ExecuteSQLQuery("ALTER TABLE pos DROP INDEX idx_migration_speed", 6000);
                    migrationlog.Append($"{DateTime.Now} sqlresult {sqlresult}" + Environment.NewLine);

                    // cleanup DB files
                    Logfile.Log("MigrateFloorRound() REBUILD");
                    migrationlog.Append($"{DateTime.Now} REBUILD" + Environment.NewLine);
                    sqlresult = ExecuteSQLQuery("ALTER TABLE pos FORCE", 6000);
                    migrationlog.Append($"{DateTime.Now} sqlresult {sqlresult}" + Environment.NewLine);

                    Logfile.Log("MigrateFloorRound() finished");
                    migrationlog.Append($"{DateTime.Now} MigrateFloorRound() finished" + Environment.NewLine);

                    // persist that migration ran successful to prevent another run
                    File.WriteAllText(migrationstatusfile, migrationlog.ToString());
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Tools.DebugLog("Exception MigrateFloorRound()", ex);
                }
            }
        }

        private void CloseChargingState(int openChargingState)
        {
            object meter_vehicle_kwh_end = DBNull.Value;
            object meter_utility_kwh_end = DBNull.Value;
            object session_price_end = DBNull.Value;

            try
            {
                var v = ElectricityMeterBase.Instance(car);
                if (v != null)
                {
                    meter_vehicle_kwh_end = v.GetVehicleMeterReading_kWh();
                    meter_utility_kwh_end = v.GetUtilityMeterReading_kWh();
                    session_price_end = v.GetSessionPrice();

                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Logfile.Log(ex.ToString());
            }

            try
            {
                car.Log($"CloseChargingState id:{openChargingState}");
                StaticMapService.CreateChargingMapOnChargingCompleted(car.CarInDB);
                int chargeID = GetMaxChargeid(out DateTime chargeEnd, out double? _);
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    chargingstate
SET
    EndDate = @EndDate,
    EndChargingID = @EndChargingID,
    meter_vehicle_kwh_end = @meter_vehicle_kwh_end,
    meter_utility_kwh_end = @meter_utility_kwh_end,
    meter_vehicle_kwh_sum = @meter_vehicle_kwh_end - meter_vehicle_kwh_start,
    meter_utility_kwh_sum = @meter_utility_kwh_end - meter_utility_kwh_start,
    cost_kwh_meter_invoice = @meter_vehicle_kwh_end - meter_vehicle_kwh_start,
    cost_per_session = @cost_per_session
WHERE
    id = @ChargingStateID
    AND CarID = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@EndDate", chargeEnd);
                        cmd.Parameters.AddWithValue("@EndChargingID", chargeID);
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@ChargingStateID", openChargingState);
                        cmd.Parameters.AddWithValue("@meter_vehicle_kwh_end", meter_vehicle_kwh_end);
                        cmd.Parameters.AddWithValue("@meter_utility_kwh_end", meter_utility_kwh_end);
                        cmd.Parameters.AddWithValue("@cost_per_session", session_price_end);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                car.CreateExceptionlessClient(ex).Submit();
                Tools.DebugLog($"Exception during CloseChargingState(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during CloseChargingState()");
            }
            if (car.GetTeslaAPIState().GetString("charging_state", out string chargingState) && chargingState == "Disconnected")
            {
                UpdateUnplugDate();
            }
            else
            {
                Tools.DebugLog($"CloseChargingState() charging_state:{chargingState}");
            }

        }

        public static string GetJQueryDataTableJSON(string sql)
        {
            string json = "";
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(sql, con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        json = DBHelper.GetJQueryDataTableJSON(dr);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return json;
        }

        public static string GetJQueryDataTableJSON(MySqlDataReader dr)
        {
            var o = new Dictionary<String, object>();

            var aaData = new List<object>();
            o.Add("aaData", aaData);

            int rows = 0;
            while (dr.Read())
            {
                rows++;
                var r = new Dictionary<String, object>();
                for (int x = 0; x < dr.FieldCount; x++)
                {
                    r.Add(dr.GetName(x), dr.GetValue(x));
                }

                aaData.Add(r);
            }

            o.Add("iTotalRecords", rows);
            o.Add("iTotalDisplayRecords", rows);

            var json = JsonConvert.SerializeObject(o);
            return json;
        }

        internal static int GetNextAvailableCarID()
        {
            int newid = 1;
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();

                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(a) +1
FROM
    (
    SELECT
        MAX(id) AS a
    FROM
        cars
    UNION ALL
    SELECT
        MAX(carid) AS a
    FROM
        pos
) AS t", con))
                {
                    object oid = SQLTracer.TraceSc(cmd);
                    if (oid != null)
                    {
                        newid = Convert.ToInt32(oid);
                    }
                }
            }
            return newid;
        }

        internal static decimal InsertNewCar(string email, string password, int teslacarid, bool freesuc, string access_token, string refresh_token, string vin, string display_name, bool fleetAPI)
        {
            Logfile.Log($"Insert new Car: {display_name}, VIN: {vin}, TeslaCarId: {teslacarid}");
            int newid = GetNextAvailableCarID();
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (var cmd2 = new MySqlCommand("insert cars (id, tesla_name, tesla_password, tesla_carid, display_name, freesuc, tesla_token, refresh_token, vin, fleetAPI) values (@id, @tesla_name, @tesla_password, @tesla_carid, @display_name, @freesuc,  @tesla_token, @refresh_token, @vin, @fleetAPI)", con))
                {
                    cmd2.Parameters.AddWithValue("@id", newid);
                    cmd2.Parameters.AddWithValue("@tesla_name", email);
                    cmd2.Parameters.AddWithValue("@tesla_password", password);
                    cmd2.Parameters.AddWithValue("@tesla_carid", teslacarid);
                    cmd2.Parameters.AddWithValue("@display_name", display_name);
                    cmd2.Parameters.AddWithValue("@freesuc", freesuc ? 1 : 0);
                    cmd2.Parameters.AddWithValue("@tesla_token", access_token);
                    cmd2.Parameters.AddWithValue("@refresh_token", refresh_token);
                    cmd2.Parameters.AddWithValue("@vin", vin);
                    cmd2.Parameters.AddWithValue("@fleetAPI", fleetAPI);
                    _ = SQLTracer.TraceNQ(cmd2, out _);

#pragma warning disable CA2000 // Objekte verwerfen, bevor Bereich verloren geht
                    Car nc = new Car(Convert.ToInt32(newid), email, password, teslacarid, access_token, DateTime.Now, "", "", "", "", display_name, vin, "", null, fleetAPI);
#pragma warning restore CA2000 // Objekte verwerfen, bevor Bereich verloren geht
                }
            }
            return newid;
        }

        public static DataTable GetAllChargingstates()
        {
            var dt = new DataTable();

            MySqlDataAdapter da = new MySqlDataAdapter(@"SELECT chargingstate.id, StartDate, EndDate, address, lat, lng, charge_energy_added, country, co2_g_kWh
                FROM chargingstate join pos on chargingstate.pos = pos.id 
                order by lat, lng", DBHelper.DBConnectionstring);
            da.Fill(dt);

            return dt;
        }

        internal static async Task UpdateCO2Async()
        {
            try
            {
                Logfile.Log("UpdateCO2");

                CO2 co2 = new CO2();

                double lastLat = 0;
                double lastLng = 0;
                string lastCountry = "";
                string lastAddress = "";

                string calculateCountry = "";
                DateTime? calculateDate = null;

                var dt = GetAllChargingstates();
                foreach (DataRow dr in dt.Rows)
                {
                    Thread.Sleep(10);

                    calculateCountry = "";
                    calculateDate = null;

                    try
                    {

                        if (dr["country"] == DBNull.Value)
                        {
                            double lat = Convert.ToDouble(dr["lat"]);
                            double lng = Convert.ToDouble(dr["lng"]);
                            string address = dr["address"].ToString();
                            string country = "";
                            DateTime dateTime = (DateTime)dr["StartDate"];

                            var age = DateTime.Now - dateTime;
                            if (age.TotalHours < 5) // current data might not be available
                                continue;

                            if (!String.IsNullOrEmpty(lastCountry))
                            {
                                double distance = Geofence.GetDistance(lastLng, lastLat, lng, lat);
                                if (distance < 5000)
                                {
                                    country = lastCountry;
                                    Logfile.Log($"country from last pos: {country} - distance: {distance}m - Address 1: {lastAddress} / Address 2: {address}");
                                }
                            }

                            if (String.IsNullOrEmpty(country))
                                country = WebHelper.ReverseGecocodingCountryAsync(lat, lng).Result;

                            if (!String.IsNullOrEmpty(country))
                            {
                                int id = Convert.ToInt32(dr["id"]);
                                dr["country"] = country;
                                dr.AcceptChanges();

                                calculateCountry = country;
                                calculateDate = dateTime;

                                int c = await co2.GetDataAsync(country, dateTime);
                                UpdateChargingStateCountryCO2(id, country, c);

                                lastLat = lat;
                                lastLng = lng;
                                lastCountry = country;
                                lastAddress = address;
                            }
                        }
                        else
                        {
                            if (dr["country"].ToString().Length > 0)
                            {
                                lastLat = Convert.ToDouble(dr["lat"]);
                                lastLng = Convert.ToDouble(dr["lng"]);
                                lastCountry = dr["country"].ToString();
                                lastAddress = dr["address"].ToString();

                                if (dr["co2_g_kWh"] == DBNull.Value)
                                {
                                    int id = Convert.ToInt32(dr["id"]);
                                    DateTime dateTime = (DateTime)dr["StartDate"];

                                    calculateCountry = lastCountry;
                                    calculateDate = dateTime;

                                    int c = await co2.GetDataAsync(lastCountry, dateTime);
                                    if (c > 0)
                                    {
                                        UpdateChargingStateCountryCO2(id, lastCountry, c);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logfile.Log(ex.ToString());
                        ex.ToExceptionless().FirstCarUserID().AddObject(calculateCountry).AddObject(calculateDate).Submit();
                    }
                }

                Logfile.Log("UpdateCO2 finish");
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
            }
        }

        private static void UpdateChargingStateCountryCO2(int ChargingStateID, string country, int CO2)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE 
  chargingstate 
SET 
  country = @country, co2_g_kWh = @co2
WHERE 
  id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@country", country);
                        cmd.Parameters.AddWithValue("@id", ChargingStateID);
                        cmd.Parameters.AddWithValue("@co2", CO2 == 0 ? (object)DBNull.Value : (object)CO2);
                        int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                        Logfile.Log($"UpdateChargingStateCountry({ChargingStateID}): {rowsUpdated} rows updated");
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Tools.DebugLog($"Exception during DBHelper.UpdateChargingStateCountryCO2(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.UpdateChargingStateCountryCO2()");
            }
        }

        internal int FindChargingStateIDByStartDate(DateTime dtStart)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    chargingstate
WHERE
    CarID = @CarID
    AND ABS(TIMEDIFF(StartDate, @DTStart)) < 1800
ORDER BY
    ABS(TIMEDIFF(StartDate, @DTStart)) ASC
LIMIT 1
", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@DTStart", dtStart.ToString("yyyy-MM-dd HH:mm:ss"));
                        if (int.TryParse(SQLTracer.TraceSc(cmd).ToString(), out int chargingstateid))
                        {
                            return chargingstateid;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Tools.DebugLog($"Exception during DBHelper.FindChargingSessionByStartDate(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.FindChargingSessionByStartDate()");
            }
            return -1;
        }

        internal static string GetSuCNameFromChargingStateID(int chargingstateid)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    pos.address
FROM
    pos
JOIN
    chargingstate ON chargingstate.pos = pos.id
WHERE
    chargingstate.id = @chargingid
", con))
                    {
                        cmd.Parameters.AddWithValue("@chargingid", chargingstateid);
                        return (string)SQLTracer.TraceSc(cmd);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();

                Tools.DebugLog($"Exception during DBHelper.FindChargingSessionByStartDate(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.FindChargingSessionByStartDate()");
            }
            return string.Empty;
        }

        internal List<int> GetSuCChargingStatesWithEmptySessionId()
        {
            List<int> resultList = new List<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
	chargingstate.id
FROM
	chargingstate
JOIN pos on
	chargingstate.pos = pos.id
WHERE
	chargingstate.sessionId IS NULL
	AND chargingstate.CarID = @CarID
	AND (
    	(chargingstate.fast_charger_brand = @brand
		AND (chargingstate.fast_charger_type = @type1
			OR chargingstate.fast_charger_type = @type2))
	OR 
    	(pos.address LIKE '%Supercharger%')
    	)
", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@brand", "Tesla");
                        cmd.Parameters.AddWithValue("@type1", "Tesla");
                        cmd.Parameters.AddWithValue("@type2", "Combo");
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (dr[0] != null && int.TryParse(dr[0].ToString(), out int id))
                            {
                                resultList.Add(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Tools.DebugLog($"Exception during DBHelper.GetSuCChargingStatesWithEmptySessionId(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.GetSuCChargingStatesWithEmptySessionId()");
            }
            Tools.DebugLog($"GetSuCChargingStatesWithEmptySessionId #{car.CarInDB}:{resultList.Count}");
            return resultList;
        }

        internal List<int> GetSuCChargingStatesWithSessionId()
        {
            List<int> resultList = new List<int>();
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id
FROM
    chargingstate
WHERE
    sessionId IS NOT NULL
    AND CarID = @CarID
    AND fast_charger_brand = @brand
    AND (fast_charger_type = @type1 OR fast_charger_type = @type2)
", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);
                        cmd.Parameters.AddWithValue("@brand", "Tesla");
                        cmd.Parameters.AddWithValue("@type1", "Tesla");
                        cmd.Parameters.AddWithValue("@type2", "Combo");
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (dr[0] != null && int.TryParse(dr[0].ToString(), out int id))
                            {
                                resultList.Add(id);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Tools.DebugLog($"Exception during DBHelper.GetSuCChargingStatesWithSessionId(): {ex}");
                Logfile.ExceptionWriter(ex, "Exception during DBHelper.GetSuCChargingStatesWithSessionId()");
            }
            Tools.DebugLog($"GetSuCChargingStatesWithSessionId #{car.CarInDB}:{resultList.Count}");
            return resultList;
        }

        internal static void MigratePosOdometerNullValues()
        {
            Tools.DebugLog("MigratePosOdometerNullValues start");
            try
            {
                if (KVS.Get("MigratePosOdometerNullValuesMaxPosID", out int migratePosOdometerNullValuesMaxPosID) == KVS.NOT_FOUND)
                {
                    migratePosOdometerNullValuesMaxPosID = 0;
                }
                int maxPosID = migratePosOdometerNullValuesMaxPosID;
                // find all pos.id where odometer IS NULL
                List<Tuple<int, int>> IDs = new List<Tuple<int, int>>();
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    carid
FROM
    pos
WHERE
    id > @migratePosOdometerNullValuesMaxPosID
    AND odometer IS NULL", con))
                    {
                        cmd.CommandTimeout = 6000;
                        cmd.Parameters.AddWithValue("@migratePosOdometerNullValuesMaxPosID", migratePosOdometerNullValuesMaxPosID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read() && dr[0] != DBNull.Value
                            && dr[1] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int posid)
                                && int.TryParse(dr[1].ToString(), out int carid))
                            {
                                IDs.Add(new Tuple<int, int>(posid, carid));
                                maxPosID = Math.Max(posid, maxPosID);
                            }
                        }
                    }
                }
                Tools.DebugLog($"MigratePosOdometerNullValues IDs:{IDs.Count}");
                if (IDs.Count == 0)
                {
                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(id)
FROM
    pos", con))
                        {
                            cmd.CommandTimeout = 6000;
                            // on a fresh installation the pos table is empty and MAX(id) is NULL
                            object maxid = SQLTracer.TraceSc(cmd);
                            if (maxid != null && maxid != DBNull.Value)
                            {
                                maxPosID = Convert.ToInt32(maxid);
                            }
                        }
                    }
                }
                else if (IDs.Count > 0)
                {
                    foreach (Tuple<int, int> ID in IDs)
                    {
                        Tools.DebugLog($"MigratePosOdometerNullValues Tuple:{ID.Item1},{ID.Item2}");
                        double lowerOdo = 0;
                        double higherOdo = 0;
                        double odo = 0;
                        //find nearest pos with odometer NOT NULL lower than posid
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    odometer
FROM
    pos
WHERE
    odometer IS NOT NULL
    AND CarID = @CarID
    AND id < @posid
ORDER BY
    id DESC
LIMIT 1", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", ID.Item2);
                                cmd.Parameters.AddWithValue("@posid", ID.Item1);
                                cmd.CommandTimeout = 6000;
                                MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                                if (dr.Read() && dr[0] != DBNull.Value)
                                {
                                    if (double.TryParse(dr[0].ToString(), out double lodo)
                                        && lodo > 0)
                                    {
                                        Tools.DebugLog($"MigratePosOdometerNullValues lowerOdo: {lodo}");
                                        lowerOdo = lodo;
                                    }
                                }
                            }
                        }
                        //find nearest pos with odometer NOT NULL higher than posid
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    odometer
FROM
    pos
WHERE
    odometer IS NOT NULL
    AND CarID = @CarID
    AND id > @posid
ORDER BY
    id ASC
LIMIT 1", con))
                            {
                                cmd.Parameters.AddWithValue("@CarID", ID.Item2);
                                cmd.Parameters.AddWithValue("@posid", ID.Item1);
                                cmd.CommandTimeout = 6000;
                                MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                                if (dr.Read() && dr[0] != DBNull.Value)
                                {
                                    if (double.TryParse(dr[0].ToString(), out double hodo)
                                        && hodo > 0)
                                    {
                                        Tools.DebugLog($"MigratePosOdometerNullValues higherOdo:{hodo}");
                                        higherOdo = hodo;
                                    }
                                }
                            }
                        }
                        // compute average from lower and higher or just take lower?
                        if (lowerOdo > 0 && higherOdo > 0)
                        {
                            odo = (lowerOdo + higherOdo) / 2;
                        }
                        else
                        {
                            odo = lowerOdo;
                        }
                        if (odo > 0)
                        {
                            // update pos.odometer
                            Tools.DebugLog($"MigratePosOdometerNullValues id:{ID.Item1} new odo:{odo}");
                            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                            {
                                con.Open();
                                using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    pos
SET
    odometer = @odometer
WHERE
    id = @id", con))
                                {
                                    cmd.Parameters.AddWithValue("@id", ID.Item1);
                                    cmd.Parameters.AddWithValue("@odometer", odo);
                                    int rowsUpdated = SQLTracer.TraceNQ(cmd, out _);
                                    Tools.DebugLog($"MigratePosOdometerNullValues id:{ID.Item1} new odo:{odo} updated:{rowsUpdated}");
                                }
                            }
                        }
                    }
                }
                KVS.InsertOrUpdate("MigratePosOdometerNullValuesMaxPosID", maxPosID);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private const string kvskey_TelemetryPowerMigrationDone = "MigrateTelemetryPowerUnitDone";
        private const string kvskey_TelemetryPowerMigrationFirstStart = "MigrateTelemetryPowerUnitFirstStart";
        private const string kvskey_TelemetryPowerMigrationTries = "MigrateTelemetryPowerUnitTries";
        private const string kvskey_TelemetryPowerMigrationRetry = "MigrateTelemetryPowerUnitRetry";
        private const string kvskey_TelemetryPowerMigrationStatsFrom = "MigrateTelemetryPowerUnitStatsFrom";
        private const string kvskey_TelemetryPowerMigrationStatsTo = "MigrateTelemetryPowerUnitStatsTo";
        private const string kvskey_TelemetryPowerMigrationUpdateDayCheck = "MigrateTelemetryPowerUnitUpdateDayCheck";
        private const string kvskey_TelemetryPowerMigrationLucidPass = "MigrateTelemetryPowerUnitLucidPass";
        private const string kvskey_TelemetryPowerLucidPassRetry = "MigrateTelemetryPowerUnitLucidPassRetry";

        /// <summary>
        /// Die kvs-Tabelle hält Zeitstempel in einer DATE-Spalte, damit geht die Uhrzeit verloren. Für die
        /// Korrektur von issue #1790 kommt es aber auf die Uhrzeit an: das Auto-Update startet mitten am Tag
        /// und die dann laufende Telemetrie-Fahrt enthält danach wieder korrekte Werte. Diese Zeitstempel
        /// werden deshalb als Millisekunden seit 1.1.1970 in der longvalue-Spalte abgelegt; Einträge, die
        /// schon als Datum existieren, werden beim ersten Lesen übernommen.
        /// </summary>
        /// <param name="key">kvs-Schlüssel</param>
        /// <returns>Gespeicherter Zeitpunkt oder DateTime.MinValue, wenn der Schlüssel nicht existiert</returns>
        private static DateTime GetMigrationTimestamp(string key)
        {
            if (KVS.Get(key, out long milliseconds) == KVS.SUCCESS)
                return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).LocalDateTime;

            if (KVS.Get(key, out DateTime dateOnly) == KVS.SUCCESS)
            {
                SetMigrationTimestamp(key, dateOnly);
                return dateOnly;
            }
            return DateTime.MinValue;
        }

        /// <summary>
        /// Zeitstempel der Korrektur von issue #1790 mit Uhrzeit ablegen, siehe GetMigrationTimestamp()
        /// </summary>
        /// <param name="key">kvs-Schlüssel</param>
        /// <param name="value">Zeitpunkt</param>
        private static void SetMigrationTimestamp(string key, DateTime value) =>
            KVS.InsertOrUpdate(key, new DateTimeOffset(value).ToUnixTimeMilliseconds());

        /// <summary>
        /// SQL expression for pos.power datasets which the Owner-/Fleet API paths cannot have: they always
        /// store an integer kW value multiplied by 1.35962 (InsertPosAsync), so the distance to the nearest
        /// value of that series is at most half a PS. Checked here in integer arithmetic (1.35962 * 100000).
        /// Examples: 136 PS = 100 kW (API), 249 PS = 183.14 kW (can be 183 kW by chance, not detected),
        /// 418 PS = 307.4 kW and 769 PS = 565.6 kW (detected) - see issue #1790
        /// </summary>
        private const string sqlNotApiPowerValue =
            "ABS(power * 100000 - ROUND(power * 100000 / 135962) * 135962) > 50000";

        // 1.63.12.0 (tag 24.02.2026) TelemetryParser.PrintPS()
        private static readonly DateTime telemetryPowerBugStart = new DateTime(2026, 2, 23);

        // 1.63.14.0 PrintPS() * 0.9 "Wirkungsgrad"
        private static readonly DateTime telemetryPowerEfficiencyStart = new DateTime(2026, 5, 12);

        /// <summary>
        /// Must be called at startup before any car thread can insert positions: everything written
        /// before this point was written by a version with the double kW -&gt; PS conversion (issue #1790).
        /// </summary>
        internal static void SetTelemetryPowerMigrationFirstStart()
        {
            try
            {
                if (GetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart) == DateTime.MinValue)
                {
                    DateTime now = DateTime.Now;
                    SetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart, now);
                    Logfile.Log($"MigrateTelemetryPowerUnit() first start of the fixed version: {now:yyyy-MM-dd HH:mm:ss}");
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }
        }

        /// <summary>
        /// Issue #1790: since 1.63.12.0 the fleet telemetry path (TelemetryParser.PrintPS) and the Lucid
        /// path handed power over to InsertPosAsync which had already been converted from kW to PS.
        /// InsertPosAsync converts kW to PS a second time, so pos.power of those datasets is 1.36x too high,
        /// and since 1.63.14.0 additionally by the 0.9 efficiency factor of PrintPS (net 1.2236x).
        /// Datasets of the Owner-/Fleet API are correct and stay untouched.
        ///
        /// Datasets of the API paths are always integer kW multiplied by 1.35962, telemetry datasets are not.
        /// That is used to select the affected datasets: as about three quarter of the wrong values look like
        /// an API value by chance, the datasets of a chain of consecutive datasets are corrected together,
        /// see TelemetryPowerChainBuilder(). The corrected value is snapped to integer kW like the API
        /// datasets, which keeps the migration idempotent when it has to run again after an interruption.
        /// </summary>
        internal static void MigrateTelemetryPowerUnit()
        {
            try
            {
                if (KVS.Get(kvskey_TelemetryPowerMigrationDone, out int migrationDone) == KVS.SUCCESS && migrationDone == 1)
                {
                    // issue #1794: an installation which corrected its datasets with 1.64.3 left the Lucid
                    // cars almost untouched, that correction is repeated once for them
                    CorrectTelemetryPowerLucidChains();
                    CorrectTelemetryPowerUpdateDay();
                    return;
                }

                // a run which only found the DB busy waits some hours instead of running on every start
                if (GetMigrationTimestamp(kvskey_TelemetryPowerMigrationRetry) > DateTime.Now)
                    return;

                // a failing car (e.g. a SQL timeout) must not mark the whole migration as done, but it
                // must not run again on every start of an installation where it always fails either
                int tries = 0;
                if (KVS.Get(kvskey_TelemetryPowerMigrationTries, out int storedTries) == KVS.SUCCESS)
                    tries = storedTries;

                if (tries >= 3)
                {
                    Logfile.Log("MigrateTelemetryPowerUnit() giving up after 3 attempts");
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationDone, 1);
                    return;
                }

                DateTime fixedVersionStart = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart);
                if (fixedVersionStart == DateTime.MinValue)
                    fixedVersionStart = DateTime.Now;

                DateTime bugStart = telemetryPowerBugStart;
                DateTime efficiencyStart = telemetryPowerEfficiencyStart;

                if (fixedVersionStart <= bugStart)
                {
                    // no datasets of the affected versions
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationDone, 1);
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationLucidPass, 1);
                    return;
                }

                // a DDL of the update (ALTER TABLE pos / ALTER TABLE drivestate ADD INDEX) blocks every
                // statement of this migration for up to lock_wait_timeout (8 hours by default) and with
                // them the whole drive handling of Teslalogger. Check first that the tables are free.
                if (!MigrateTelemetryPowerUnitTablesFree())
                {
                    SetMigrationTimestamp(kvskey_TelemetryPowerMigrationRetry, DateTime.Now.AddHours(6));
                    Logfile.Log("MigrateTelemetryPowerUnit() skipped: tables blocked, retried in 6 hours");
                    return;
                }

                // pos datasets of an interrupted run can be corrected while the trip statistics were not
                // recalculated, the affected range is remembered for the next attempt
                DateTime pendingStatsFrom = DateTime.MaxValue;
                DateTime pendingStatsTo = DateTime.MinValue;
                DateTime storedStatsFrom = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsFrom);
                DateTime storedStatsTo = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsTo);
                if (storedStatsFrom != DateTime.MinValue && storedStatsTo != DateTime.MinValue)
                {
                    pendingStatsFrom = storedStatsFrom;
                    pendingStatsTo = storedStatsTo;
                }

                Logfile.Log($"MigrateTelemetryPowerUnit() start, datasets from {bugStart:yyyy-MM-dd} to {fixedVersionStart:yyyy-MM-dd HH:mm:ss}, attempt {tries + 1}");

                tries++;
                KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationTries, tries);

                DateTime migrationStart = DateTime.Now;
                int totalCars = 0;
                int totalRows = 0;
                int totalDrives = 0;
                int errorCars = 0;

                List<Tuple<int, bool>> cars = GetTelemetryPowerMigrationCars();

                int checkedCars = 0;

                foreach (Tuple<int, bool> car in cars)
                {
                    int carID = car.Item1;
                    bool isLucidCar = car.Item2;
                    checkedCars++;

                    DateTime carStart = DateTime.Now;

                    try
                    {
                        CountTelemetryPowerDatasets(carID, bugStart, fixedVersionStart, out int wrongDatasets, out int allDatasets);

                        // a car which was never fed by telemetry has no such dataset at all, but the first
                        // datasets of a telemetry drive can look like an API value by chance
                        if (!TelemetryPowerCarNeedsCorrection(wrongDatasets, allDatasets))
                        {
                            Logfile.Log($"MigrateTelemetryPowerUnit() CarID {carID}: skipped, telemetry datasets {wrongDatasets}/{allDatasets}");
                            continue;
                        }

                        // too much kW -> PS conversion, and since 1.63.14.0 additionally the 0.9 efficiency
                        // factor. The day of the update is not known, the release date is used. The Lucid
                        // path never used the efficiency factor.
                        double factorBefore = 1.3596;
                        double factorAfter = isLucidCar ? 1.3596 : 1.3596 * 0.9;

                        // A telemetry dataset is detected as wrong when its value cannot be an API value, but
                        // about three quarter of the wrong values look like an API value by chance. The
                        // datasets are therefore grouped into chains of consecutive datasets (see
                        // TelemetryPowerChainBuilder): a chain which contains the expected share of detected
                        // datasets was written completely by the telemetry path and is corrected completely,
                        // a chain below that share was probably written by the telemetry path and by the
                        // Owner-/Fleet API and is only corrected around the detected datasets.
                        //
                        // All statements use idx_pos_CarID_datum and one month is processed at a time, so
                        // neither MariaDB (no sorting, no temporary table) nor the client has to handle a big
                        // result set and every UPDATE locks only a few seconds of datasets. A corrected
                        // dataset is an API value, so an interrupted migration can simply run again: it finds
                        // only the datasets which are still wrong.
                        CorrectTelemetryPowerCarDatasets(carID, isLucidCar, bugStart, fixedVersionStart, efficiencyStart,
                            factorBefore, factorAfter, out int carRows, out int carChains, out int carCorrectedChains,
                            out int carRanges, out DateTime firstAffected, out DateTime lastAffected);

                        // the range corrected in this run plus the range of an interrupted run: the trip
                        // statistics of an already corrected range still have to be recalculated
                        if (carRows > 0 || pendingStatsFrom <= pendingStatsTo)
                        {
                            if (pendingStatsFrom < firstAffected)
                                firstAffected = pendingStatsFrom;
                            if (pendingStatsTo > lastAffected)
                                lastAffected = pendingStatsTo;

                            // die Markierung gilt für alle Autos: der Bereich wird erweitert und nicht
                            // ersetzt, damit ein Abbruch der Migration keinen bereits korrigierten Bereich
                            // vergisst, dessen Fahrten neu berechnet werden müssten
                            DateTime savedStatsFrom = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsFrom);
                            DateTime savedStatsTo = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsTo);
                            if (savedStatsFrom != DateTime.MinValue && savedStatsFrom < firstAffected)
                                firstAffected = savedStatsFrom;
                            if (savedStatsTo != DateTime.MinValue && savedStatsTo > lastAffected)
                                lastAffected = savedStatsTo;

                            SetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsFrom, firstAffected);
                            SetMigrationTimestamp(kvskey_TelemetryPowerMigrationStatsTo, lastAffected);
                        }

                        if (firstAffected > lastAffected)
                            continue;

                        TimeSpan correctionTime = DateTime.Now - carStart;
                        DateTime statisticsStart = DateTime.Now;

                        RecalculateTelemetryPowerStatistics(carID, firstAffected, lastAffected,
                            out int carDrives, out double maxDriveMs, out int exportDatasets);

                        Logfile.Log($"MigrateTelemetryPowerUnit() CarID {carID}: rows {carRows}, chains {carChains}, corrected {carCorrectedChains}, ranges {carRanges}, drives {carDrives}, exports {exportDatasets}, telemetry datasets {wrongDatasets}/{allDatasets}, correction {correctionTime.TotalMilliseconds:F0}ms, statistics {(DateTime.Now - statisticsStart).TotalMilliseconds:F0}ms, slowest drive {maxDriveMs:F0}ms");

                        totalCars++;
                        totalRows += carRows;
                        totalDrives += carDrives;
                    }
                    catch (Exception ex)
                    {
                        errorCars++;
                        Logfile.Log($"MigrateTelemetryPowerUnit() CarID {carID}: exception after {(DateTime.Now - carStart).TotalSeconds:F1}s");
                        // the exceptionless report is what makes a timeout of one car visible in the fleet,
                        // logfile.txt alone is not uploaded. Identity = tasker_hash of that car, so the event
                        // can be joined with tesla_taskertoken / teslalogger_update_log
                        ex.ToExceptionless().FirstCarUserID().AddObject(carID, "CarID").Submit();
                        Logfile.Log($"MigrateTelemetryPowerUnit() CarID {carID}: {ex}");
                        Tools.DebugLog("Exception MigrateTelemetryPowerUnit()", ex);
                    }
                }

                if (checkedCars == 0)
                {
                    // without a single car nothing was corrected, the migration must not be marked as done
                    SetMigrationTimestamp(kvskey_TelemetryPowerMigrationRetry, DateTime.Now.AddHours(6));
                    Logfile.Log("MigrateTelemetryPowerUnit() skipped: no cars, retried in 6 hours");
                    return;
                }

                if (errorCars == 0)
                {
                    KVS.Remove(kvskey_TelemetryPowerMigrationStatsFrom);
                    KVS.Remove(kvskey_TelemetryPowerMigrationStatsTo);
                    KVS.Remove(kvskey_TelemetryPowerMigrationRetry);
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationDone, 1);
                    // this run already used the relaxed Lucid chains, the Lucid pass of issue #1794 is not needed
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationLucidPass, 1);
                    Logfile.Log($"MigrateTelemetryPowerUnit() finished: cars {totalCars}, pos datasets {totalRows}, drives {totalDrives}, duration {(DateTime.Now - migrationStart).TotalSeconds:F1}s");

                    // the range of the day this program was updated on is corrected separately, so an
                    // installation which has already finished with a start value truncated to midnight
                    // (the kvs ts column is a DATE) gets its drives of that day, too
                    CorrectTelemetryPowerUpdateDay();
                }
                else
                {
                    // the migration is idempotent, so the affected car is corrected again at the next start
                    Logfile.Log($"MigrateTelemetryPowerUnit() finished with errors on {errorCars} cars: cars {totalCars}, pos datasets {totalRows}, drives {totalDrives}, duration {(DateTime.Now - migrationStart).TotalSeconds:F1}s, retried at the next start");
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
                Tools.DebugLog("Exception MigrateTelemetryPowerUnit()", ex);
            }
        }

        /// <summary>
        /// Counts the pos datasets of one car in the affected time range and how many of them cannot be an
        /// Owner-/Fleet API value (sqlNotApiPowerValue)
        /// </summary>
        private static void CountTelemetryPowerDatasets(int carID, DateTime rangeFrom, DateTime rangeTo,
            out int wrongDatasets, out int allDatasets)
        {
            wrongDatasets = 0;
            allDatasets = 0;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                SetMigrationLockTimeout(con);
                using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    SUM(CASE WHEN {sqlNotApiPowerValue} THEN 1 ELSE 0 END) AS wrong,
    COUNT(*) AS total
FROM
    pos
WHERE
    CarID = @CarID
    AND Datum >= @bugstart
    AND Datum < @fixedversionstart
    AND power IS NOT NULL", con))
                {
                    cmd.CommandTimeout = 6000;
                    cmd.Parameters.AddWithValue("@CarID", carID);
                    cmd.Parameters.AddWithValue("@bugstart", rangeFrom);
                    cmd.Parameters.AddWithValue("@fixedversionstart", rangeTo);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    if (dr.Read())
                    {
                        // SUM() returns DECIMAL (e.g. "2.0000"), COUNT() returns BIGINT
                        if (dr[0] != DBNull.Value)
                            wrongDatasets = Convert.ToInt32(dr[0]);
                        if (dr[1] != DBNull.Value)
                            allDatasets = Convert.ToInt32(dr[1]);
                    }
                }
            }
        }

        /// <summary>
        /// A car is only corrected when a minimum share of its datasets is detected as a wrong value: a car
        /// which was never fed by the telemetry path has no such dataset, but single datasets look wrong by
        /// chance. - see issue #1790
        /// </summary>
        /// <param name="wrongDatasets">datasets which cannot be an API value</param>
        /// <param name="allDatasets">all pos datasets of the affected time range</param>
        internal static bool TelemetryPowerCarNeedsCorrection(int wrongDatasets, int allDatasets) =>
            wrongDatasets >= 20 && allDatasets > 0 && (double)wrongDatasets / allDatasets >= 0.01;

        /// <summary>
        /// Issue #1794: the Lucid path writes one pos dataset every 20 s and never interleaves datasets of
        /// the Owner-/Fleet API, so with the Tesla chain rules (ChainMaxGapSec = 15, MinDetectedDatasets = 2)
        /// a Lucid drive was split into single dataset chains and nothing was corrected - an installation
        /// which ran MigrateTelemetryPowerUnit() with 1.64.3 keeps about 99 % of its wrong Lucid values.
        /// This pass repeats the correction for Lucid cars only, with the relaxed Lucid chain rules of
        /// TelemetryPowerChainBuilder, and runs exactly once per installation.
        ///
        /// The datasets which the first pass corrected cannot be recognized as corrected: like every API
        /// value they are not detected as wrong, so they are only found as part of a chain which still
        /// contains a detected value and are divided by the factor a second time. That affects the small
        /// share of datasets which 1.64.3 already corrected; a single wrong dataset of a drive can be
        /// repaired with the REST API /convertdrive/{driveId}.
        /// </summary>
        private static void CorrectTelemetryPowerLucidChains()
        {
            try
            {
                if (KVS.Get(kvskey_TelemetryPowerMigrationLucidPass, out int lucidPassDone) == KVS.SUCCESS && lucidPassDone == 1)
                    return;

                // a run which only found the DB busy waits some hours instead of running on every start
                if (GetMigrationTimestamp(kvskey_TelemetryPowerLucidPassRetry) > DateTime.Now)
                    return;

                if (!MigrateTelemetryPowerUnitTablesFree())
                {
                    SetMigrationTimestamp(kvskey_TelemetryPowerLucidPassRetry, DateTime.Now.AddHours(6));
                    Logfile.Log("CorrectTelemetryPowerLucidChains() skipped: tables blocked, retried in 6 hours");
                    return;
                }

                DateTime fixedVersionStart = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart);
                if (fixedVersionStart == DateTime.MinValue)
                {
                    SetTelemetryPowerMigrationFirstStart();
                    fixedVersionStart = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart);
                }

                if (fixedVersionStart <= telemetryPowerBugStart)
                {
                    // no Lucid datasets of the affected versions
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationLucidPass, 1);
                    return;
                }

                int lucidCars = 0;
                int correctedCars = 0;
                int totalRows = 0;
                int totalDrives = 0;
                int errorCars = 0;
                DateTime passStart = DateTime.Now;

                foreach (Tuple<int, bool> car in GetTelemetryPowerMigrationCars())
                {
                    // issue #1794: only Lucid cars get the relaxed chain rules, Tesla chains are unchanged
                    if (!car.Item2)
                        continue;

                    int carID = car.Item1;
                    lucidCars++;

                    try
                    {
                        CountTelemetryPowerDatasets(carID, telemetryPowerBugStart, fixedVersionStart,
                            out int wrongDatasets, out int allDatasets);

                        if (!TelemetryPowerCarNeedsCorrection(wrongDatasets, allDatasets))
                        {
                            Logfile.Log($"CorrectTelemetryPowerLucidChains() CarID {carID}: skipped, telemetry datasets {wrongDatasets}/{allDatasets}");
                            continue;
                        }

                        // the Lucid path never used the 0.9 efficiency factor of PrintPS()
                        CorrectTelemetryPowerCarDatasets(carID, true, telemetryPowerBugStart, fixedVersionStart,
                            telemetryPowerEfficiencyStart, 1.3596, 1.3596,
                            out int carRows, out int carChains, out int carCorrectedChains, out int carRanges,
                            out DateTime firstAffected, out DateTime lastAffected);

                        if (carRows == 0 || firstAffected > lastAffected)
                            continue;

                        RecalculateTelemetryPowerStatistics(carID, firstAffected, lastAffected,
                            out int carDrives, out double maxDriveMs, out int exportDatasets);

                        correctedCars++;
                        totalRows += carRows;
                        totalDrives += carDrives;

                        Logfile.Log($"CorrectTelemetryPowerLucidChains() CarID {carID}: rows {carRows}, chains {carChains}, corrected {carCorrectedChains}, ranges {carRanges}, drives {carDrives}, exports {exportDatasets}, telemetry datasets {wrongDatasets}/{allDatasets}, slowest drive {maxDriveMs:F0}ms");
                    }
                    catch (Exception ex)
                    {
                        errorCars++;
                        ex.ToExceptionless().AddObject(carID, "CarID").Submit();
                        Logfile.Log($"CorrectTelemetryPowerLucidChains() CarID {carID}: {ex}");
                    }
                }

                if (errorCars == 0)
                {
                    KVS.Remove(kvskey_TelemetryPowerLucidPassRetry);
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationLucidPass, 1);
                    Logfile.Log($"CorrectTelemetryPowerLucidChains() finished: Lucid cars {lucidCars}, corrected cars {correctedCars}, pos datasets {totalRows}, drives {totalDrives}, duration {(DateTime.Now - passStart).TotalSeconds:F1}s");
                }
                else
                {
                    SetMigrationTimestamp(kvskey_TelemetryPowerLucidPassRetry, DateTime.Now.AddHours(6));
                    Logfile.Log($"CorrectTelemetryPowerLucidChains() finished with errors on {errorCars} cars, retried in 6 hours");
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
                Tools.DebugLog("Exception CorrectTelemetryPowerLucidChains()", ex);
            }
        }

        /// <summary>
        /// Cars to correct, including a car which needs a manual token refresh and is therefore not part of
        /// Car.Allcars: this migration is pure database work, so the car list is read from the cars table
        /// </summary>
        /// <returns>CarID and a value telling whether the car is a Lucid</returns>
        private static List<Tuple<int, bool>> GetTelemetryPowerMigrationCars()
        {
            List<Tuple<int, bool>> cars = new List<Tuple<int, bool>>();
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                SetMigrationLockTimeout(con);
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    id,
    car_type
FROM
    cars", con))
                using (MySqlDataReader dr = SQLTracer.TraceDR(cmd))
                {
                    while (dr.Read())
                    {
                        if (int.TryParse(dr[0]?.ToString(), out int carID) && carID > 0)
                            cars.Add(new Tuple<int, bool>(carID, string.Equals(dr[1]?.ToString(), "LUCID", System.StringComparison.OrdinalIgnoreCase)));
                    }
                }
            }
            return cars;
        }

        /// <summary>
        /// Nachkorrektur des Tages, an dem das Programm aktualisiert wurde: die kvs-Tabelle hielt den
        /// gemerkten Startzeitpunkt in einer DATE-Spalte, Installationen mit einer bereits abgeschlossenen
        /// Korrektur haben deshalb nur bis Mitternacht korrigiert und die Fahrten vor dem Neustart des
        /// Programms sind unverändert. Der Bereich wird genau einmal nachgearbeitet und endet am letzten
        /// dort gefundenen fehlerhaften Intervall: alles nach dem Neustart ist korrekt geschrieben und
        /// muss unberührt bleiben - see issue #1790
        /// </summary>
        private static void CorrectTelemetryPowerUpdateDay()
        {
            try
            {
                if (KVS.Get(kvskey_TelemetryPowerMigrationUpdateDayCheck, out int checkedDone) == KVS.SUCCESS
                    && checkedDone == 1)
                    return;

                DateTime windowStart = GetMigrationTimestamp(kvskey_TelemetryPowerMigrationFirstStart);
                if (windowStart == DateTime.MinValue)
                {
                    // nothing corrected so far, the migration itself covers the whole affected range
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationUpdateDayCheck, 1);
                    return;
                }

                // never correct more than two days after the stored start of the fixed version
                DateTime hardEnd = windowStart.AddDays(2);

                if (!MigrateTelemetryPowerUnitTablesFree())
                {
                    Logfile.Log("MigrateTelemetryPowerUnit() update day check skipped: tables blocked, retried at the next start");
                    return;
                }

                DateTime efficiencyStart = telemetryPowerEfficiencyStart;
                DateTime updateDayStart = DateTime.Now;
                int checkedCars = 0;
                int totalRows = 0;
                int totalDrives = 0;
                int errorCars = 0;

                foreach (Tuple<int, bool> car in GetTelemetryPowerMigrationCars())
                {
                    int carID = car.Item1;
                    checkedCars++;

                    try
                    {
                        DateTime lastWrong = DateTime.MinValue;
                        using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                        {
                            con.Open();
                            SetMigrationLockTimeout(con);
                            using (MySqlCommand cmd = new MySqlCommand($@"
SELECT
    MAX(Datum) AS lastwrong
FROM
    pos
WHERE
    CarID = @CarID
    AND Datum >= @from
    AND Datum < @to
    AND power IS NOT NULL
    AND {sqlNotApiPowerValue}", con))
                            {
                                cmd.CommandTimeout = 600;
                                cmd.Parameters.AddWithValue("@CarID", carID);
                                cmd.Parameters.AddWithValue("@from", windowStart);
                                cmd.Parameters.AddWithValue("@to", hardEnd);
                                MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                                if (dr.Read() && dr[0] != DBNull.Value)
                                    lastWrong = Convert.ToDateTime(dr[0]);
                            }
                        }

                        if (lastWrong == DateTime.MinValue)
                            continue;

                        // the chains are built around the detected datasets, a small reserve behind the last
                        // one is enough to correct the datasets of a chain which is only partly detected
                        DateTime windowEnd = lastWrong.AddSeconds(120);
                        if (windowEnd > hardEnd)
                            windowEnd = hardEnd;

                        double factorBefore = 1.3596;
                        double factorAfter = car.Item2 ? 1.3596 : 1.3596 * 0.9;

                        CorrectTelemetryPowerCarDatasets(carID, car.Item2, windowStart, windowEnd, efficiencyStart,
                            factorBefore, factorAfter, out int carRows, out int carChains, out int carCorrectedChains,
                            out int carRanges, out DateTime firstAffected, out DateTime lastAffected);

                        if (carRows > 0)
                        {
                            RecalculateTelemetryPowerStatistics(carID, firstAffected, lastAffected,
                                out int carDrives, out double maxDriveMs, out int exportDatasets);

                            totalRows += carRows;
                            totalDrives += carDrives;
                            Logfile.Log($"MigrateTelemetryPowerUnit() update day check CarID {carID}: datasets corrected from {windowStart:yyyy-MM-dd HH:mm:ss} to {windowEnd:yyyy-MM-dd HH:mm:ss}, rows {carRows}, chains {carChains}, corrected {carCorrectedChains}, ranges {carRanges}, drives {carDrives}, exports {exportDatasets}, slowest drive {maxDriveMs:F0}ms");
                        }
                    }
                    catch (Exception ex)
                    {
                        errorCars++;
                        // identity = tasker_hash of that car, so the event can be joined with the fleet tables
                        ex.ToExceptionless().AddObject(carID, "CarID").Submit();
                        Logfile.Log($"MigrateTelemetryPowerUnit() update day check CarID {carID}: {ex}");
                    }
                }

                // a car which failed is retried at the next start, the correction is idempotent
                if (errorCars == 0 && checkedCars > 0)
                    KVS.InsertOrUpdate(kvskey_TelemetryPowerMigrationUpdateDayCheck, 1);

                Logfile.Log($"MigrateTelemetryPowerUnit() update day check: window from {windowStart:yyyy-MM-dd HH:mm:ss}, cars {checkedCars}, rows {totalRows}, drives {totalDrives}, duration {(DateTime.Now - updateDayStart).TotalSeconds:F1}s");
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private const string kvskey_TelemetryPowerConvertedDrivePrefix = "TelemetryPowerConvertedDrive_";

        /// <summary>
        /// issue #1790: converts the power values of all datasets of one drive (drivestate.id) which were
        /// converted from kW to PS twice (TelemetryParser.PrintPS() and InsertPosAsync).
        /// The automatic migration can not detect a wrong value which looks like an API value by chance
        /// (about a quarter of the wrong values, e.g. 634 PS = round(466 kW * 1.35962)), so such a drive
        /// can be converted manually by the REST API /convertdrive/{driveId}.
        /// All datasets of the drive are converted unconditionally, therefore a drive must not be
        /// converted twice: the kvs marker "TelemetryPowerConvertedDrive_{driveId}" prevents that,
        /// force=1 overrides it for a drive which was not or only partly converted before.
        /// </summary>
        /// <param name="driveId">drivestate.id of the drive</param>
        /// <param name="force">convert a drive marked as converted or one from before the bug</param>
        /// <param name="statusCode">HTTP status code for the response</param>
        /// <returns>JSON string for the response</returns>
        internal static string ConvertTelemetryPowerDrive(int driveId, bool force, out int statusCode)
        {
            statusCode = 200;

            try
            {
                int carID = 0;
                int startPos = 0;
                int endPos = 0;
                DateTime startDate = DateTime.MinValue;
                DateTime endDate = DateTime.MinValue;
                int? powerMaxBefore = null;
                int? powerMinBefore = null;
                double? powerAvgBefore = null;

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    SetMigrationLockTimeout(con);
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    CarID,
    StartPos,
    EndPos,
    StartDate,
    EndDate,
    power_max,
    power_min,
    power_avg
FROM
    drivestate
WHERE
    id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", driveId);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (!dr.Read())
                        {
                            statusCode = 404;
                            return JsonConvert.SerializeObject(new { error = $"drive {driveId} not found" });
                        }

                        if (dr["CarID"] != DBNull.Value)
                            carID = Convert.ToInt32(dr["CarID"]);
                        if (dr["StartPos"] != DBNull.Value)
                            startPos = Convert.ToInt32(dr["StartPos"]);
                        if (dr["EndPos"] != DBNull.Value)
                            endPos = Convert.ToInt32(dr["EndPos"]);
                        if (dr["StartDate"] != DBNull.Value)
                            startDate = Convert.ToDateTime(dr["StartDate"]);
                        if (dr["EndDate"] != DBNull.Value)
                            endDate = Convert.ToDateTime(dr["EndDate"]);
                        if (dr["power_max"] != DBNull.Value)
                            powerMaxBefore = Convert.ToInt32(dr["power_max"]);
                        if (dr["power_min"] != DBNull.Value)
                            powerMinBefore = Convert.ToInt32(dr["power_min"]);
                        if (dr["power_avg"] != DBNull.Value)
                            powerAvgBefore = Convert.ToDouble(dr["power_avg"]);
                    }
                }

                if (carID <= 0 || startPos <= 0 || endPos <= 0 || startDate == DateTime.MinValue)
                {
                    statusCode = 400;
                    return JsonConvert.SerializeObject(new { error = $"drive {driveId} is incomplete, CarID / StartPos / EndPos / StartDate is missing" });
                }

                string markerKey = kvskey_TelemetryPowerConvertedDrivePrefix + driveId;
                if (!force && KVS.Get(markerKey, out int convertedDrive) == KVS.SUCCESS && convertedDrive == 1)
                {
                    statusCode = 409;
                    return JsonConvert.SerializeObject(new { error = $"drive {driveId} was already converted, call with force=1 to convert it again" });
                }

                if (!force && startDate < telemetryPowerBugStart)
                {
                    statusCode = 400;
                    return JsonConvert.SerializeObject(new { error = $"drive {driveId} started before the bug ({telemetryPowerBugStart:yyyy-MM-dd}), call with force=1 to convert it anyway" });
                }

                bool isLucid = false;
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT car_type FROM cars WHERE id = @id", con))
                    {
                        cmd.Parameters.AddWithValue("@id", carID);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read() && dr[0] != DBNull.Value)
                            isLucid = string.Equals(dr[0].ToString(), "LUCID", System.StringComparison.OrdinalIgnoreCase);
                    }
                }

                // the same factors as the automatic migration: before 1.63.14.0 (12.05.2026) PrintPS()
                // returned kW * 1.3596, after that additionally * 0.9 "Wirkungsgrad". The Lucid path
                // never used the efficiency factor.
                double factorBefore = 1.3596;
                double factorAfter = isLucid ? 1.3596 : 1.3596 * 0.9;

                int rows = 0;
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    SetMigrationLockTimeout(con);

                    if (factorBefore == factorAfter)
                    {
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    pos
SET
    power = ROUND(ROUND(power / @factor) * 135962 / 100000)
WHERE
    CarID = @CarID
    AND id BETWEEN @StartPos AND @EndPos
    AND power IS NOT NULL", con))
                        {
                            cmd.CommandTimeout = 6000;
                            cmd.Parameters.AddWithValue("@CarID", carID);
                            cmd.Parameters.AddWithValue("@StartPos", startPos);
                            cmd.Parameters.AddWithValue("@EndPos", endPos);
                            cmd.Parameters.AddWithValue("@factor", factorBefore * 1.35962);
                            rows = SQLTracer.TraceNQ(cmd, out _);
                        }
                    }
                    else
                    {
                        // a drive which crosses the efficiency change date is converted in two parts
                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    pos
SET
    power = ROUND(ROUND(power / @factor) * 135962 / 100000)
WHERE
    CarID = @CarID
    AND id BETWEEN @StartPos AND @EndPos
    AND power IS NOT NULL
    AND Datum < @efficiencystart", con))
                        {
                            cmd.CommandTimeout = 6000;
                            cmd.Parameters.AddWithValue("@CarID", carID);
                            cmd.Parameters.AddWithValue("@StartPos", startPos);
                            cmd.Parameters.AddWithValue("@EndPos", endPos);
                            cmd.Parameters.AddWithValue("@factor", factorBefore * 1.35962);
                            cmd.Parameters.AddWithValue("@efficiencystart", telemetryPowerEfficiencyStart);
                            rows = SQLTracer.TraceNQ(cmd, out _);
                        }

                        using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    pos
SET
    power = ROUND(ROUND(power / @factor) * 135962 / 100000)
WHERE
    CarID = @CarID
    AND id BETWEEN @StartPos AND @EndPos
    AND power IS NOT NULL
    AND Datum >= @efficiencystart", con))
                        {
                            cmd.CommandTimeout = 6000;
                            cmd.Parameters.AddWithValue("@CarID", carID);
                            cmd.Parameters.AddWithValue("@StartPos", startPos);
                            cmd.Parameters.AddWithValue("@EndPos", endPos);
                            cmd.Parameters.AddWithValue("@factor", factorAfter * 1.35962);
                            cmd.Parameters.AddWithValue("@efficiencystart", telemetryPowerEfficiencyStart);
                            rows += SQLTracer.TraceNQ(cmd, out _);
                        }
                    }
                }

                // set the marker before the statistics are recalculated: the datasets are converted
                // already and a second call must not convert them again
                KVS.InsertOrUpdate(markerKey, 1);

                // recalculate the drive statistics and mark the drive for another upload
                new DBHelper(carID).UpdateDriveStatistics(startPos, endPos, false);

                bool hasExportColumn = ColumnExists("drivestate", "export");
                if (hasExportColumn)
                {
                    using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand("UPDATE drivestate SET export = 0 WHERE id = @id", con))
                        {
                            cmd.Parameters.AddWithValue("@id", driveId);
                            _ = SQLTracer.TraceNQ(cmd, out _);
                        }
                    }
                }

                int? powerMaxAfter = null;
                int? powerMinAfter = null;
                double? powerAvgAfter = null;
                int? exportValue = null;
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    string sql = hasExportColumn
                        ? "SELECT power_max, power_min, power_avg, export FROM drivestate WHERE id = @id"
                        : "SELECT power_max, power_min, power_avg FROM drivestate WHERE id = @id";
                    using (MySqlCommand cmd = new MySqlCommand(sql, con))
                    {
                        cmd.Parameters.AddWithValue("@id", driveId);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr["power_max"] != DBNull.Value)
                                powerMaxAfter = Convert.ToInt32(dr["power_max"]);
                            if (dr["power_min"] != DBNull.Value)
                                powerMinAfter = Convert.ToInt32(dr["power_min"]);
                            if (dr["power_avg"] != DBNull.Value)
                                powerAvgAfter = Convert.ToDouble(dr["power_avg"]);
                            if (hasExportColumn && dr["export"] != DBNull.Value)
                                exportValue = Convert.ToInt32(dr["export"]);
                        }
                    }
                }

                Logfile.Log($"ConvertTelemetryPowerDrive: drive {driveId}, car {carID}, rows {rows}, power_max {powerMaxBefore} -> {powerMaxAfter}, power_min {powerMinBefore} -> {powerMinAfter}, power_avg {powerAvgBefore} -> {powerAvgAfter}");

                return JsonConvert.SerializeObject(new
                {
                    drive_id = driveId,
                    car_id = carID,
                    start_date = startDate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS),
                    end_date = endDate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS),
                    rows = rows,
                    power_max_before = powerMaxBefore,
                    power_max_after = powerMaxAfter,
                    power_min_before = powerMinBefore,
                    power_min_after = powerMinAfter,
                    power_avg_before = powerAvgBefore,
                    power_avg_after = powerAvgAfter,
                    export = exportValue
                });
            }
            catch (Exception ex)
            {
                statusCode = 500;
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log($"ConvertTelemetryPowerDrive: drive {driveId}: {ex}");
                return JsonConvert.SerializeObject(new { error = ex.Message });
            }
        }

        /// <summary>
        /// Corrects the datasets of one car which were converted from kW to PS twice (issue #1790). A dataset
        /// is detected as wrong when its value cannot be an API value; as about three quarter of the wrong
        /// values look like an API value by chance, the datasets of a chain of consecutive datasets are
        /// corrected together, see TelemetryPowerChainBuilder(). One month is processed at a time so that
        /// every statement uses idx_pos_CarID_datum and locks only a few seconds of datasets.
        /// </summary>
        /// <param name="carID">car to correct</param>
        /// <param name="isLucidCar">true for Lucid cars: relaxed chain detection, no Tesla chain behavior change</param>
        /// <param name="rangeFrom">first dataset to correct</param>
        /// <param name="rangeTo">after this date the datasets were written by a fixed version</param>
        /// <param name="efficiencyStart">the 0.9 efficiency factor was added on this date</param>
        /// <param name="factorBefore">correction factor before efficiencyStart</param>
        /// <param name="factorAfter">correction factor after efficiencyStart</param>
        /// <param name="rows">number of corrected datasets</param>
        /// <param name="chains">number of detected chains</param>
        /// <param name="correctedChains">number of chains which were corrected completely</param>
        /// <param name="ranges">number of corrected dataset ranges</param>
        /// <param name="firstAffected">first corrected dataset</param>
        /// <param name="lastAffected">last corrected dataset</param>
        internal static void CorrectTelemetryPowerCarDatasets(int carID, bool isLucidCar, DateTime rangeFrom, DateTime rangeTo,
            DateTime efficiencyStart, double factorBefore, double factorAfter,
            out int rows, out int chains, out int correctedChains, out int ranges,
            out DateTime firstAffected, out DateTime lastAffected)
        {
            rows = 0;
            chains = 0;
            correctedChains = 0;
            ranges = 0;
            firstAffected = DateTime.MaxValue;
            lastAffected = DateTime.MinValue;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                SetMigrationLockTimeout(con);
                using (MySqlCommand cmdSelect = new MySqlCommand(@"
SELECT
    Datum,
    " + sqlNotApiPowerValue + @" AS wrong
FROM
    pos
WHERE
    CarID = @CarID
    AND Datum >= @from
    AND Datum < @to
    AND power IS NOT NULL
ORDER BY
    Datum", con))
                using (MySqlCommand cmdUpdate = new MySqlCommand(@"
UPDATE
    pos
SET
    power = ROUND(ROUND(power / @factor) * 135962 / 100000)
WHERE
    CarID = @CarID
    AND Datum >= @from
    AND Datum < @to
    AND power IS NOT NULL", con))
                {
                    cmdSelect.CommandTimeout = 6000;
                    cmdSelect.Parameters.Add("@CarID", MySqlDbType.Int32).Value = carID;
                    cmdSelect.Parameters.Add("@from", MySqlDbType.DateTime);
                    cmdSelect.Parameters.Add("@to", MySqlDbType.DateTime);

                    cmdUpdate.CommandTimeout = 6000;
                    cmdUpdate.Parameters.Add("@CarID", MySqlDbType.Int32).Value = carID;
                    cmdUpdate.Parameters.Add("@from", MySqlDbType.DateTime);
                    cmdUpdate.Parameters.Add("@to", MySqlDbType.DateTime);
                    cmdUpdate.Parameters.Add("@factor", MySqlDbType.Double);

                    List<Tuple<DateTime, bool>> datasets = new List<Tuple<DateTime, bool>>();
                    TelemetryPowerChainBuilder chainBuilder = new TelemetryPowerChainBuilder(isLucidCar);

                    DateTime sliceStart = rangeFrom;
                    while (sliceStart < rangeTo)
                    {
                        DateTime sliceEnd = sliceStart.AddMonths(1) < rangeTo ? sliceStart.AddMonths(1) : rangeTo;

                        datasets.Clear();
                        cmdSelect.Parameters["@from"].Value = sliceStart;
                        cmdSelect.Parameters["@to"].Value = sliceEnd;

                        using (MySqlDataReader dr = SQLTracer.TraceDR(cmdSelect))
                        {
                            while (dr.Read())
                            {
                                if (dr[0] != DBNull.Value)
                                    datasets.Add(new Tuple<DateTime, bool>(Convert.ToDateTime(dr[0]),
                                        dr[1] != DBNull.Value && Convert.ToInt32(dr[1]) == 1));
                            }
                        }

                        // a chain which reaches the end of the slice is continued by the next slice
                        foreach (Tuple<DateTime, bool> dataset in datasets)
                            CorrectTelemetryPowerRanges(chainBuilder.Add(dataset.Item1, dataset.Item2),
                                cmdUpdate, efficiencyStart, factorBefore, factorAfter,
                                ref rows, ref ranges, ref firstAffected, ref lastAffected);

                        sliceStart = sliceEnd;
                    }

                    foreach (TelemetryPowerRange range in chainBuilder.Finish())
                        CorrectTelemetryPowerRange(range, cmdUpdate, efficiencyStart, factorBefore, factorAfter,
                            ref rows, ref ranges, ref firstAffected, ref lastAffected);

                    chains = chainBuilder.Chains;
                    correctedChains = chainBuilder.CorrectedChains;
                }
            }
        }

        /// <summary>
        /// Recalculates the trip statistics (power_max / power_min / power_avg) of all drives which contain
        /// datasets of the given range and marks them for another upload to the community server, where
        /// datasets are replaced by token + hostid - see issue #1790
        /// </summary>
        /// <param name="carID">car the drives belong to</param>
        /// <param name="firstAffected">first corrected dataset</param>
        /// <param name="lastAffected">last corrected dataset</param>
        /// <param name="drives">number of recalculated drives</param>
        /// <param name="slowestDriveMs">duration of the slowest drive in milliseconds</param>
        /// <param name="exportDatasets">drives marked for upload, -1 if the column export does not exist</param>
        private static void RecalculateTelemetryPowerStatistics(int carID, DateTime firstAffected, DateTime lastAffected,
            out int drives, out double slowestDriveMs, out int exportDatasets)
        {
            // the car may need a manual token refresh and is then not part of Car.Allcars, the statistics are
            // updated with a DBHelper which only needs the CarID
            DBHelper carDbHelper = new DBHelper(carID);
            List<Tuple<int, int>> driveRanges = new List<Tuple<int, int>>();
            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                SetMigrationLockTimeout(con);
                using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    StartPos,
    EndPos
FROM
    drivestate
WHERE
    CarID = @CarID
    AND EndDate >= @firstaffected
    AND StartDate <= @lastaffected", con))
                {
                    cmd.CommandTimeout = 6000;
                    cmd.Parameters.AddWithValue("@CarID", carID);
                    cmd.Parameters.AddWithValue("@firstaffected", firstAffected);
                    cmd.Parameters.AddWithValue("@lastaffected", lastAffected);
                    MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                    while (dr.Read())
                    {
                        if (int.TryParse(dr[0]?.ToString(), out int startPos)
                            && int.TryParse(dr[1]?.ToString(), out int endPos))
                            driveRanges.Add(new Tuple<int, int>(startPos, endPos));
                    }
                }
            }

            drives = 0;
            slowestDriveMs = 0;
            foreach (Tuple<int, int> driveRange in driveRanges)
            {
                DateTime driveStart = DateTime.Now;
                carDbHelper.UpdateDriveStatistics(driveRange.Item1, driveRange.Item2, false);
                double driveMs = (DateTime.Now - driveStart).TotalMilliseconds;
                if (driveMs > slowestDriveMs)
                    slowestDriveMs = driveMs;
                drives++;
            }

            exportDatasets = -1;
            if (ColumnExists("drivestate", "export"))
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
UPDATE
    drivestate
SET
    export = 0
WHERE
    CarID = @CarID
    AND EndDate >= @firstaffected
    AND StartDate <= @lastaffected", con))
                    {
                        cmd.CommandTimeout = 6000;
                        cmd.Parameters.AddWithValue("@CarID", carID);
                        cmd.Parameters.AddWithValue("@firstaffected", firstAffected);
                        cmd.Parameters.AddWithValue("@lastaffected", lastAffected);
                        exportDatasets = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
        }

        /// <summary>
        /// Limits the metadata lock waiting time of the connections used by MigrateTelemetryPowerUnit():
        /// a DDL of the update (ALTER TABLE pos / ALTER TABLE drivestate ADD INDEX) would block the
        /// statements of the migration for the MariaDB default of 8 hours otherwise
        /// </summary>
        private static void SetMigrationLockTimeout(MySqlConnection con)
        {
            try
            {
                using (MySqlCommand cmd = new MySqlCommand("SET SESSION lock_wait_timeout = 120", con))
                    cmd.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                // lock_wait_timeout exists since MariaDB 10.0 / MySQL 5.5, the migration works without it
                Logfile.Log("MigrateTelemetryPowerUnit() SET SESSION lock_wait_timeout: " + ex.Message);
            }
        }

        /// <summary>
        /// Checks pos and drivestate for a pending table metadata lock, i.e. for a DDL of the update which
        /// is waiting for the tables. Without this check the migration would wait for the DDL and block the
        /// drive handling of Teslalogger behind it.
        /// </summary>
        private static bool MigrateTelemetryPowerUnitTablesFree()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SET SESSION lock_wait_timeout = 10", con))
                    {
                        cmd.ExecuteNonQuery();

                        foreach (string table in new string[] { "pos", "drivestate" })
                        {
                            cmd.CommandText = $"SELECT 1 FROM {table} LIMIT 1";
                            cmd.CommandTimeout = 30;
                            _ = cmd.ExecuteScalar();
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Logfile.Log($"MigrateTelemetryPowerUnit() tables blocked: {ex.GetType().Name} {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// a time range of pos datasets which MigrateTelemetryPowerUnit() corrects, see TelemetryPowerChainBuilder()
        /// </summary>
        internal struct TelemetryPowerRange
        {
            internal DateTime From;
            internal DateTime To;
            internal bool WholeChain;
        }

        /// <summary>
        /// Groups the pos datasets of one car into chains of consecutive datasets and decides which parts of
        /// a chain were written by the telemetry path with the wrong unit (issue #1790). Datasets up to
        /// ChainMaxGapSec seconds apart belong to the same chain: while a car drives, Teslalogger writes a
        /// dataset every few seconds from one source, the Owner-/Fleet API is only used when the telemetry
        /// connection is down, which interrupts the chain.
        ///
        /// A dataset is detected as wrong when its value cannot be an API value (sqlNotApiPowerValue). About
        /// three quarter of the wrong values look like an API value by chance, so a chain with at least
        /// MinDetectedRatio detected datasets was written completely by the telemetry path and is corrected
        /// completely. A chain below that share was probably written by both paths, only the surroundings of
        /// its detected datasets are corrected. Chains with less than MinDetectedDatasets detected datasets
        /// stay untouched: a single value which is not an API value is no telemetry drive.
        ///
        /// Lucid is handled separately: its own path writes datasets roughly every 20 s and TeslaLogger does
        /// not interleave Owner-/Fleet API datasets into Lucid chains. The relaxed Lucid gap and lower
        /// detected-dataset minimum are therefore only enabled for Lucid cars and do not change Tesla chains.
        /// </summary>
        internal sealed class TelemetryPowerChainBuilder
        {
            internal const int ChainMaxGapSec = 15;
            internal const int ChainMaxGapSecLucid = 60;
            internal const int PaddingSec = 5;
            internal const int MinDetectedDatasets = 2;
            internal const int MinDetectedDatasetsLucid = 1;
            internal const double MinDetectedRatio = 0.2;

            internal int Chains { get; private set; } = 0;
            internal int CorrectedChains { get; private set; } = 0;

            private readonly bool isLucidCar;
            private DateTime chainStart = DateTime.MinValue;
            private DateTime chainEnd = DateTime.MinValue;
            private int chainDatasets = 0;
            private readonly List<DateTime> chainDetected = new List<DateTime>();

            internal TelemetryPowerChainBuilder() : this(false) { }

            internal TelemetryPowerChainBuilder(bool isLucidCar)
            {
                this.isLucidCar = isLucidCar;
            }

            private int ChainGapSec => isLucidCar ? ChainMaxGapSecLucid : ChainMaxGapSec;
            private int ChainMinDetectedDatasets => isLucidCar ? MinDetectedDatasetsLucid : MinDetectedDatasets;
            private double ChainMinDetectedRatio => isLucidCar ? 0.0 : MinDetectedRatio;

            /// <summary>
            /// adds a dataset, ordered by time, and returns the finished ranges of the previous chain
            /// </summary>
            internal List<TelemetryPowerRange> Add(DateTime datum, bool isWrongValue)
            {
                List<TelemetryPowerRange> ranges = new List<TelemetryPowerRange>();

                if (chainDatasets > 0 && (datum - chainEnd).TotalSeconds > ChainGapSec)
                    ranges.AddRange(CloseChain());

                if (chainDatasets == 0)
                    chainStart = datum;

                chainEnd = datum;
                chainDatasets++;

                if (isWrongValue)
                    chainDetected.Add(datum);

                return ranges;
            }

            /// <summary>
            /// returns the ranges of the last chain
            /// </summary>
            internal List<TelemetryPowerRange> Finish()
            {
                if (chainDatasets == 0)
                    return new List<TelemetryPowerRange>();

                return CloseChain();
            }

            List<TelemetryPowerRange> CloseChain()
            {
                List<TelemetryPowerRange> ranges = new List<TelemetryPowerRange>();

                Chains++;

                if (chainDetected.Count >= ChainMinDetectedDatasets)
                {
                    if ((double)chainDetected.Count / chainDatasets >= ChainMinDetectedRatio)
                    {
                        CorrectedChains++;

                        ranges.Add(new TelemetryPowerRange()
                        {
                            From = chainStart.AddSeconds(-PaddingSec),
                            To = chainEnd.AddSeconds(PaddingSec),
                            WholeChain = true,
                        });
                    }
                    else
                    {
                        // written by the telemetry path and by the Owner-/Fleet API: only correct the
                        // surroundings of the datasets which are detected as wrong
                        DateTime windowStart = DateTime.MinValue;
                        DateTime windowEnd = DateTime.MinValue;
                        bool windowOpen = false;

                        foreach (DateTime detected in chainDetected)
                        {
                            DateTime from = detected.AddSeconds(-PaddingSec);
                            DateTime to = detected.AddSeconds(PaddingSec);

                            if (windowOpen && from <= windowEnd)
                            {
                                if (to > windowEnd)
                                    windowEnd = to;
                                continue;
                            }

                            if (windowOpen)
                                ranges.Add(new TelemetryPowerRange() { From = windowStart, To = windowEnd, WholeChain = false });

                            windowStart = from;
                            windowEnd = to;
                            windowOpen = true;
                        }

                        if (windowOpen)
                            ranges.Add(new TelemetryPowerRange() { From = windowStart, To = windowEnd, WholeChain = false });
                    }
                }

                chainStart = DateTime.MinValue;
                chainEnd = DateTime.MinValue;
                chainDatasets = 0;
                chainDetected.Clear();

                return ranges;
            }
        }

        /// <summary>
        /// corrects all datasets of the ranges returned by TelemetryPowerChainBuilder(). The efficiency factor
        /// was added in the middle of the affected time range, a range which spans that date is corrected in
        /// two steps - see issue #1790
        /// </summary>
        private static void CorrectTelemetryPowerRanges(List<TelemetryPowerRange> ranges, MySqlCommand cmd,
            DateTime efficiencyStart, double factorBefore, double factorAfter,
            ref int carRows, ref int carRanges, ref DateTime firstAffected, ref DateTime lastAffected)
        {
            foreach (TelemetryPowerRange range in ranges)
                CorrectTelemetryPowerRange(range, cmd, efficiencyStart, factorBefore, factorAfter,
                    ref carRows, ref carRanges, ref firstAffected, ref lastAffected);
        }

        private static void CorrectTelemetryPowerRange(TelemetryPowerRange range, MySqlCommand cmd,
            DateTime efficiencyStart, double factorBefore, double factorAfter,
            ref int carRows, ref int carRanges, ref DateTime firstAffected, ref DateTime lastAffected)
        {
            DateTime from = range.From;
            DateTime to = range.To;

            if (factorBefore != factorAfter && from < efficiencyStart && to > efficiencyStart)
            {
                cmd.Parameters["@factor"].Value = factorBefore * 1.35962;
                cmd.Parameters["@from"].Value = from;
                cmd.Parameters["@to"].Value = efficiencyStart;
                carRows += SQLTracer.TraceNQ(cmd, out _);

                cmd.Parameters["@factor"].Value = factorAfter * 1.35962;
                cmd.Parameters["@from"].Value = efficiencyStart;
                cmd.Parameters["@to"].Value = to;
                carRows += SQLTracer.TraceNQ(cmd, out _);
            }
            else
            {
                cmd.Parameters["@factor"].Value = (from < efficiencyStart ? factorBefore : factorAfter) * 1.35962;
                cmd.Parameters["@from"].Value = from;
                cmd.Parameters["@to"].Value = to;
                carRows += SQLTracer.TraceNQ(cmd, out _);
            }

            carRanges++;

            if (from < firstAffected)
                firstAffected = from;

            if (to > lastAffected)
                lastAffected = to;
        }

        internal bool CheckVirtualKey()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT needVirtualKey, virtualkey FROM cars where id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr[0] == DBNull.Value)
                                return false;

                            if (dr["needVirtualKey"].ToString() == "0" && dr["virtualKey"].ToString() == "1")
                            {
                                return true;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        internal bool GetRegion()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT fleetAPIaddress FROM cars where id = @CarID", con))
                    {
                        cmd.Parameters.AddWithValue("@CarID", car.CarInDB);

                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            if (dr[0] == DBNull.Value)
                                return false;

                            string url = dr[0].ToString();
                            if (String.IsNullOrEmpty(url)) 
                                return false;

                            car.FleetApiAddress = url;
                            car.Log("FleetApiAddress: " + url);
                            return true;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        public bool GetAutopilotSeconds(DateTime start, DateTime end, out int sumsec, out int maxsec)
        {
            // car.Log("GetAutopilotSeconds");
            sumsec = -1;
            maxsec = -1;
            try
            {
                if (start < new DateTime(2024, 2, 20)) // feature introduced later
                    return false;

                var svStart = start.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS);
                var svEnd = end.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS);

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring+ ";Allow User Variables=True"))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"select date, state from cruisestate
                          where carid={CarIDForStatistics} and date between '{svStart}' and '{svEnd}' and state in (-1,0,1) order by date", con))
                    {
                        // car.Log("SQL: " + cmd.CommandText);

                        DateTime? startstate = null;
                        double sum = 0;
                        double max = 0;
                        int count = 0;

                        var dr = cmd.ExecuteReader();
                        while (dr.Read())
                        {
                            count++;
                            DateTime date = dr.GetDateTime(0);
                            int state = dr.GetInt32(1);

                            if (startstate == null && state == 1)
                            {
                                startstate = date;
                            }
                            else if (startstate != null &&  state != 1)
                            {
                                TimeSpan ts = date - (DateTime)startstate;
                                double tssec = ts.TotalSeconds;

                                sum += tssec;
                                max = Math.Max(tssec, max);

                                startstate = null;
                                // System.Diagnostics.Debug.WriteLine("Sec: " + tssec);
                            }
                        }

                        if (count > 0)
                        {
                            sumsec = (Int32)sum;
                            maxsec = (Int32)max;
                            return true;
                        }
                    }
                }
            } catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().Submit();
            }

            return false;
        }

        internal static void UpdateAllPOS_AP_Column(int carid, DateTime start, DateTime end)
        {
            try
            {
                Tools.SetThreadEnUS();

                using (MySqlConnection con = new MySqlConnection(DBConnectionstring + ";Allow User Variables=True"))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(
@"SELECT 
    T1.date AS startdate,
    T1.state AS startstate,
    T2.date AS enddate,
    T2.state AS endstate
FROM
    (SELECT 
        (@rowid1:=@rowid1 + 1) T1rid, carid, date, state
    FROM
        cruisestate
    JOIN (SELECT @rowid1:=0) a) T1
        LEFT JOIN
    (SELECT 
        (@rowid2:=@rowid2 + 1) T2rid, date, state, carid
    FROM
        cruisestate
    JOIN (SELECT @rowid2:=0) b) T2 ON T1.T1rid + 1 = T2.T2rid
WHERE
    T1.carid = @carid
        AND T1.date BETWEEN @start AND @end
        AND T2.date BETWEEN @start AND @end
ORDER BY startdate", con))
                    {
                        cmd.Parameters.AddWithValue("@carid", carid);
                        cmd.Parameters.AddWithValue("@start", start.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));
                        cmd.Parameters.AddWithValue("@end", end.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));

                        var dr = cmd.ExecuteReader();
                        while (dr.Read())
                        {
                            try
                            {
                                using (MySqlConnection con2 = new MySqlConnection(DBConnectionstring))
                                {
                                    int state = Convert.ToInt32(dr["startstate"]);
                                    DateTime startstate = (DateTime)dr["startdate"];
                                    DateTime endstate = (DateTime)dr["enddate"];

                                    con2.Open();
                                    using (MySqlCommand cmd2 = new MySqlCommand(@"update pos set ap=@ap where carid=@carid and datum between @start and @end", con2))
                                    {
                                        cmd2.Parameters.AddWithValue("@carid", carid);
                                        cmd2.Parameters.AddWithValue("@ap", state);
                                        cmd2.Parameters.AddWithValue("@start", startstate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));
                                        cmd2.Parameters.AddWithValue("@end", endstate.ToString("yyyy-MM-dd HH:mm:ss", Tools.ciEnUS));
                                        cmd2.ExecuteNonQuery();
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Logfile.Log(ex.ToString());
                                ex.ToExceptionless().FirstCarUserID().Submit();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();
            }
        }

        internal static long DuplicatePos(int id)
        {
             string sql = @"INSERT INTO `pos` (`Datum`,`lat`,`lng`,`speed`,`power`,`odometer`,`ideal_battery_range_km`,`address`,`outside_temp`,`altitude`,`battery_level`,`inside_temp`,`battery_heater`,`is_preconditioning`,`sentry_mode`,`battery_range_km`,`CarID`,`AP`) 
                select now() ,`lat`,`lng`,`speed`,`power`,`odometer`,`ideal_battery_range_km`,`address`,`outside_temp`,`altitude`,`battery_level`,`inside_temp`,`battery_heater`,`is_preconditioning`,`sentry_mode`,`battery_range_km`,`CarID`,`AP`
                from pos
                where id = " + id;

            using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(sql, con))
                {
                    cmd.ExecuteNonQuery();
                    return cmd.LastInsertedId;
                }
            }
        }

        internal double GetDrivenKm(DateTime startDate, DateTime endDate)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring + ";Allow User Variables=True"))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"SELECT max(odometer) - min(odometer)  
                        FROM pos where carid = @carid and 
                        Datum between @startdate and @enddate", con))
                    {
                        cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                        cmd.Parameters.AddWithValue("@startdate", startDate);
                        cmd.Parameters.AddWithValue("@enddate", endDate);
                        var odo = cmd.ExecuteScalar();
                        if (odo != null && double.TryParse(odo.ToString(), out double drivenkm))
                        {
                            return drivenkm;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().Submit();
            }
            return 0;
        }

        public static bool NET8TaskerToken()
        {
            try
            {
                return true;

                /*
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring + ";Allow User Variables=True"))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand($@"SELECT tasker_hash FROM teslalogger.cars where left(tasker_hash,1) in (1,2,3,4,5)", con)) // 
                    {
                        using (MySqlDataReader dr = SQLTracer.TraceDR(cmd))
                        {
                            if (dr.Read())
                            {
                                Logfile.Log("NET8TaskerToken: true - " + dr.GetString(0));
                                return true;
                            }
                            else
                            {
                                Logfile.Log("NET8TaskerToken: false");
                                return false;
                            }
                        }
                    }
                }*/
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().Submit();
            }
            return false;

        }

        internal void InsertCan(int id, double val)
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"INSERT INTO can
                        (datum, id,val,CarID)
                        VALUES
                        (@datum, @id, @val, @carid)", con))
                    {
                        cmd.Parameters.AddWithValue("@datum", DateTime.Now);
                        cmd.Parameters.AddWithValue("@id", id);
                        cmd.Parameters.AddWithValue("@val", val);
                        cmd.Parameters.AddWithValue("@carid", car.CarInDB);
                        _ = SQLTracer.TraceNQ(cmd, out _);
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().Submit();
            }
        }
    }
}

