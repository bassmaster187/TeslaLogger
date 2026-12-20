using Exceptionless;
using Exceptionless.Logging;
using Microsoft.AspNetCore.Authentication;
using MySql.Data.MySqlClient;
using MySqlX.XDevAPI.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TeslaLogger
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Keine allgemeinen Ausnahmetypen abfangen", Justification = "<Pending>")]
    internal class UpdateTeslalogger
    {
       private const string cmd_restart_path = "/tmp/teslalogger-cmd-restart.txt";
        private const string TPMSSchemaVersion = "TPMSSchemaVersion";
        private const string WatchtowerAuthorizationToken = "Bearer teslalogger";
        private const int WatchtowerTimeoutSeconds = 30;
        private static bool shareDataOnStartup; // defaults to false;
        private static Timer timer;

        private static DateTime lastTeslaLoggerVersionCheck = DateTime.UtcNow;
        private static readonly SemaphoreSlim lastTeslaLoggerVersionCheckObj = new SemaphoreSlim(1, 1);
        internal static DateTime GetLastVersionCheck() { return lastTeslaLoggerVersionCheck; }

        internal static CancellationTokenSource done = new CancellationTokenSource();

        private static Task ComfortingMessages; // defaults to null;
        private static CancellationTokenSource comfortingMessagesCTS = new CancellationTokenSource();
        public static bool DownloadUpdateAndInstallStarted; // defaults to false;
        // current phase of the running update - reported with the "error" step, if the update
        // thread throws between "start" and "download" (see DownloadUpdateAndInstall catch)
        private static string currentUpdatePhase = "";

        public static void StopComfortingMessagesThread()
        {
            try
            {
                if (Tools.IsDotnet8())
                {
                    try
                    {
                        done?.Cancel();
                    }
                    catch (Exception) { }
                }
                else if (ComfortingMessages != null)
                {
                    comfortingMessagesCTS.Cancel();
                    ComfortingMessages.Wait();
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Tools.DebugLog("StopComfortingMessagesThread() exception", ex);
            }
        }

        public static void Start()
        {
            // update may take quite a while, especially if we ALTER TABLEs
            // start a thread that puts comforting messages into the log
            ComfortingMessages = Task.Run(async() =>
            {
                Random rnd = new Random();
                while (!done.IsCancellationRequested)
                {
                    await Task.Delay(15000 + rnd.Next(15000), comfortingMessagesCTS.Token);
                    if (done.IsCancellationRequested)
                        break;

                    switch (rnd.Next(3))
                    {
                        case 0:
                            Logfile.Log("TeslaLogger update is still running, please be patient");
                            break;
                        case 1:
                            Logfile.Log("TeslaLogger update is still running, this may take a while");
                            break;
                        case 2:
                            Logfile.Log("TeslaLogger update is still running, this is fine");
                            break;
                        case 3:
                            Logfile.Log("TeslaLogger update is still running, thank you for your patience");
                            break;
                        default:
                            break;
                    }
                }
            }, comfortingMessagesCTS.Token);

            try
            {
                shareDataOnStartup = Tools.IsShareData();

                // start schema update

                KVS.CheckSchema();
                DBHelper.EnableUTF8mb4();

                CheckDBCharset();

                CheckDBSchema_areaa();

                CheckDBSchema_can();

                CheckDBSchema_candata();

                CheckDBSchema_cars();

                CheckDBSchema_car_version();

                CheckDBSchema_charging();

                CheckDBSchema_chargingstate();

                CheckDBSchema_drivestate();

                CheckDBSchema_httpcodes();

                Journeys.CheckSchema();

                GeocodeCache.CheckSchema();

                CheckDBSchema_mothership();

                CheckDBSchema_mothershipcommands();

                CheckDBSchema_pos();

                CheckDBSchema_shiftstate();

                CheckDBSchema_state();

                CheckDBSchema_superchargers();

                CheckDBSchema_superchargerstate();

                CheckDBSchema_TPMS();

                CheckDBSchema_Battery();

                CheckDBSchema_Cruisestate();

                CheckDBSchema_Alerts();

                GetChargingHistoryV2Service.CheckSchema();

                Komoot.CheckSchema();

                Logfile.Log("DBSchema Update finished.");

                // end of schema update

                // start view update

                _ = Task.Factory.StartNew(() =>
                {
                    Logfile.Log("DBView Update (Task) started.");
                    CheckDBViews();
                    if (!DBHelper.TableExists("trip") || !DBHelper.ColumnExists("trip", "AP_sec_sum"))
                    {
                        UpdateDBViews();
                    }
                    Logfile.Log("DBView Update (Task) finished.");
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);

                // end of view update

                // start index update

                _ = Task.Factory.StartNew(() =>
                {
                    Logfile.Log("DBIndex Update (Task) started.");
                    if (!DBHelper.IndexExists("can_ix2", "can"))
                    {
                        Logfile.Log("alter table can add index can_ix2 (id,carid,datum)");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table can add index can_ix2 (id,carid,datum)", 6000);
                    }

                    if (!DBHelper.IndexExists("chargingsate_ix_pos", "chargingstate"))
                    {
                        Logfile.Log("alter table chargingstate add index chargingsate_ix_pos (Pos)");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table chargingstate add index chargingsate_ix_pos (Pos)", 6000);
                    }

                    if (!DBHelper.IndexExists("ixAnalyzeChargingStates1", "chargingstate"))
                    {
                        Logfile.Log("ALTER TABLE chargingstate ADD INDEX ixAnalyzeChargingStates1 ...");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD INDEX ixAnalyzeChargingStates1 (id, CarID, StartChargingID, EndChargingID)", 6000);
                    }

                    if (!DBHelper.IndexExists("ix_chargingstate_carid_pos", "chargingstate"))
                    {
                        Logfile.Log("ALTER TABLE chargingstate ADD INDEX ix_chargingstate_carid_pos (CarID, Pos)");   // used for: FindSimilarChargingStates, chargingstate joined to pos by CarID
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD INDEX ix_chargingstate_carid_pos (CarID, Pos)", 6000);
                    }

                    if (!DBHelper.IndexExists("ix_chargingstate_carend", "chargingstate"))
                    {
                        Logfile.Log("ALTER TABLE chargingstate ADD INDEX ix_chargingstate_carend (CarID, EndDate)");   // used for: FindOpenChargingStates - select id from chargingstate where CarID=? and EndDate is null
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD INDEX ix_chargingstate_carend (CarID, EndDate)", 6000);
                    }

                    if (!DBHelper.IndexExists("idx_pos_CarID_id", "pos"))
                    {
                        Logfile.Log("alter table pos add index idx_pos_CarID_id (CarID, id)");      // used for: select max(id) from pos where CarID=?
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table pos add index idx_pos_CarID_id (CarID, id)", 6000);
                    }

                    if (!DBHelper.IndexExists("idx_pos_CarID_datum", "pos"))
                    {
                        Logfile.Log("alter table pos add index idx_pos_CarID_datum (CarID, Datum)");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table pos add index idx_pos_CarID_datum (CarID, Datum)", 6000);
                    }

                    if (DBHelper.IndexExists("idx_pos_datum", "pos"))
                    {
                        Logfile.Log("alter table pos drop index if exists idx_pos_datum");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table pos drop index if exists idx_pos_datum", 600);
                    }

                    if (DBHelper.IndexExists("can_ix", "can"))
                    {
                        Logfile.Log("alter table can drop index if exists can_ix");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table can drop index if exists can_ix", 600);
                    }

                    if (!DBHelper.IndexExists("IX_charging_carid_datum", "charging"))
                    {
                        Logfile.Log("alter table charging add index IX_charging_carid_datum (CarId, Datum)");
                        AssertAlterDB();
                        DBHelper.ExecuteSQLQuery("alter table charging add index IX_charging_carid_datum (CarId, Datum)", 600);
                    }

                    try
                    {

                        if (!DBHelper.IndexExists("ix_startpos", "drivestate"))
                        {
                            Logfile.Log("ALTER TABLE drivestate ADD UNIQUE ix_startpos (StartPos)");
                            AssertAlterDB();
                            DBHelper.ExecuteSQLQuery("ALTER TABLE drivestate ADD UNIQUE ix_startpos (StartPos)", 600);
                        }

                        if (DBHelper.IndexExists("ix_endpos", "drivestate"))
                        {
                            Logfile.Log("DROP INDEX ix_endpos");
                            AssertAlterDB();
                            DBHelper.ExecuteSQLQuery("ALTER TABLE drivestate DROP INDEX ix_endpos", 600);
                        }

                        if (!DBHelper.IndexExists("ix_id_ts", "mothership"))
                        {
                            Logfile.Log("ALTER TABLE mothership ADD UNIQUE ix_id_ts (id, ts)");
                            AssertAlterDB();
                            DBHelper.ExecuteSQLQuery("ALTER TABLE mothership ADD UNIQUE ix_id_ts (id, ts)", 1200);
                        }

                        if (!DBHelper.IndexExists("ix_endpos2", "drivestate"))
                        {
                            Logfile.Log("ALTER TABLE drivestate ADD ix_endpos2(EndPos)");
                            AssertAlterDB();
                            DBHelper.ExecuteSQLQuery("ALTER TABLE drivestate ADD INDEX ix_endpos2(EndPos)", 600);
                        }

                        if (!DBHelper.IndexExists("ix_drivestate_carend", "drivestate"))
                        {
                            Logfile.Log("ALTER TABLE drivestate ADD INDEX ix_drivestate_carend (CarID, EndDate)");   // used for: CloseDriveState - select/update drivestate where EndDate is null and CarID=?
                            AssertAlterDB();
                            DBHelper.ExecuteSQLQuery("ALTER TABLE drivestate ADD INDEX ix_drivestate_carend (CarID, EndDate)", 600);
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                    }

                    Logfile.Log("DBIndex Update (Task) finished.");
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
                // end index update

                DBHelper.EnableMothership();

                if (KVS.Get("UpdateAllDrivestateData", out int UpdateAllDrivestateDataInt) == KVS.NOT_FOUND || UpdateAllDrivestateDataInt < 2)
                {
                    UpdateAllDrivestateDateThread();
                }


                timer = new Timer(_ => _ = FileCheckerAsync(null), null, 10000, 5000);

                Chmod("/var/www/html/admin/wallpapers", 777);

                _ = Task.Factory.StartNew(() =>
                {
                    UpdatePHPini();
                    UpdateApacheConfig();
                    CreateEmptyWeatherIniFile();
                    CheckBackupCrontab();
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in update: " + ex.ToString());
            }
            finally
            {
                try
                {
                    done.Cancel();
                }
                catch (Exception) { }
            }

            try
            {
                DownloadUpdateAndInstall();
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in update: " + ex.ToString());
            }
        }

        private static void CheckDBSchema_Alerts()
        {
            if (!DBHelper.TableExists("alerts"))
            {
                string sql = @"CREATE TABLE `alerts` (
                      `CarID` int(11) NOT NULL,
                      `startedAt` datetime NOT NULL,
                      `nameID` int(11) NOT NULL,
                      `endedAt` datetime DEFAULT NULL,
                      `ID` int(11) NOT NULL AUTO_INCREMENT,
                      PRIMARY KEY (`CarID`,`startedAt`,`nameID`),
                      KEY `ID` (`ID`)
                    ) ENGINE=InnoDB AUTO_INCREMENT=1778 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;
                    ";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }

            if (!DBHelper.TableExists("alert_names"))
            {
                string sql = @"CREATE TABLE `alert_names` (
                      `ID` int(11) NOT NULL AUTO_INCREMENT,
                      `Name` varchar(255) COLLATE utf8mb4_unicode_ci NOT NULL,
                      PRIMARY KEY (`ID`)
                    ) ENGINE=InnoDB AUTO_INCREMENT=11 DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }

            if (!DBHelper.TableExists("alert_audiences"))
            {
                string sql = @"CREATE TABLE `alert_audiences` (
                      `alertsID` int(11) NOT NULL,
                      `audienceID` tinyint(4) NOT NULL,
                      PRIMARY KEY (`alertsID`,`audienceID`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }
        }

        private static void CheckDBSchema_Battery()
        {
            if (!DBHelper.TableExists("battery"))
            {
                string sql = @"CREATE TABLE `battery` (
                      `CarID` int(11) NOT NULL,
                      `date` datetime NOT NULL,
                      `PackVoltage` double DEFAULT NULL,
                      `PackCurrent` double DEFAULT NULL,
                      `IsolationResistance` double DEFAULT NULL,
                      `NumBrickVoltageMax` smallint(6) DEFAULT NULL,
                      `BrickVoltageMax` double DEFAULT NULL,
                      `NumBrickVoltageMin` smallint(6) DEFAULT NULL,
                      `BrickVoltageMin` double DEFAULT NULL,
                      `ModuleTempMax` double DEFAULT NULL,
                      `ModuleTempMin` double DEFAULT NULL,
                      `LifetimeEnergyUsed` double DEFAULT NULL,
                      `LifetimeEnergyUsedDrive` double DEFAULT NULL,
                      PRIMARY KEY (`CarID`,`date`)
                    )";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }

            if (!DBHelper.TableExists("celltemperature"))
            {
                string sql = @"CREATE 
                    VIEW `celltemperature` AS
                        SELECT 
                            `can`.`CarID` AS `carid`,
                            `can`.`datum` AS `date`,
                            `can`.`val` AS `CellTemperature`,
                            1 AS `source`
                        FROM
                            `can`
                        WHERE
                            `can`.`id` = 3 
                        UNION SELECT 
                            `battery`.`CarID` AS `carid`,
                            `battery`.`date` AS `datum`,
                            `battery`.`ModuleTempMin` AS `CellTemperature`,
                            2 AS `source`
                        FROM
                            `battery`
                        WHERE
                            `battery`.`ModuleTempMin` IS NOT NULL";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE VIEW OK");
            }
        }

        private static void CheckDBSchema_Cruisestate()
        {
            if (!DBHelper.TableExists("cruisestate"))
            {
                string sql = @"CREATE TABLE `cruisestate` (
                  `CarID` int(11) NOT NULL,
                  `date` datetime NOT NULL,
                  `state` tinyint(4) DEFAULT NULL,
                  PRIMARY KEY (`CarID`,`date`)
                )";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }
        }

        private static void CheckDBSchema_areaa()
        {
            if (!DBHelper.TableExists("active_route_energy_at_arrival"))
            {
                Logfile.Log("CREATE TABLE active_route_energy_at_arrival (posID INT NOT NULL, val TINYINT NOT NULL);");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("CREATE TABLE active_route_energy_at_arrival (posID INT NOT NULL, val TINYINT NOT NULL);");
            }
        }

        internal static void AssertAlterDB()
        {
            // make sure there is enough disk space available for temp tables

            long largestTableMB = getLargestTableMB();
            Tools.DebugLog($"UpdateTeslalogger largestTableMB:{largestTableMB}");
            Tools.CleanupBackupFolder((long)(largestTableMB * 1.5), 3);
        }

        private static long getLargestTableMB()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
  ROUND((DATA_LENGTH + INDEX_LENGTH) / 1024 / 1024) AS `Size (MB)`
FROM
  information_schema.TABLES
WHERE
  TABLE_SCHEMA = @dbschema
ORDER BY
  (DATA_LENGTH + INDEX_LENGTH)
DESC
LIMIT 1", con))
                    {
                        cmd.Parameters.AddWithValue("@dbschema", DBHelper.Database);
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (long.TryParse(dr[0].ToString(), out long largestTableMB))
                            {
                                return largestTableMB;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("getLargestTableOrDBMB: " + ex.ToString());
            }
            return -1;
        }

        private static void CheckDBSchema_TPMS()
        {
            
            if (!DBHelper.TableExists("TPMS"))
            {
                string sql = @"CREATE TABLE `TPMS` (
                `CarId` INT NOT NULL,
                `Datum` DATETIME NOT NULL,
                `TireId` INT NOT NULL,
                `Pressure` DOUBLE NOT NULL,
                PRIMARY KEY(`CarId`, `Datum`, `TireId`)); ";

                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }

            if (!DBHelper.IndexExists("IX_TPMS_CarId_Datum", "TPMS"))
            {
                var sql = "create index IX_TPMS_CarId_Datum on TPMS(CarId, Tireid, Datum, pressure)";
                Logfile.Log(sql);
                UpdateTeslalogger.AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 600);
                KVS.InsertOrUpdate(TPMSSchemaVersion, (int)2);
            }
        }

        private static void CheckDBViews()
        {
            string viewtrip = string.Empty;
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SHOW FULL TABLES", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            if (dr[0] != null && dr[0].ToString().Equals("trip") && dr[1] != null)
                            {
                                viewtrip = dr[1].ToString();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("CheckDBViews exception: " + ex.ToString());
            }
            Logfile.Log("CheckDBViews: trip " + (viewtrip.Equals("VIEW") ? "OK" : $"NOT OK: type {viewtrip}"));
        }

        private static void CheckDBSchema_superchargerstate()
        {
            
            if (!DBHelper.TableExists("superchargerstate"))
            {
                string sql = @"
CREATE TABLE superchargerstate(
id INT NOT NULL AUTO_INCREMENT,
nameid INT NOT NULL,
ts datetime NOT NULL,
available_stalls TINYINT NOT NULL,
total_stalls TINYINT NOT NULL,
PRIMARY KEY(id)
)";
                Logfile.Log(sql);
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }
               
        }

        private static void CheckDBSchema_superchargers()
        {
            
            if (!DBHelper.TableExists("superchargers"))
            {
                string sql = @"
CREATE TABLE superchargers(
id INT NOT NULL AUTO_INCREMENT,
name VARCHAR(250) NOT NULL,
lat DOUBLE NOT NULL,
lng DOUBLE NOT NULL,
PRIMARY KEY(id)
)";
                Logfile.Log(sql);
                DBHelper.ExecuteSQLQuery(sql);
                Logfile.Log("CREATE TABLE OK");
            }
                
        }

        private static void CheckDBSchema_candata()
        {
            // empty so far
        }

        private static void CheckDBSchema_state()
        {
            InsertCarID_Column("state");   
        }

        private static void CheckDBSchema_shiftstate()
        {
            // this table is currently unused
            // InsertCarID_Column("shiftstate");
        }

        private static void CheckDBSchema_pos()
        {
            if (!DBHelper.ColumnExists("pos", "battery_level"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN battery_level DOUBLE NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN battery_level DOUBLE NULL");
            }

            if (!DBHelper.ColumnExists("pos", "inside_temp"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN inside_temp DOUBLE NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN inside_temp DOUBLE NULL", 300);
            }

            if (!DBHelper.ColumnExists("pos", "battery_heater"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN battery_heater TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN battery_heater TINYINT(1) NULL", 300);
            }

            if (!DBHelper.ColumnExists("pos", "is_preconditioning"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN is_preconditioning TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN is_preconditioning TINYINT(1) NULL", 300);
            }

            if (!DBHelper.ColumnExists("pos", "sentry_mode"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN sentry_mode TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN sentry_mode TINYINT(1) NULL", 300);
            }

            if (!DBHelper.ColumnExists("pos", "battery_range_km"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN battery_range_km DOUBLE NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN battery_range_km DOUBLE NULL", 600);
            }

            InsertCarID_Column("pos");

            // check datetime precision in pos
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT datetime_precision FROM INFORMATION_SCHEMA.COLUMNS WHERE table_name = 'pos' AND COLUMN_NAME = 'datum' and TABLE_SCHEMA = 'teslalogger'", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read() && dr[0] != DBNull.Value)
                        {
                            if (int.TryParse(dr[0].ToString(), out int datetime_precision))
                            {
                                if (datetime_precision != 3)
                                {
                                    // update table
                                    Logfile.Log("ALTER TABLE `pos` CHANGE `Datum` `Datum` DATETIME(3) NOT NULL;");
                                    AssertAlterDB();
                                    DBHelper.ExecuteSQLQuery(@"ALTER TABLE `pos` CHANGE `Datum` `Datum` DATETIME(3) NOT NULL;", 3000);
                                }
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

            if (!DBHelper.ColumnExists("pos", "AP"))
            {
                Logfile.Log("ALTER TABLE pos ADD COLUMN AP TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE pos ADD COLUMN AP TINYINT(1) NULL", 300);

                new Thread(() =>
                {
                    while (Car.Allcars.Count == 0)
                    {
                        Thread.Sleep(1000);
                    }
                    Thread.Sleep(5000);
                    for (int x=0; x<Car.Allcars.Count; x++)
                    {
                        Car c = Car.Allcars[x];
                        DBHelper.UpdateAllPOS_AP_Column(c.CarInDB, new DateTime(2024, 2, 1), DateTime.Now);
                    }
                    
                }).Start();
            }
        }

        private static void CheckDBSchema_mothershipcommands()
        {
            if (!DBHelper.TableExists("mothershipcommands"))
            {
                Logfile.Log("CREATE TABLE mothershipcommands (id int NOT NULL AUTO_INCREMENT, command varchar(50) NOT NULL, PRIMARY KEY(id))");
                DBHelper.ExecuteSQLQuery("CREATE TABLE mothershipcommands (id int NOT NULL AUTO_INCREMENT, command varchar(50) NOT NULL, PRIMARY KEY(id))");
                Logfile.Log("CREATE TABLE OK");
            }
            DBHelper.ExecuteSQLQuery("ALTER TABLE mothershipcommands MODIFY COLUMN command varchar(1024) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci NOT NULL;");
        }

        private static void CheckDBSchema_mothership()
        {
            if (!DBHelper.TableExists("mothership"))
            {
                Logfile.Log("CREATE TABLE mothership (id int NOT NULL AUTO_INCREMENT, ts datetime NOT NULL, commandid int NOT NULL, duration DOUBLE NULL, PRIMARY KEY(id))");
                DBHelper.ExecuteSQLQuery("CREATE TABLE mothership (id int NOT NULL AUTO_INCREMENT, ts datetime NOT NULL, commandid int NOT NULL, duration DOUBLE NULL, PRIMARY KEY(id))");
                Logfile.Log("CREATE TABLE OK");
            }
            if (!DBHelper.ColumnExists("mothership", "httpcode"))
            {
                Logfile.Log("ALTER TABLE mothership ADD COLUMN httpcode int NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE mothership ADD COLUMN httpcode int NULL", 600);
            }
            if (!DBHelper.ColumnExists("mothership", "carid"))
            {
                Logfile.Log("ALTER TABLE mothership ADD COLUMN carid INT UNSIGNED NULL DEFAULT NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE mothership ADD COLUMN carid INT UNSIGNED NULL DEFAULT NULL", 6000);
            }
        }

        private static void CheckDBSchema_httpcodes()
        {
            if (!DBHelper.TableExists("httpcodes"))
            {
                Logfile.Log("CREATE TABLE httpcodes (id int NOT NULL, text varchar(50) NOT NULL, PRIMARY KEY(id))");
                DBHelper.ExecuteSQLQuery("CREATE TABLE httpcodes (id int NOT NULL, text varchar(50) NOT NULL, PRIMARY KEY(id))");
                Logfile.Log("CREATE TABLE OK");
                _ = Task.Factory.StartNew(() =>
                {
                    DBHelper.UpdateHTTPStatusCodes();
                    Logfile.Log("CheckDBSchema_httpcodes (Task) finished.");
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            }
        }

        private static void CheckDBSchema_drivestate()
        {
            
            if (!DBHelper.ColumnExists("drivestate", "outside_temp_avg"))
            {
                Logfile.Log("ALTER TABLE drivestate ADD COLUMN outside_temp_avg DOUBLE NULL, ADD COLUMN speed_max INT NULL, ADD COLUMN power_max INT NULL, ADD COLUMN power_min INT NULL, ADD COLUMN power_avg DOUBLE NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE drivestate ADD COLUMN outside_temp_avg DOUBLE NULL, ADD COLUMN speed_max INT NULL, ADD COLUMN power_max INT NULL, ADD COLUMN power_min INT NULL, ADD COLUMN power_avg DOUBLE NULL");
                _ = Task.Factory.StartNew(() =>
                {
                    DBHelper.UpdateAllDrivestateData();
                    Logfile.Log("CheckDBSchema_drivestate (Task) finished.");
                }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            }

            if (!DBHelper.ColumnExists("drivestate", "meters_up"))
            {
                string sql = "ALTER TABLE drivestate ADD meters_up DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "meters_down"))
            {
                string sql = "ALTER TABLE drivestate ADD meters_down DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "distance_up_km"))
            {
                string sql = "ALTER TABLE drivestate ADD distance_up_km DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "distance_down_km"))
            {
                string sql = "ALTER TABLE drivestate ADD distance_down_km DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "distance_flat_km"))
            {
                string sql = "ALTER TABLE drivestate ADD distance_flat_km DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "height_max"))
            {
                string sql = "ALTER TABLE drivestate ADD height_max DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("drivestate", "height_min"))
            {
                string sql = "ALTER TABLE drivestate ADD height_min DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }

            InsertCarID_Column("drivestate");

            if (!DBHelper.ColumnExists("drivestate", "wheel_type"))
            {
                Logfile.Log("ALTER TABLE drivestate ADD Column wheel_type");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `wheel_type` VARCHAR(40) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("drivestate", "AP_sec_sum"))
            {
                Logfile.Log("ALTER TABLE drivestate ADD Column AP_sec_sum");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `AP_sec_sum` int NULL DEFAULT NULL", 600);
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `AP_sec_max` int NULL DEFAULT NULL", 600);
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `TPMS_FL` double NULL DEFAULT NULL", 600);
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `TPMS_FR` double NULL DEFAULT NULL", 600);
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `TPMS_RL` double NULL DEFAULT NULL", 600);
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `drivestate` ADD COLUMN `TPMS_RR` double NULL DEFAULT NULL", 600);
            }
        }

        private static void UpdateAllDrivestateDateThread()
        {
            new Thread(() =>
            {
                while (Car.Allcars.Count == 0)
                {
                    Thread.Sleep(1000);
                }
                Thread.Sleep(5000);
                DBHelper.UpdateAllDrivestateData();
            }).Start();
        }

        private static void CheckDBSchema_chargingstate()
        {
            if (!DBHelper.ColumnExists("chargingstate", "conn_charge_cable"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD COLUMN conn_charge_cable varchar(50)");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD COLUMN conn_charge_cable varchar(50)", 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "fast_charger_brand"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD COLUMN fast_charger_brand varchar(50)");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD COLUMN fast_charger_brand varchar(50)", 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "fast_charger_type"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD COLUMN fast_charger_type varchar(50)");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD COLUMN fast_charger_type varchar(50)", 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "fast_charger_present"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD COLUMN fast_charger_present TINYINT(1)");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD COLUMN fast_charger_present TINYINT(1)", 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "max_charger_power"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD COLUMN max_charger_power int NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE chargingstate ADD COLUMN max_charger_power int NULL", 600);
            }

            if (!DBHelper.ColumnExists("chargingstate", "cost_total"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD Column cost_total");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `chargingstate` 
                    ADD COLUMN `cost_total` DOUBLE NULL DEFAULT NULL,
                    ADD COLUMN `cost_currency` VARCHAR(3) NULL DEFAULT NULL,
                    ADD COLUMN `cost_per_kwh` DOUBLE NULL DEFAULT NULL,
                    ADD COLUMN `cost_per_session` DOUBLE NULL DEFAULT NULL,
                    ADD COLUMN `cost_per_minute` DOUBLE NULL DEFAULT NULL,
                    ADD COLUMN `cost_idle_fee_total` DOUBLE NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("chargingstate", "cost_kwh_meter_invoice"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD Column cost_kwh_meter_invoice");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `chargingstate` 
                    ADD COLUMN `cost_kwh_meter_invoice` DOUBLE NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("chargingstate", "meter_vehicle_kwh_start"))
            {
                string sql = "ALTER TABLE chargingstate ADD COLUMN meter_vehicle_kwh_start double NULL,  ADD COLUMN meter_vehicle_kwh_end double NULL, ADD COLUMN meter_utility_kwh_start double NULL, ADD COLUMN meter_utility_kwh_end double NULL, ADD COLUMN meter_utility_kwh_sum double NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "hidden"))
            {
                string sql = "ALTER TABLE chargingstate ADD hidden BOOLEAN NOT NULL DEFAULT FALSE ";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }
            if (!DBHelper.ColumnExists("chargingstate", "combined_into"))
            {
                string sql = "ALTER TABLE chargingstate ADD combined_into INT NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }

            if (!DBHelper.ColumnExists("chargingstate", "meter_vehicle_kwh_sum"))
            {
                string sql = "ALTER TABLE chargingstate ADD meter_vehicle_kwh_sum DOUBLE NULL DEFAULT NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);

                DBHelper.ExecuteSQLQuery("update chargingstate set meter_vehicle_kwh_sum = meter_vehicle_kwh_end - meter_vehicle_kwh_start where meter_vehicle_kwh_sum is null and meter_vehicle_kwh_start is not null and meter_vehicle_kwh_end is not null", 300);
                DBHelper.ExecuteSQLQuery("update chargingstate set cost_kwh_meter_invoice = meter_vehicle_kwh_end - meter_vehicle_kwh_start where cost_kwh_meter_invoice is null and meter_vehicle_kwh_start is not null and meter_vehicle_kwh_end is not null and charge_energy_added < (meter_vehicle_kwh_end - meter_vehicle_kwh_start)", 300);

                DBHelper.ExecuteSQLQuery("update chargingstate set meter_utility_kwh_sum = meter_utility_kwh_end - meter_utility_kwh_start where meter_utility_kwh_sum is null and meter_utility_kwh_start is not null and meter_utility_kwh_end is not null", 300);
            }

            InsertCarID_Column("chargingstate");

            if (!DBHelper.ColumnExists("chargingstate", "wheel_type"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD Column wheel_type");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `chargingstate` ADD COLUMN `wheel_type` VARCHAR(40) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("chargingstate", "co2_g_kWh"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD Column co2_g_kWh");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `chargingstate` ADD COLUMN `co2_g_kWh` int NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("chargingstate", "country"))
            {
                Logfile.Log("ALTER TABLE chargingstate ADD Column country");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `chargingstate` ADD COLUMN `country` varchar(80) NULL DEFAULT NULL", 600);
            }
        }

        private static void CheckDBSchema_charging()
        {
            if (!DBHelper.ColumnExists("charging", "charger_pilot_current"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN charger_pilot_current INT NULL, ADD COLUMN charge_current_request INT NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN charger_pilot_current INT NULL, ADD COLUMN charge_current_request INT NULL");
            }

            if (!DBHelper.ColumnExists("charging", "battery_heater"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN battery_heater TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN battery_heater TINYINT(1) NULL", 600);
            }

            if (!DBHelper.ColumnExists("charging", "battery_range_km"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN battery_range_km DOUBLE NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN battery_range_km DOUBLE NULL", 600);
            }

            if (!DBHelper.ColumnExists("charging", "charger_actual_current_calc"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN charger_actual_current_calc INT NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN charger_actual_current_calc INT NULL");
            }

            if (!DBHelper.ColumnExists("charging", "charger_phases_calc"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN charger_phases_calc TINYINT(1) NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN charger_phases_calc TINYINT(1) NULL", 600);
            }

            if (!DBHelper.ColumnExists("charging", "charger_power_calc_w"))
            {
                Logfile.Log("ALTER TABLE charging ADD COLUMN charger_power_calc_w INT NULL");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("ALTER TABLE charging ADD COLUMN charger_power_calc_w INT NULL", 600);
            }

            InsertCarID_Column("charging"); 
        }

        private static void CheckDBSchema_car_version()
        {
            if (!DBHelper.TableExists("car_version"))
            {
                Logfile.Log("CREATE TABLE car_version (id int NOT NULL AUTO_INCREMENT, StartDate datetime NOT NULL, version varchar(50), PRIMARY KEY(id))");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("CREATE TABLE car_version (id int NOT NULL AUTO_INCREMENT, StartDate datetime NOT NULL, version varchar(50), PRIMARY KEY(id))");
            }

            InsertCarID_Column("car_version");
        }

        private static void CheckDBSchema_cars()
        {
            if (!DBHelper.TableExists("cars"))
            {
                Logfile.Log("create table cars");
                DBHelper.ExecuteSQLQuery(@"CREATE TABLE `cars` (
                        `id` int(11) NOT NULL,
                        `tesla_name` varchar(45) DEFAULT NULL,
                        `tesla_password` varchar(45) DEFAULT NULL,
                        `tesla_carid` int(11) DEFAULT NULL,
                        `tesla_token` varchar(100) DEFAULT NULL,
                        `tesla_token_expire` datetime DEFAULT NULL,
                        `tasker_hash` varchar(10) DEFAULT NULL,
                        `model` varchar(45) DEFAULT NULL,
                        `model_name` varchar(45) DEFAULT NULL,
                        `wh_tr` double DEFAULT NULL,
                        `db_wh_tr` double DEFAULT NULL,
                        `db_wh_tr_count` int(11) DEFAULT NULL,
                        `car_type` varchar(45) DEFAULT NULL,
                        `car_special_type` varchar(45) DEFAULT NULL,
                        `car_trim_badging` varchar(45) DEFAULT NULL,
                        `display_name` varchar(45) DEFAULT NULL,
                        `raven` bit(1) DEFAULT NULL,
                        `Battery` varchar(45) DEFAULT NULL,
                        PRIMARY KEY (`id`)
                    ) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_ci;", 600);

                try
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        con.Open();
                        using (MySqlCommand cmd = new MySqlCommand("INSERT INTO cars (id,tesla_name,tesla_password,tesla_carid, display_name) values (1, @tesla_name, @tesla_password, @tesla_carid, 'Tesla')", con))
                        {
                            cmd.Parameters.AddWithValue("@tesla_name", ApplicationSettings.Default.TeslaName);
                            cmd.Parameters.AddWithValue("@tesla_password", ApplicationSettings.Default.TeslaPasswort);
                            cmd.Parameters.AddWithValue("@tesla_carid", ApplicationSettings.Default.Car);
                            _ = SQLTracer.TraceNQ(cmd, out _);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }
            }

            if (!DBHelper.ColumnExists("cars", "vin"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column vin");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` 
                    ADD COLUMN `vin` VARCHAR(20) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "freesuc"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column freesuc");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `freesuc` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "lastscanmytesla"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column lastscanmytesla");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `lastscanmytesla` datetime NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "refresh_token"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column refresh_token");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `refresh_token` TEXT NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "ABRP_token"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column ABRP_token");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `ABRP_token` VARCHAR(40) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "ABRP_mode"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column ABRP_mode");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `ABRP_mode` TINYINT(1) NULL DEFAULT 0", 600);
            }

            if (!DBHelper.ColumnExists("cars", "SuCBingo_user"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column SuCBingo_user");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `SuCBingo_user` VARCHAR(40) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "SuCBingo_apiKey"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column SuCBingo_apiKey");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `SuCBingo_apiKey` VARCHAR(100) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "meter_type"))
            {
                string sql = "ALTER TABLE cars ADD COLUMN meter_type varchar(20) NULL, ADD COLUMN meter_host varchar(50) NULL, ADD COLUMN meter_parameter varchar(200) NULL";
                Logfile.Log(sql);
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(sql, 300);
            }

            if (DBHelper.GetColumnType("cars", "tesla_token").Contains("varchar"))
            {
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("alter table cars modify tesla_token TEXT NULL", 120);
            }

            if (!DBHelper.ColumnExists("cars", "wheel_type"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column wheel_type");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD COLUMN `wheel_type` VARCHAR(40) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "fleetAPI"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column fleetAPI");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `fleetAPI` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "fleetAPIaddress"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column fleetAPIaddress");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `fleetAPIaddress` VARCHAR(200) NULL DEFAULT NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "oldAPIchinaCar"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column oldAPIchinaCar");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `oldAPIchinaCar` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "needVirtualKey"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column needVirtualKey");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `needVirtualKey` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "needCommandPermission"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column needCommandPermission");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `needCommandPermission` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "needFleetAPI"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column needFleetAPI");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `needFleetAPI` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "access_type"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column access_type");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `access_type` varchar(20) NULL", 600);
            }

            if (!DBHelper.ColumnExists("cars", "virtualkey")) 
            {
                Logfile.Log("ALTER TABLE cars ADD Column virtualkey");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `virtualkey` TINYINT UNSIGNED  NULL DEFAULT '0'", 600);
            }

            if (!DBHelper.ColumnExists("cars", "fleetTelemetryUnsupported"))
            {
                Logfile.Log("ALTER TABLE cars ADD Column fleetTelemetryUnsupported");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery(@"ALTER TABLE `cars` ADD `fleetTelemetryUnsupported` TINYINT UNSIGNED NOT NULL DEFAULT '0'", 600);
            }
        }

        private static void CheckDBSchema_can()
        {
            if (!DBHelper.TableExists("can"))
            {
                Logfile.Log("CREATE TABLE `can` (`datum` datetime NOT NULL, `id` mediumint NOT NULL, `val` double DEFAULT NULL, PRIMARY KEY(`datum`,`id`) ) ENGINE = InnoDB DEFAULT CHARSET = latin1;");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery("CREATE TABLE `can` (`datum` datetime NOT NULL, `id` mediumint NOT NULL, `val` double DEFAULT NULL, PRIMARY KEY(`datum`,`id`) ) ENGINE = InnoDB DEFAULT CHARSET = latin1;");
            }

            InsertCarID_Column("can");
        }

        public static string UpdateApacheConfig(string path = "/etc/apache2/apache2.conf", bool write = true)
        {
            if (!File.Exists(path))
                return "";

            string temp = File.ReadAllText(path);
            if (temp.Contains("<Directory /var/www/>"))
            {
                string pattern = "(<Directory \\/var\\/www\\/>)(.+?)(AllowOverride [A-Za-z]+)(.+?)(<\\/Directory>)";
                Regex r = new Regex(pattern, RegexOptions.Compiled | RegexOptions.Singleline);
                var m = r.Match(temp);
                if (!m.Success)
                {
                    Logfile.Log("Apache Config AllowOverride not found!!!");
                    return temp;
                }
                else if (m.Groups.Count != 6 || m.Groups[3].Value != "AllowOverride All")
                {
                    string oldValue = "";
                    if (m.Groups.Count > 3)
                        oldValue = m.Groups[3].Value;

                    Logfile.Log("Apache Config changed! Old: " + oldValue);
                }

                temp = r.Replace(temp, "$1$2AllowOverride All$4$5");
            }

            if (write)
                File.WriteAllText(path, temp);

            return temp;
        }

        public static async Task DownloadUpdateAndInstall()
        {
            try
            {
                await DownloadUpdateAndInstallInternal();
            }
            catch (Exception ex)
            {
                // DownloadUpdateAndInstall() is called fire-and-forget (without await), without this
                // wrapper exceptions would be unobserved task exceptions and silently lost
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Error in DownloadUpdateAndInstall: " + ex.ToString());
                Logfile.ExceptionWriter(ex, "Error in DownloadUpdateAndInstall");

                // close the gap in the central update log: without this, an exception between the
                // "start" step and "download" (backup/optipng/certupdate/housekeeping) left a start
                // row without any error information - the device looked silently dead
                if (File.Exists(FileManager.GetCmdUpdatedTxt()))
                {
                    ReportUpdateStep("error", "error", currentUpdatePhase + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            }
        }

        // central update logging: every important update step is reported to teslalogger.de
        // (MySQL table teslalogger_update_log) so stuck or failing devices can be found with SQL
        public static void ReportUpdateStep(string step, string status, string detail = "")
        {
            try
            {
                if (Tools.IsDocker())
                {
                    return;
                }

                Thread t = new Thread(() =>
                {
                    try
                    {
                        // right after a reboot the local MariaDB may still be starting - the token
                        // comes from the DB, so give it some time here (this thread blocks nothing).
                        // a fresh installation without cars answers immediately: no point in retrying
                        string token = string.Empty;
                        for (int x = 0; x < 15 && token.Length == 0; x++)
                        {
                            token = GetUpdateLogToken(out bool dbAnswered);
                            if (token.Length == 0 && !dbAnswered)
                            {
                                Thread.Sleep(2000);
                            }
                            else
                            {
                                break;
                            }
                        }

                        string version = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                        string channel = File.Exists("BETA") ? "beta" : "stable";
                        if (detail != null && detail.Length > 400)
                        {
                            detail = detail.Substring(0, 400);
                        }
                        string url = "https://teslalogger.de/update_log.php"
                            + "?token=" + Uri.EscapeDataString(token)
                            + "&step=" + Uri.EscapeDataString(step)
                            + "&status=" + Uri.EscapeDataString(status)
                            + "&version=" + Uri.EscapeDataString(version)
                            + "&channel=" + Uri.EscapeDataString(channel)
                            + "&detail=" + Uri.EscapeDataString(detail ?? string.Empty);
                        using (HttpClient httpClient = new HttpClient())
                        {
                            httpClient.Timeout = TimeSpan.FromSeconds(20);
                            _ = httpClient.GetStringAsync(url).GetAwaiter().GetResult();
                        }
                    }
                    catch (Exception ex)
                    {
                        // central update logging must never break the update itself
                        Logfile.Log("ReportUpdateStep failed: " + ex.Message);
                    }
                });
                t.IsBackground = true;
                t.Start();
            }
            catch (Exception) { }
        }

        private static string GetUpdateLogToken(out bool dbAnswered)
        {
            // same identifier as the Exceptionless user identity (Tools.FirstCarUserID)
            try
            {
                return EventBuilderExtension.GetFirstCarUserID(out dbAnswered) ?? string.Empty;
            }
            catch (Exception)
            {
                dbAnswered = false;
                return string.Empty;
            }
        }

        // free SD card space for the central update log (early warning for "disk full" update failures)
        private static string GetFreeSpaceDetail()
        {
            try
            {
                return "free: " + Tools.FreeDiskSpaceMB() + " MB";
            }
            catch (Exception)
            {
                return "free: ?";
            }
        }

        // TLUpdate writes /etc/teslalogger/update_done.txt after its copy step - report and delete it here,
        // because TLUpdate itself has no tasker token and no database connection
        private static void CheckUpdateDoneMarker()
        {
            try
            {
                const string marker = "/etc/teslalogger/update_done.txt";
                if (File.Exists(marker))
                {
                    ReportUpdateStep("update_done", "ok", File.ReadAllText(marker));
                    File.Delete(marker);
                }
            }
            catch (Exception) { }
        }

        private static async Task DownloadUpdateAndInstallInternal()
        {
            DownloadUpdateAndInstallStarted = true;
            CheckNET8Installed();
            CheckUpdateDoneMarker();

            if (File.Exists(FileManager.GetCmdUpdatedTxt()))
            {
                Logfile.Log("Update skipped!");
                if (Tools.IsDotnet8())
                {
                    try
                    {
                        done?.Cancel();
                    }
                    catch (Exception) { }
                }
                else
                {
                    try
                    {
                        comfortingMessagesCTS.Cancel();
                        ComfortingMessages.Wait();
                    }
                    catch (Exception) { }
                }
                return;
            }

            File.AppendAllText(FileManager.GetCmdUpdatedTxt(), DateTime.Now.ToLongTimeString());
            Logfile.Log("Start update");
            ExceptionlessClient.Default.CreateLog("Install", "Start update from " + Assembly.GetExecutingAssembly().GetName().Version).Submit();

            // first step of every update: was it triggered by the web gui (update_manual.txt from
            // update.php) or by the daily version check - plus free SD space as early warning
            string startDetail = "automatic";
            try
            {
                if (File.Exists("/etc/teslalogger/update_manual.txt"))
                {
                    startDetail = "manual";
                    File.Delete("/etc/teslalogger/update_manual.txt");
                }
            }
            catch (Exception) { }
            try
            {
                startDetail += ", " + GetFreeSpaceDetail();
            }
            catch (Exception) { }
            startDetail += ", to " + WebHelper.GetOnlineTeslaloggerVersion();
            ReportUpdateStep("start", "start", startDetail);
            currentUpdatePhase = "backup";

           if (Tools.IsDockerNET8())
            {
                await WatchtowerUpdateAsync();
                return;
            }
            else if (Tools.IsMono() || Tools.IsDotnet8())
            {
                Chmod("VERSION", 666);
                Chmod("settings.json", 666);
                Chmod("/etc/teslalogger/cmd_updated.txt", 666);
                Chmod("MQTTClient.exe.config", 666);

                if (!File.Exists("NOBACKUPONUPDATE"))
                {
                    // a failing backup must not abort the update
                    try
                    {
                        Logfile.Log("Create backup");
                        Tools.ExecMono("/bin/bash", "/etc/teslalogger/backup.sh");
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log("Exception creating backup: " + ex.ToString());
                    }
                }

                currentUpdatePhase = "optipng";
                if (!File.Exists("/usr/bin/optipng") || !Tools.ExecMono("optipng", "-version", false).Contains("OptiPNG version"))
                {
                    Logfile.Log("Try to install optipng");
                    ExceptionlessClient.Default.CreateLog("Install", "Try to install optipng", Exceptionless.Logging.LogLevel.Warn).Submit();

                    if (Tools.ExecMono("apt-get", "-y install optipng", false).Contains("apt --fix-broken"))
                    {
                        Logfile.Log("Info: apt-get cannot install optipng");
                    }
                    else
                    {
                        string ret = Tools.ExecMono("optipng", "-version");
                        if (ret == null)
                            ret = "NULL";

                        ExceptionlessClient.Default.CreateLog("Install", "optipng: " + ret, Exceptionless.Logging.LogLevel.Warn).Submit();
                    }
                }

                currentUpdatePhase = "certupdate";
                CertUpdate();

                // run housekeeping to make sure there is enough free disk space
                currentUpdatePhase = "housekeeping";
                Tools.Housekeeping();

                // download update package from teslalogger.de
                currentUpdatePhase = "download";
                bool httpDownloadSuccessful = false;
                bool zipExtractSuccessful = false;
                string updateURL = Environment.GetEnvironmentVariable("TESLALOGGER_UPDATE_URL");
                if (string.IsNullOrEmpty(updateURL))
                {
                    if (File.Exists("BETA"))
                    {
                        Logfile.Log("YOU ARE USING BETA UPDATES");
                        updateURL = "https://teslalogger.de/upload/RPI-NET8-beta.zip";
                    }
                    else
                    {
                        updateURL = "https://teslalogger.de/upload/RPI-NET8.zip";
                    }
                }

                // do NOT put the package into /etc/teslalogger/tmp: UpdateGrafana() runs in parallel
                // at startup and wipes the whole tmp folder (rm -rf /etc/teslalogger/tmp/*), which
                // deletes the zip while it is still being written (open file on Linux -> no error,
                // but File.Exists() is false afterwards and the update silently aborts)
                string updatepackage = "/etc/teslalogger/update.zip";
                try
                {
                    if (File.Exists(updatepackage))
                    {
                        File.Delete(updatepackage);
                    }
                    using (HttpClient httpClient = new HttpClient())
                    {
                        Logfile.Log($"downloading update package from {updateURL}");
                        using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                        using (Stream downloadStream = await httpClient.GetStreamAsync(updateURL, cts.Token))
                        using (FileStream fileStream = new FileStream(updatepackage, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                        {
                            await downloadStream.CopyToAsync(fileStream, 81920, cts.Token);
                        }
                        Logfile.Log($"update package downloaded to {updatepackage}");
                        httpDownloadSuccessful = true;
                        ReportUpdateStep("download", "ok", updateURL);

                        ExceptionlessClient.Default.CreateLog("Install", "Update Download successful").Submit();
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("Exception during download from teslalogger.de: " + ex.ToString());
                    Logfile.ExceptionWriter(ex, "Exception during download from teslalogger.de");
                    ReportUpdateStep("download", "error", ex.Message);
                }

                // unzip downloaded update package, the zip contains folder "TeslaLogger" at its root
                currentUpdatePhase = "unzip";
                if (httpDownloadSuccessful)
                {
                    try
                    {
                        if (File.Exists(updatepackage))
                        {
                            if (Directory.Exists("/etc/teslalogger/git"))
                            {
                                Directory.Delete("/etc/teslalogger/git", true);
                            }
                            Directory.CreateDirectory("/etc/teslalogger/git");

                            Logfile.Log($"unzip update package {updatepackage} to /etc/teslalogger/git");
                            ZipFile.ExtractToDirectory(updatepackage, "/etc/teslalogger/git");

                            if (Directory.Exists("/etc/teslalogger/git/TeslaLogger/GrafanaPlugins"))
                            {
                                Logfile.Log("update package: download and unzip successful");
                                zipExtractSuccessful = true;

                                // free the ~60 MB again, the package is extracted now
                                try
                                {
                                    File.Delete(updatepackage);
                                }
                                catch (Exception) { }

                                ExceptionlessClient.Default.CreateLog("Install", "Update Zip Extract Successful").FirstCarUserID().Submit();
                                ReportUpdateStep("unzip", "ok", GetFreeSpaceDetail());
                            }
                        }
                        else
                        {
                            Logfile.Log("update package missing after download: " + updatepackage);
                            ReportUpdateStep("unzip", "error", "package missing after download");
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log("Exception during unzip of downloaded update package: " + ex.ToString());
                        Logfile.ExceptionWriter(ex, "Exception during unzip of downloaded update package");
                        ReportUpdateStep("unzip", "error", ex.Message);
                    }
                }

                if (zipExtractSuccessful == false)
                {
                    Logfile.Log("update aborted: download or unzip of update package failed");
                    ReportUpdateStep("abort", "error");

                    // the update wrote cmd_updated.txt at its start - remove it again, otherwise
                    // every further update attempt would end in "Update skipped!"
                    try
                    {
                        if (File.Exists(FileManager.GetCmdUpdatedTxt()))
                        {
                            File.Delete(FileManager.GetCmdUpdatedTxt());
                            Logfile.Log("deleted " + FileManager.GetCmdUpdatedTxt());
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log("Exception deleting cmd_updated.txt: " + ex.ToString());
                    }
                    return;
                }

                // each copy is protected on its own: one failing copy (e.g. locked file, missing
                // source) must not abort the whole update and prevent TLUpdate.exe from starting
                currentUpdatePhase = "copy";
                try
                {
                    Tools.CopyFilesRecursively(new DirectoryInfo("/etc/teslalogger/git/TeslaLogger/GrafanaPlugins"), new DirectoryInfo("/var/lib/grafana/plugins"));
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("Exception copying GrafanaPlugins: " + ex.ToString());
                }
                try
                {
                    Tools.CopyFilesRecursively(new DirectoryInfo("/etc/teslalogger/git/TeslaLogger/www"), new DirectoryInfo("/var/www/html"));
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("Exception copying www: " + ex.ToString());
                }
                try
                {
                    Tools.CopyFile("/etc/teslalogger/git/TeslaLogger/bin/geofence.csv", "/etc/teslalogger/geofence.csv");
                    // in the Docker setup Grafana runs in its own container - the provisioning
                    // folder does not exist inside the teslalogger container, so skip the copy
                    // instead of throwing (spammed an Exceptionless error on every Docker update)
                    if (Directory.Exists("/etc/grafana/provisioning/dashboards"))
                        Tools.CopyFile("/etc/teslalogger/git/TeslaLogger/GrafanaConfig/sample.yaml", "/etc/grafana/provisioning/dashboards/sample.yaml");
                    else
                        Logfile.Log("sample.yaml not copied: /etc/grafana/provisioning/dashboards does not exist");
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("Exception copying geofence.csv / sample.yaml: " + ex.ToString());
                }

                try
                {
                    // OVMS and sqlschema like in the Docker image
                    if (Directory.Exists("/etc/teslalogger/git/OVMSLogger/bin/Debug/net8.0"))
                    {
                        Tools.CopyFilesRecursively(new DirectoryInfo("/etc/teslalogger/git/OVMSLogger/bin/Debug/net8.0"), new DirectoryInfo("/etc/teslalogger/OVMS"));
                    }
                    if (File.Exists("/etc/teslalogger/git/TeslaLogger/sqlschema.sql"))
                    {
                        if (!Directory.Exists("/etc/teslalogger/sqlschema"))
                        {
                            _ = Directory.CreateDirectory("/etc/teslalogger/sqlschema");
                        }
                        Tools.CopyFile("/etc/teslalogger/git/TeslaLogger/sqlschema.sql", "/etc/teslalogger/sqlschema/sqlschema.sql");
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("Exception copying OVMS / sqlschema: " + ex.ToString());
                }

                try
                {
                    if (!Directory.Exists("/var/lib/grafana/dashboards"))
                    {
                        Directory.CreateDirectory("/var/lib/grafana/dashboards");
                    }

                    if (!File.Exists("/etc/teslalogger/MQTTClient.exe.config"))
                    {
                        Logfile.Log("Copy empty MQTTClient.exe.config file");
                        Tools.CopyFile("/etc/teslalogger/git/MQTTClient/App.config", "/etc/teslalogger/MQTTClient.exe.config");
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }

                // running in TeslaLogger.exe, prepare update in separate process
                if (Process.GetCurrentProcess().ProcessName.Equals("TeslaLogger") || Process.GetCurrentProcess().ProcessName == "dotnet")
                {
                    // save current json of all cars to KVS, protected on its own: a car without
                    // json yet must not prevent TLUpdate.exe from starting
                    try
                    {
                        foreach (Car car in Car.Allcars)
                        {
                            car.CurrentJSON.ToKVS();
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log("Exception in CurrentJSON.ToKVS: " + ex.ToString());
                    }

                    currentUpdatePhase = "tlupdate";
                    try
                    {
                        Tools.CopyFile("/etc/teslalogger/git/TeslaLogger/bin/TLUpdate.exe", "/etc/teslalogger/TLUpdate.exe");
                        Chmod("/etc/teslalogger/TLUpdate.exe", 777); // Set executable permissions
                        ExceptionlessClient.Default.CreateLog("Install", "Update finished!").FirstCarUserID().Submit();
                        await ExceptionlessClient.Default.ProcessQueueAsync();
                        using (Process process = new Process
                        {
                            StartInfo = new ProcessStartInfo
                            {
                                // Start via shell using nohup so the update process is detached
                                 FileName = "/bin/bash",
                                 Arguments = "-c \"nohup /etc/teslalogger/TLUpdate.exe >> /etc/teslalogger/nohup.out 2>&1 &\"",
                                UseShellExecute = true,
                                CreateNoWindow = true,
                                WorkingDirectory = "/etc/teslalogger"
                            }
                        })
                        {
                            Logfile.Log(" *** starting TLUpdate.exe now (detached, stdout -> /etc/teslalogger/nohup.out) ***");
                            process.Start();
                            ReportUpdateStep("tlupdate_started", "ok");

                            Thread.Sleep(5*60*1000); // 5 minutes
                        }
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log(ex.ToString());
                    }
                }

            }
        }

        internal static async Task WatchtowerUpdateAsync()
        {
            try
            {
                Logfile.Log("use Watchtower");

                using var client = new HttpClient();
                var cts = new CancellationTokenSource(TimeSpan.FromSeconds(WatchtowerTimeoutSeconds));
                client.DefaultRequestHeaders.Add("Authorization", WatchtowerAuthorizationToken);

                var response = await client.PostAsync("http://watchtower:8080/v1/update", null, cts.Token);
                var resultContent = await response.Content.ReadAsStringAsync(cts.Token);
                Logfile.Log("Watchtower update response: " + resultContent);

                if (response.IsSuccessStatusCode)
                {
                    Logfile.Log("Watchtower update triggered successfully.");
                    ExceptionlessClient.Default.CreateLog("Watchtower", "Update OK: " + resultContent).Submit();
                }
                else
                {
                    Logfile.Log("Watchtower update failed with status code: " + response.StatusCode);
                    ExceptionlessClient.Default.CreateLog("Watchtower", $"Update failed: [{response.StatusCode}] - {resultContent}", LogLevel.Error).Submit();
                }
            }
            catch (OperationCanceledException)
            {
                Logfile.Log("Watchtower update timed out after " + WatchtowerTimeoutSeconds + " seconds");
                ExceptionlessClient.Default.CreateLog("Watchtower", $"Update timed out after {WatchtowerTimeoutSeconds}s", LogLevel.Error).Submit();
            }
            catch (Exception ex)
            {
                Logfile.Log("Watchtower update error: " + ex.Message);
                ex.ToExceptionless().FirstCarUserID().Submit();
            }
        }

        private static void CheckNET8Installed()
        {
            try
            {
                if (Tools.IsMono() && !Tools.IsDocker())
                {
                    var net8version = Tools.GetNET8Version();
                    if (net8version?.Contains("8.") == true)
                    {
                        ExceptionlessClient.Default.CreateFeatureUsage("DOTNET8").FirstCarUserID().AddObject(net8version, "DOTNET8").Submit();
                    }
                    else
                    {
                        var t = new Thread(() =>
                        {
                            Logfile.Log("Install .NET 8");

                            Tools.ExecMono("wget", "https://dot.net/v1/dotnet-install.sh -O /home/dotnet-install.sh");
                            UpdateTeslalogger.Chmod("/home/dotnet-install.sh", 777, true);
                            Tools.ExecMono("/bin/bash", "/home/dotnet-install.sh --runtime aspnetcore --channel 8.0 --install-dir /home/cli");
                            //Tools.ExecMono("export", "export DOTNET_ROOT=/home/cli");
                            //Tools.ExecMono("export", "export PATH=$PATH:$DOTNET_ROOT:$DOTNET_ROOT/tools");

                            var temp = Tools.GetNET8Version();
                            if (temp?.Contains("8.") == true)
                            {
                                Logfile.Log(".NET 8 installed: " + temp);
                                ExceptionlessClient.Default.CreateFeatureUsage("DOTNET8").FirstCarUserID().AddObject(temp, "DOTNET8").Submit();
                            }
                        });

                        t.Name = "DOTNET8InstallThread";
                        t.Start();
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();
            }
        }

        public static void CertUpdate()
        {
            if (Tools.IsDockerNET8())
                return;

            try
            {
                // https://github.com/KSP-CKAN/CKAN/wiki/SSL-certificate-errors#removing-expired-lets-encrypt-certificates
                // disable the expired DST_Root_CA_X3 certificate in /etc/ca-certificates.conf
                // (done in C#: ExecMono runs without a shell, so a sed one-liner with shell
                // quoting would pass the quotes to sed literally -> "unknown command: `''")
                const string caconf = "/etc/ca-certificates.conf";
                if (File.Exists(caconf))
                {
                    string[] lines = File.ReadAllLines(caconf);
                    bool changed = false;
                    for (int x = 0; x < lines.Length; x++)
                    {
                        if (lines[x] == "mozilla/DST_Root_CA_X3.crt")
                        {
                            lines[x] = "!mozilla/DST_Root_CA_X3.crt";
                            changed = true;
                        }
                    }
                    if (changed)
                    {
                        File.WriteAllLines(caconf, lines);
                        Logfile.Log("CertUpdate: disabled expired DST_Root_CA_X3 certificate");
                    }
                }

                Tools.ExecMono("update-ca-certificates", "");
                Tools.ExecMono("cert-sync", "/etc/ssl/certs/ca-certificates.crt");
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private static void CheckBackupCrontab()
        {
            try
            {
                // Logfile.Log("check crontab!");

                if (Tools.GetOsVersion().Contains("RPI4"))
                {
                    string crontab = "/etc/crontab";

                    if (File.ReadAllText(crontab).Contains("/etc/teslalogger/backup.sh"))
                        return;

                    Logfile.Log("append backup.sh to crontab!");
                    File.AppendAllText(crontab, "0 1 * * * root /bin/bash /etc/teslalogger/backup.sh\n");
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private static void CreateEmptyWeatherIniFile()
        {
            try
            {
                // create empty weather.ini file
                string filepath = Path.Combine(FileManager.GetExecutingPath(), "weather.ini");
                if (!File.Exists(filepath))
                {
                    File.WriteAllText(filepath, "city = \"Berlin, de\"\r\nappid = \"12345678901234567890123456789012\"");
                }

                Chmod(filepath, 666, false);
            }
            catch (Exception)
            { }
        }

        private static void InsertCarID_Column(string table)
        {
            if (!DBHelper.ColumnExists(table, "CarID"))
            {
                Logfile.Log($"ALTER TABLE {table} ADD Column CarID");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery($"ALTER TABLE `{table}` ADD COLUMN `CarID` TINYINT NULL DEFAULT NULL", 6000);
                DBHelper.ExecuteSQLQuery($"update {table} set CarID=1", 6000);
            }
            if (DBHelper.GetColumnType(table, "CarID") == "tinyint")
            {
                Logfile.Log($"ALTER TABLE `{table}` MODIFY `CarID` INT UNSIGNED");
                AssertAlterDB();
                DBHelper.ExecuteSQLQuery($"ALTER TABLE `{table}` MODIFY `CarID` INT UNSIGNED", 6000);
            }
        }

        public static void CheckDBCharset()
        {
            try
            {
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();
                    using (MySqlCommand cmd = new MySqlCommand("SELECT default_character_set_name FROM information_schema.SCHEMATA WHERE schema_name = 'teslalogger'; ", con))
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            string charset = dr[0].ToString();

                            if (charset != "utf8mb4")
                            {
                                dr.Close();

                                Logfile.Log("Change database charset to utf8mb4");
                                AssertAlterDB();
                                using (var cmd2 = new MySqlCommand("ALTER DATABASE teslalogger CHARACTER SET = utf8mb4 COLLATE = utf8mb4_unicode_ci", con))
                                {
                                    _ = SQLTracer.TraceNQ(cmd2, out _);
                                }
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
        }

        // Upload limit for the restore page. 300M was too small: a mysqldump of a long standing
        // Teslalogger is bigger, and Apache then throws away the whole POST body before PHP runs
        // ("POST Content-Length of ... exceeds the limit of ... bytes").
        const string PHPUploadLimit = "1G";

        private static void UpdatePHPini()
        {
            try
            {
                // The path contains the PHP version: 7.0 on the old images, 7.3 on buster, 8.x on
                // newer ones, so update every installed version instead of two hard coded paths.
                foreach (string phpinipath in GetPHPiniPaths())
                {
                    string phpini = File.ReadAllText(phpinipath);
                    string newphpini = phpini;

                    newphpini = SetPHPiniSize(newphpini, "post_max_size", PHPUploadLimit);
                    newphpini = SetPHPiniSize(newphpini, "upload_max_filesize", PHPUploadLimit);
                    // Uploading some hundred megabytes takes longer than the 60 s default and PHP
                    // counts that time as input parsing, which aborts the upload.
                    newphpini = SetPHPiniTime(newphpini, "max_input_time", "-1");

                    if (newphpini != phpini)
                    {
                        File.WriteAllText(phpinipath, newphpini);
                        Logfile.Log("PHP.ini changed: " + phpinipath);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private static IEnumerable<string> GetPHPiniPaths()
        {
            if (!Directory.Exists("/etc/php"))
                yield break;

            foreach (string version in Directory.GetDirectories("/etc/php"))
            {
                foreach (string sapi in new string[] { "apache2", "fpm" })
                {
                    string phpinipath = Path.Combine(version, sapi, "php.ini");
                    if (File.Exists(phpinipath))
                        yield return phpinipath;
                }
            }
        }

        // Sets a php.ini size option, but only raises it: a value the user raised by hand must
        // never be lowered again by an update.
        private static string SetPHPiniSize(string phpini, string name, string minimum)
        {
            Match match = Regex.Match(phpini, "^[ \t]*;?[ \t]*" + name + "[ \t]*=[ \t]*(\\S*)", RegexOptions.Multiline);
            if (!match.Success)
                return phpini;

            if (PHPSizeToBytes(match.Groups[1].Value) >= PHPSizeToBytes(minimum))
                return phpini;

            return Regex.Replace(phpini, "^[ \t]*;?[ \t]*" + name + "[ \t]*=.*$", name + " = " + minimum, RegexOptions.Multiline);
        }

        // Same for a timeout option: -1 means unlimited, everything below that is raised.
        private static string SetPHPiniTime(string phpini, string name, string seconds)
        {
            Match match = Regex.Match(phpini, "^[ \t]*;?[ \t]*" + name + "[ \t]*=[ \t]*(\\S*)", RegexOptions.Multiline);
            if (!match.Success)
                return phpini;

            if (!long.TryParse(match.Groups[1].Value, out long current) || current < 0)
                return phpini;

            return Regex.Replace(phpini, "^[ \t]*;?[ \t]*" + name + "[ \t]*=.*$", name + " = " + seconds, RegexOptions.Multiline);
        }

        // php.ini sizes are written with a K/M/G suffix, a plain number is bytes.
        private static long PHPSizeToBytes(string value)
        {
            value = value.Trim();

            if (!long.TryParse(value, out long bytes))
            {
                if (value.Length < 2 || !long.TryParse(value.Substring(0, value.Length - 1), out bytes))
                    return 0;

                switch (value.Substring(value.Length - 1).ToLowerInvariant())
                {
                    case "k": bytes *= 1024; break;
                    case "m": bytes *= 1024 * 1024; break;
                    case "g": bytes *= 1024 * 1024 * 1024; break;
                    default: return 0;
                }
            }

            return bytes;
        }

        private static async Task FileCheckerAsync(object state)
        {
            try
            {
                // System.Diagnostics.Debug.WriteLine("FileChecker");

                if (File.Exists(cmd_restart_path))
                {
                    string content = File.ReadAllText(cmd_restart_path);
                    if (content.Contains("update"))
                    {
                        Logfile.Log("Update Request!");

                        if (File.Exists("/etc/teslalogger/cmd_updated.txt"))
                        {
                            Logfile.Log("delete cmd_updated.txt");

                            File.Delete("/etc/teslalogger/cmd_updated.txt");
                        }
                    }

                    File.Delete(cmd_restart_path);

                    if (Tools.IsDocker())
                    {
                        Logfile.Log("Restart Request!");

                        Environment.Exit(0);
                    }
                }

                if (!shareDataOnStartup && Tools.IsShareData())
                {
                    foreach (Car c in Car.Allcars)
                    {
                        shareDataOnStartup = true;
                        Logfile.Log("ShareData turned on!");

                        ShareData sd = new ShareData(c);
                        await sd.SendAllChargingDataAsync();
                        await sd.SendDegradationDataAsync();
                    }
                }

            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private static void UpdateDBViews()
        {
            try
            {
                Logfile.Log("UpdateDBViews: trip");
                DBHelper.ExecuteSQLQuery("DROP VIEW IF EXISTS `trip`");
                string s = DBViews.Trip;

                Tools.GrafanaSettings(out string power, out string temperature, out string length, out string pressure, out string language,
                    out string URL_Admin, out string Range, out _, out _, out _);

                if (Range == "RR")
                {
                    s = s.Replace("`pos_start`.`ideal_battery_range_km` AS `StartRange`,", "`pos_start`.`battery_range_km` AS `StartRange`,");
                    s = s.Replace("`pos_end`.`ideal_battery_range_km` AS `EndRange`,", "`pos_end`.`battery_range_km` AS `EndRange`,");
                }

                File.WriteAllText("view_trip.txt", s);

                DBHelper.ExecuteSQLQuery(s, 300);

                ExceptionlessClient.Default.CreateFeatureUsage("Language_" + language).FirstCarUserID().Submit();
                ExceptionlessClient.Default.CreateFeatureUsage("Power_" + power).FirstCarUserID().Submit();
                ExceptionlessClient.Default.CreateFeatureUsage("Temperature_" + temperature).FirstCarUserID().Submit();
                ExceptionlessClient.Default.CreateFeatureUsage("Length_" + length).FirstCarUserID().Submit();
                ExceptionlessClient.Default.CreateFeatureUsage("Pressure_" + pressure).FirstCarUserID().Submit();
                ExceptionlessClient.Default.CreateFeatureUsage("Range_" + Range).FirstCarUserID().Submit();
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }



        internal static Dictionary<string, string> GetLanguageDictionary(string language)
        {
            Dictionary<string, string> ht = new Dictionary<string, string>();
            string filename = GetLanguageFilepath(language);
            string content = null;

            if (File.Exists(filename))
            {
                try
                {
                    string[] lines = File.ReadAllLines(filename);
                    foreach (string line in lines)
                    {
                        content = line;

                        if (line.Length == 0)
                        {
                            continue;
                        }

                        if (line.StartsWith("#", StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!line.Contains("="))
                        {
                            continue;
                        }

                        int pos = line.IndexOf("=", StringComparison.Ordinal);
                        string key = line.Substring(0, pos).Trim();
                        string value = line.Substring(pos + 1);

                        // Logfile.Log("Key insert: " + key);

                        if (value.StartsWith("\"") && value.EndsWith("\""))
                        {
                            value = value.Substring(1, value.Length - 2);
                        }

                        value = value.Replace("\"_QQ_\"", "\"");

                        if (ht.ContainsKey(key))
                        {
                            Logfile.Log($"INFO: Key '{key}' already in Language Dictionary!");
                            continue;
                        }

                        if (value.Trim().Length > 0)
                        {
                            ht.Add(key, value);
                        }
                        else
                        {
                            ht.Add(key, key + " xxx");
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.Message);
                    Logfile.ExceptionWriter(ex, content);
                }
            }

            return ht;
        }

        private static string GetLanguageFilepath(string language)
        {
            string filename = Path.Combine(FileManager.GetExecutingPath(), "language-" + language + ".txt");
            filename = filename.Replace("\\bin\\Debug", "\\bin");
            filename = filename.Replace("/Debug/net8.0", "");
            return filename;
        }

        public static void UpdateGrafana()
        {
            try
            {
                if (Environment.GetEnvironmentVariable("SKIP_GRAFANA_UPDATE") == "true")
                {
                    Logfile.Log("SKIP_GRAFANA_UPDATE is set to true. Grafana update skipped.");
                    return;
                }

                if (Tools.IsMono() || Tools.IsDocker() || Tools.IsDotnet8())
                {
                    Tools.GrafanaSettings(out string power, out string temperature, out string length, out string pressure, out string language, out string URL_Admin,
                        out string Range, out string URL_Grafana, out string defaultcar, out string defaultcarid);

                    Dictionary<string, string> dictLanguage = GetLanguageDictionary(language);

                    Logfile.Log("Start Grafana update");

                    if (!Tools.IsDocker())
                    {
                        AllowUnsignedPlugins("/etc/grafana/grafana.ini", true);
                    }

                    UpdateGrafanaVersion();

                    // TODO Logfile.Log(" Wh/TR km: " + wh.car.Wh_TR);

                    Tools.ExecMono("rm", "-rf /etc/teslalogger/tmp/*");
                    Tools.ExecMono("rm", "-rf /etc/teslalogger/tmp");

                    Tools.ExecMono("mkdir", "/etc/teslalogger/tmp");
                    Tools.ExecMono("mkdir", "/etc/teslalogger/tmp/Grafana");

                    if (!Directory.Exists("/etc/teslalogger/tmp"))
                        Directory.CreateDirectory("/etc/teslalogger/tmp/Grafana");

                    if (!Directory.Exists("/etc/teslalogger/tmp"))
                        Directory.CreateDirectory("/etc/teslalogger/tmp/Grafana");

                    bool useNewTrackmapPanel = Directory.Exists("/var/lib/grafana/plugins/pR0Ps-grafana-trackmap-panel");

                    var DatasourceUID = "000000001";
                    if (Tools.IsDocker())
                        DatasourceUID = "PC0C98BF192F75B00";

                    UpdateDBViews();

                    List<String> dashboardlinks = new List<String>();

                    // dashboards depend on the installed Grafana version:
                    // Grafana 13 uses the new dashboards, everything else (incl. unknown version) uses the old ones
                    string GrafanaVersion = Tools.GetGrafanaVersion();
                    // Grafana may not be up yet (in Docker the container, on a Raspberry Pi the
                    // server after its post-update restart can take up to ~10 minutes)
                    int retries = 0;
                    while ((GrafanaVersion == "?" || GrafanaVersion == "NRF" || GrafanaVersion == "CF") && retries < 60)
                    {
                        retries++;
                        Logfile.Log($"Grafana not reachable yet - waiting for version ({retries}/60)");
                        Thread.Sleep(10000);
                        GrafanaVersion = Tools.GetGrafanaVersion();
                    }
                    Logfile.Log("Grafana version: " + GrafanaVersion);

                    string grafanaDashboardsDir = "/etc/teslalogger/git/TeslaLogger/Grafana";
                    if (GrafanaVersion.StartsWith("13.", StringComparison.Ordinal)
                        && Directory.Exists("/etc/teslalogger/git/TeslaLogger/GrafanaDashboards13"))
                        grafanaDashboardsDir = "/etc/teslalogger/git/TeslaLogger/GrafanaDashboards13";

                    Logfile.Log("Copy dashboards from: " + grafanaDashboardsDir);

                    Tools.CopyFilesRecursively(new DirectoryInfo(grafanaDashboardsDir), new DirectoryInfo("/etc/teslalogger/tmp/Grafana"));
                    // changes to dashboards
                    foreach (string f in Directory.GetFiles("/etc/teslalogger/tmp/Grafana"))
                    {
                        Logfile.Log("Update: " + f);
                        string s = File.ReadAllText(f);
                        // TODO s = s.Replace("TASKERTOKEN", wh.car.TaskerHash);

                        if (Range == "RR")
                        {
                            if (!(f.EndsWith("Akku Trips.json", StringComparison.Ordinal) || f.EndsWith("Speed Consumption.json", StringComparison.Ordinal)))
                            {
                                s = s.Replace("ideal_battery_range_km", "battery_range_km");
                            }
                        }

                        if (power == "kw")
                        {
                            //Logfile.Log("Convert to kw");

                            if (f.EndsWith("Verbrauch.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("power as 'Leistung [PS]'", "power/1.35962 as 'Leistung [kW]'");
                            }
                            else if (f.EndsWith("Trip.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("max PS", "max kW");
                                s = s.Replace("min PS", "min kW");
                                s = s.Replace("Ø PS", "Ø kW");

                                s = s.Replace(" power_max", "power_max/1.35962 as power_max");
                                s = s.Replace(" power_min", "power_min/1.35962 as power_min");
                                s = s.Replace(" power_avg", "power_avg/1.35962 as power_avg");
                            }
                        }

                        if (temperature == "fahrenheit")
                        {
                            //Logfile.Log("Convert to fahrenheit");

                            if (f.EndsWith("Laden.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("outside_temp as 'Außentemperatur [°C]'", "outside_temp * 9/5 + 32 as 'Außentemperatur [°F]'");
                                s = s.Replace("ModuleTempMin FROM", "Round(ModuleTempMin * 9/5 + 32,0) as ModuleTempMin FROM");
                                s = s.Replace("ModuleTempMax FROM", "Round(ModuleTempMax * 9/5 + 32,0) as ModuleTempMax FROM");
                            }
                            else if (f.EndsWith("Trip.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("Ø °C", "Ø °F");

                                s = s.Replace("outside_temp_avg,", "Round(outside_temp_avg * 9/5 + 32,1) as outside_temp_avg,");
                            }
                            else if (f.EndsWith("Verbrauch.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("outside_temp as 'Außentemperatur [°C]'", "outside_temp * 9/5 + 32 as 'Außentemperatur [°F]'");
                                s = s.Replace("inside_temp as 'Innentemperatur [°C]'", "inside_temp * 9/5 + 32 as 'Innentemperatur [°F]'");
                                s = s.Replace("ModuleTempMin FROM", "Round(ModuleTempMin * 9/5 + 32,0) as ModuleTempMin FROM");
                            }
                            else if (f.EndsWith("Verbrauchsstatstik.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("outside_temp_avg as 'Außentemperatur Monatsmittel [°C]'", "Round(outside_temp_avg * 9/5 + 32,1) as 'Außentemperatur Monatsmittel [°F]'");
                                s = s.Replace("outside_temp_avg as 'Außentemperatur Tagesmittel [°C]'", "Round(outside_temp_avg * 9/5 + 32,1) as 'Außentemperatur Tagesmittel [°F]'");
                            }
                            else if (f.EndsWith("Speed Consumption.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("avg(outside_temp)", "Round(avg(outside_temp) * 9/5 + 32,1)");
                                s = s.Replace("Ø Outside Temp °C", "Ø Outside Temp °F");
                            }
                            else if (f.EndsWith("Status.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("select outside_temp", "select Round(outside_temp * 9/5 + 32, 1)");
                                s = s.Replace("SELECT val as", "select Round(val * 9/5 + 32, 1) as");
                                s = s.Replace("SELECT moduleTempMin as", "select Round(moduleTempMin * 9/5 + 32, 1) as");
                                s = s.Replace("celsius", "fahrenheit");

                                // Cell Temp color thresholds
                                s = s.Replace("\"max\": 60,\n          \"min\": 0", "\"max\": 140,\n          \"min\": 32");
                                s = s.Replace("\"value\": 15", "\"value\": 60");
                                s = s.Replace("\"value\": 40", "\"value\": 105");
                                s = s.Replace("\"value\": 50", "\"value\": 125");

                                // Outside Temp color thresholds
                                s = s.Replace("\"max\": 45,\n          \"min\": 0", "\"max\": 115,\n          \"min\": 32");
                                s = s.Replace("\"value\": 30", "\"value\": 85");
                                s = s.Replace("\"color\": \"green\",\n                \"value\": 10", "\"color\": \"green\",\n                \"value\": 50");
                            }
                            else if (f.EndsWith("Timeline.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("    outside_temp_avg", "    outside_temp_avg * 9/5 + 32 as outside_temp_avg");
                            }
                            else if (f.EndsWith("TPMS.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("avg(outside_temp)", "avg(outside_temp) * 9/5 + 32");
                                s = s.Replace("celsius", "fahrenheit");
                            }
                            else if (f.EndsWith("Trip Monatsstatistik.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("as avg_outside_temp", "* 9/5 + 32 as avg_outside_temp");
                                s = s.Replace("Ø °C", "Ø °F");
                            }
                            else if (f.EndsWith("Speed and Temperature.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("AVG(p.outside_temp/($temperature_step*1.0))", "AVG((p.outside_temp * 9/5 + 32)/($temperature_step*1.0))");
                                s = s.Replace("ROUND(outside_temp_avg/($temperature_step*1.0))", "ROUND((outside_temp_avg * 9/5 + 32)/($temperature_step*1.0))");
                                s = s.Replace("AVG(outside_temp_avg) AS temperature", "AVG(outside_temp_avg * 9/5 + 32) AS temperature");
                                s = s.Replace("celsius", "fahrenheit");

                                s = s.Replace("\"min\": -25", "\"min\": -13");
                                s = s.Replace("\"max\": 35", "\"max\": 95");

                                // color by temperature thresholds -> fahrenheit
                                s = s.Replace("\"color\": \"#3a63fe\",\n                \"value\": -25", "\"color\": \"#3a63fe\",\n                \"value\": -13");
                                s = s.Replace("\"color\": \"#2c77f6\",\n                \"value\": -20", "\"color\": \"#2c77f6\",\n                \"value\": -4");
                                s = s.Replace("\"color\": \"#3b88e9\",\n                \"value\": -15", "\"color\": \"#3b88e9\",\n                \"value\": 5");
                                s = s.Replace("\"color\": \"#5696da\",\n                \"value\": -10", "\"color\": \"#5696da\",\n                \"value\": 14");
                                s = s.Replace("\"color\": \"#76a1c9\",\n                \"value\": -5", "\"color\": \"#76a1c9\",\n                \"value\": 23");
                                s = s.Replace("\"color\": \"#9facb0\",\n                \"value\": 0", "\"color\": \"#9facb0\",\n                \"value\": 32");
                                s = s.Replace("\"color\": \"#c3b584\",\n                \"value\": 5", "\"color\": \"#c3b584\",\n                \"value\": 41");
                                s = s.Replace("\"color\": \"#c09945\",\n                \"value\": 10", "\"color\": \"#c09945\",\n                \"value\": 50");
                                s = s.Replace("\"color\": \"#bd8533\",\n                \"value\": 15", "\"color\": \"#bd8533\",\n                \"value\": 59");
                                s = s.Replace("\"color\": \"#bb7025\",\n                \"value\": 20", "\"color\": \"#bb7025\",\n                \"value\": 68");
                                s = s.Replace("\"color\": \"#b8591b\",\n                \"value\": 25", "\"color\": \"#b8591b\",\n                \"value\": 77");
                                s = s.Replace("\"color\": \"#b53f18\",\n                \"value\": 30", "\"color\": \"#b53f18\",\n                \"value\": 86");
                                s = s.Replace("\"color\": \"#b01919\",\n                \"value\": 35", "\"color\": \"#b01919\",\n                \"value\": 95");
                            }
                        }

                        if (length == "mile")
                        {
                            //Logfile.Log("Convert to mile");

                            if (f.EndsWith("Akku Trips.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("Start km", "Start mi");
                                s = s.Replace("End km", "End mi");

                                s = s.Replace("EndOdometer - StartOdometer AS kmDiff", "(EndOdometer - StartOdometer) / 1.609344 AS 'mi Diff'");
                                s = s.Replace("StartOdometer,", " StartOdometer / 1.609344 as StartOdometer,");
                                s = s.Replace("EndOdometer,", " EndOdometer / 1.609344 as EndOdometer,");
                                s = s.Replace("100 AS MaxRange", "100 / 1.609344 AS MaxRange");
                                s = s.Replace("(EndOdometer - StartOdometer) * 100 AS AVGConsumption", "(EndOdometer - StartOdometer) * 1609.344 AS AVGConsumption");

                                s = s.Replace("\"unit\": \"lengthkm\"", "\"unit\": \"lengthmi\"");
                                s = s.Replace("\"kmDiff\"", "\"mi Diff\"");
                            }
                            else if (f.EndsWith("Degradation.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" as 'Maximalreichweite [km]'", " / 1.609344 as 'Maximalreichweite [mi]'");
                                s = s.Replace(" AS 'Max. Reichweite (Monatsmittel) [km]'", " / 1.609344 AS 'Max. Reichweite (Monatsmittel) [mi]'");
                                s = s.Replace("odometer as 'km Stand [km]'", "odometer / 1.609344 as 'mi Stand [mi]'");
                                s = s.Replace("km Stand [km]", "mi Stand [mi]");

                            }
                            else if (f.EndsWith("Laden.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" as 'Reichweite [km]',", " / 1.609344 as 'Reichweite [mi]',");

                                s = s.Replace("Reichweite [km]", "Reichweite [mi]");
                            }
                            else if (f.EndsWith("Trip.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" speed_max,", "speed_max / 1.609344 as speed_max,");
                                s = s.Replace(" avg_consumption_kWh_100km,", " avg_consumption_kWh_100km * 16.09344 as avg_consumption_kWh_100km,");
                                s = s.Replace(" as avg_kmh", " / 1.609344 as avg_kmh");
                                s = s.Replace(" km_diff,", " km_diff  / 1.609344 as km_diff,");
                                s = s.Replace("StartRange - EndRange as RangeDiff", "(StartRange - EndRange) / 1.609344 as RangeDiff");

                                s = s.Replace("\"max km/h\"", "\"max mph\"");
                                s = s.Replace("\"Ø km/h\"", "\"Ø mph\"");
                                s = s.Replace("\"km\"", "\"mi\"");
                            }
                            else if (f.EndsWith("Vampir Drain.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" TP2.odometer,", " TP2.odometer / 1.609344 as odometer,");
                                s = s.Replace("ideal_battery_range_km ", "ideal_battery_range_km / 1.609344 ");

                                s = s.Replace("\"km Stand\"", "\"mi Stand\"");
                                s = s.Replace("\"TR km Start\"", "\"TR mi Start\"");
                                s = s.Replace("\"TR km Ende\"", "\"TR mi Ende\"");
                                s = s.Replace("\"TR km Verlust\"", "\"TR mi Verlust\"");
                                s = s.Replace("\"TR km Verlust pro Stunde\"", "\"TR mi Verlust pro Stunde\"");
                            }
                            else if (f.EndsWith("Vampir Drain Monatsstatistik.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" as RangeLost", " / 1.609344 as RangeLost");

                                s = s.Replace("TR km Verlust", "TR mi Verlust");
                            }
                            else if (f.EndsWith("Verbrauch.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" speed as 'Geschwindigkeit [km/h]'", " speed / 1.609344 as 'Geschwindigkeit [mph]'");
                                s = s.Replace("battery_range_km as 'Reichweite [km]'", "battery_range_km / 1.609344 as 'Reichweite [mi]'");

                                s = s.Replace("div 10 * 10 as kmh", "/ 1.609344 div 10 * 10 as mph");
                                s = s.Replace("group by speed", "group by speed / 1.609344");
                                s = s.Replace("having kmh >= 0", "having mph >= 0");
                                s = s.Replace("\"colorByField\": \"kmh\"", "\"colorByField\": \"mph\"");
                                s = s.Replace("\"xField\": \"kmh\"", "\"xField\": \"mph\"");
                                s = s.Replace("\"axisLabel\": \"km/h\"", "\"axisLabel\": \"mph\"");

                                s = s.Replace("odometer -", "(odometer -");
                                s = s.Replace(") as km", ")) / 1.609344 as mi");
                            }
                            else if (f.EndsWith("Ladehistorie.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("battery_range_km ", "battery_range_km / 1.609344 ");
                                s = s.Replace("pos.odometer", "pos.odometer / 1.609344 as odometer");
                                s = s.Replace("\"TR km Start\"", "\"TR mi Start\"");
                                s = s.Replace("\"TR km Ende\"", "\"TR mi Ende\"");
                            }
                            else if (f.EndsWith("km Stand.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("odometer as value", "odometer / 1.609344 as value");
                                s = s.Replace("[km]", "[mi]");
                            }
                            else if (f.EndsWith("Verbrauchsstatstik.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("\"alias\": \"km Stand [km]\"", "\"alias\": \"mi Stand [mi]\"");
                                s = s.Replace("odometer as 'km Stand [km]'", "odometer / 1.609344 as 'mi Stand [mi]'");
                                s = s.Replace("AVG(avg_consumption_kWh_100km) as 'Verbrauch Monatsmittel [kWh]'", "AVG(avg_consumption_kWh_100km)* 16.09344 as 'Verbrauch Monatsmittel [Wh/mi]'");
                                s = s.Replace("AVG(avg_consumption_kWh_100km) as 'Verbrauch Tagesmittel [kWh]'", "AVG(avg_consumption_kWh_100km)* 16.09344 as 'Verbrauch Tagesmittel [Wh/mi]'");
                            }
                            else if (f.EndsWith("Jurney.json", StringComparison.Ordinal))
                            {
                                s = s.Replace(" * 100 as Consumption100km", " * 1609.344 as Consumption100km");
                                s = s.Replace(" * 100 as Cost100km", " * 160.9344 as Cost100km");
                                s = s.Replace(" as kmDriven", " / 1.609344 as miDriven");
                                s = s.Replace(" as speed_max", " / 1.609344 as speed_max");
                                s = s.Replace(" as avg_kmh", " / 1.609344 as avg_kmh");
                                s = s.Replace(" AS maxKmDrivenPerCharge", " / 1.609344 AS maxKmDrivenPerCharge");
                                s = s.Replace(" AS MaxCalculatedRangePerCharge", " / 1.609344 AS MaxCalculatedRangePerCharge");
                                s = s.Replace(" as maxTripKm", " / 1.609344 AS maxTripMi");
                                s = s.Replace(" as minTripKm", " / 1.609344 AS minTripMi");
                                s = s.Replace(" as avgTripKm", " / 1.609344 AS avgTripMi");
                                s = s.Replace("SELECT speed div", "SELECT speed / 1.609344 div");
                                s = s.Replace("group by speed", "group by speed / 1.609344");
                                s = s.Replace("\"axisLabel\": \"km/h\"", "\"axisLabel\": \"mph\"");
                                s = s.Replace("\"options\": \"avgTripKm\"", "\"options\": \"avgTripMi\"");
                                s = s.Replace("\"options\": \"minTripKm\"", "\"options\": \"minTripMi\"");
                                s = s.Replace("\"options\": \"kmDriven\"", "\"options\": \"miDriven\"");
                                s = s.Replace("\"value\": \"lengthkm\"", "\"value\": \"lengthmi\"");
                                s = s.Replace("\"value\": \"km/h\"", "\"value\": \"mph\"");
                                s = s.Replace("\"value\": \"Ø km/h\"", "\"value\": \"Ø mph\"");
                                s = s.Replace("\"value\": \"max km/h\"", "\"value\": \"max mph\"");
                                s = s.Replace("\"value\": \"100km\"", "\"value\": \"100mi\"");
                                s = s.Replace("\"value\": \"kWh/100km\"", "\"value\": \"Wh/mi\"");
                            }
                            else if (f.EndsWith("Speed Consumption.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("min(speed)", "min(speed) / 1.609344");
                                s = s.Replace("avg(speed)", "avg(speed) / 1.609344");
                                s = s.Replace("max(speed)", "max(speed) / 1.609344");
                                s = s.Replace("max(odometer) - min(odometer) as km)", "(max(odometer) - min(odometer)) / 1.609344 as km");
                                s = s.Replace("* 100 as Verbrauch", "* 1609.344 as Verbrauch");
                                s = s.Replace("group by odometer", "group by odometer / 1.609344");
                                s = s.Replace("Speed km/h", "Speed mph");
                                s = s.Replace("Consumption kWh", "Consumption Wh/mi");
                                s = s.Replace("Min Distance [km]", "Min Distance [mi]");
                            }
                            else if (f.EndsWith("Status.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("select ideal_battery_range_km", "select ideal_battery_range_km / 1.609344");
                                s = s.Replace("select battery_range_km", "select battery_range_km / 1.609344");
                                s = s.Replace("SELECT odometer", "SELECT odometer / 1.609344 as odometer");
                                s = s.Replace("lengthkm", "lengthmi");
                            }
                            else if (f.EndsWith("Timeline.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("TP1.odometer as odometer", "TP1.odometer / 1.609344 as odometer");
                                s = s.Replace("pos.odometer as odometer", "pos.odometer / 1.609344 as odometer");
                                s = s.Replace("\"km_diff\",", "\"mi_diff\",");
                                s = s.Replace("null as km_diff", "null as mi_diff");
                                s = s.Replace("    km_diff", "    km_diff / 1.609344 as mi_diff");
                                s = s.Replace("TP2.odometer - TP1.odometer as km_diff", "(TP2.odometer - TP1.odometer) / 1.609344 as mi_diff");
                                s = s.Replace("* -1 as RangeDiff", "/ -1.609344 as RangeDiff");
                                s = s.Replace("charging_End.battery_range_km - charging.battery_range_km as RangeDiff", "(charging_End.battery_range_km - charging.battery_range_km) / 1.609344 as RangeDiff");
                            }
                            else if (f.EndsWith("Trip Monatsstatistik.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("Strecke [km]", "Strecke [mi]");
                                s = s.Replace("Ø Verbrauch [kWh]", "Ø Verbrauch [Wh/mi]");
                                s = s.Replace("as sum_km", "/ 1.609344 as sum_km");
                                s = s.Replace("* 100 as avg_consumption_kwh", "* 1609.344 as avg_consumption_kwh");
                            }
                            else if (f.EndsWith("Trip Top Destinations.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("\"Ø km\"", "\"Ø mi\"");
                                s = s.Replace("\"Ø km/h\"", "\"Ø mph\"");
                                s = s.Replace("\"Ø Verbrauch kWh/100km\"", "\"Ø Verbrauch Wh/mi\"");
                                s = s.Replace("AS avg_km_diff", "/ 1.609344 AS avg_km_diff");
                                s = s.Replace("AS avg_kmh", "/ 1.609344 AS avg_kmh");
                                s = s.Replace("AS avg_consumption_kWh_100km", "* 16.09344 AS avg_consumption_kWh_100km");
                            }
                            else if (f.EndsWith("Speed and Temperature.json", StringComparison.Ordinal))
                            {
                                // speed bins -> mph (CASE ratio converted completely, the >= 75 threshold stays km/h)
                                s = s.Replace("CASE WHEN p.speed >= 75 THEN (p.power/1.35962)*(ROUND(p.speed/($speed_step*1.0))*$speed_step/p.speed) ELSE p.power/1.35962 END AS power",
                                    "CASE WHEN p.speed >= 75 THEN (p.power/1.35962)*(ROUND((p.speed / 1.609344)/($speed_step*1.0))*$speed_step/(p.speed / 1.609344)) ELSE p.power/1.35962 END AS power");
                                s = s.Replace("ROUND(p.speed/($speed_step*1.0))*$speed_step AS speed", "ROUND((p.speed / 1.609344)/($speed_step*1.0))*$speed_step AS speed");

                                s = s.Replace("km_diff BETWEEN 1 AND 10", "km_diff / 1.609344 BETWEEN 1 AND 10");
                                s = s.Replace("km_diff > 20", "km_diff / 1.609344 > 20");
                                s = s.Replace("AVG(avg_consumption_kWh_100km) AS", "AVG(avg_consumption_kWh_100km) * 1.609344 AS");
                                s = s.Replace("avg_consumption_kWh_100km AS consumption", "avg_consumption_kWh_100km * 1.609344 AS consumption");
                                s = s.Replace("avg_consumption_kWh_100km < 100", "avg_consumption_kWh_100km < 160");

                                s = s.Replace("velocitykmh", "velocitymph");
                                s = s.Replace("lengthkm", "lengthmi");
                                s = s.Replace("\"kWh/100 km\"", "\"kWh/100 mi\"");
                                s = s.Replace("[kWh/100km]", "[kWh/100mi]");
                                s = s.Replace("Temperatur [km]", "Temperatur [mi]");
                                s = s.Replace("(1-10 km)", "(1-10 mi)");
                                s = s.Replace("(> 20 km)", "(> 20 mi)");
                                s = s.Replace("\"axisSoftMax\": 30", "\"axisSoftMax\": 48");

                                // range color thresholds km -> mi
                                s = s.Replace("\"color\": \"#7a0056\",\n                \"value\": 10", "\"color\": \"#7a0056\",\n                \"value\": 6");
                                s = s.Replace("\"color\": \"#85004a\",\n                \"value\": 140", "\"color\": \"#85004a\",\n                \"value\": 87");
                                s = s.Replace("\"color\": \"#8f003f\",\n                \"value\": 175", "\"color\": \"#8f003f\",\n                \"value\": 109");
                                s = s.Replace("\"color\": \"#990032\",\n                \"value\": 200", "\"color\": \"#990032\",\n                \"value\": 124");
                                s = s.Replace("\"color\": \"#9d0223\",\n                \"value\": 215", "\"color\": \"#9d0223\",\n                \"value\": 134");
                                s = s.Replace("\"color\": \"#9d2312\",\n                \"value\": 230", "\"color\": \"#9d2312\",\n                \"value\": 143");
                                s = s.Replace("\"color\": \"#a13908\",\n                \"value\": 245", "\"color\": \"#a13908\",\n                \"value\": 152");
                                s = s.Replace("\"color\": \"#a34b00\",\n                \"value\": 255", "\"color\": \"#a34b00\",\n                \"value\": 158");
                                s = s.Replace("\"color\": \"#a45c00\",\n                \"value\": 265", "\"color\": \"#a45c00\",\n                \"value\": 165");
                                s = s.Replace("\"color\": \"#a46c00\",\n                \"value\": 280", "\"color\": \"#a46c00\",\n                \"value\": 174");
                                s = s.Replace("\"color\": \"#a27c00\",\n                \"value\": 295", "\"color\": \"#a27c00\",\n                \"value\": 183");
                                s = s.Replace("\"color\": \"#a08b00\",\n                \"value\": 310", "\"color\": \"#a08b00\",\n                \"value\": 193");
                                s = s.Replace("\"color\": \"#9c9a12\",\n                \"value\": 330", "\"color\": \"#9c9a12\",\n                \"value\": 205");
                                s = s.Replace("\"color\": \"#919a10\",\n                \"value\": 350", "\"color\": \"#919a10\",\n                \"value\": 217");
                                s = s.Replace("\"color\": \"#859c12\",\n                \"value\": 370", "\"color\": \"#859c12\",\n                \"value\": 230");
                                s = s.Replace("\"color\": \"#799d15\",\n                \"value\": 400", "\"color\": \"#799d15\",\n                \"value\": 249");
                                s = s.Replace("\"color\": \"#6b9d1a\",\n                \"value\": 430", "\"color\": \"#6b9d1a\",\n                \"value\": 267");
                                s = s.Replace("\"color\": \"#5d9e21\",\n                \"value\": 470", "\"color\": \"#5d9e21\",\n                \"value\": 292");
                                s = s.Replace("\"color\": \"#4d9e28\",\n                \"value\": 510", "\"color\": \"#4d9e28\",\n                \"value\": 317");
                                s = s.Replace("\"color\": \"#399e2f\",\n                \"value\": 1000", "\"color\": \"#399e2f\",\n                \"value\": 621");

                                // consumption color thresholds kWh/100km -> kWh/100mi
                                s = s.Replace("\"color\": \"#399e2f\",\n                \"value\": 5", "\"color\": \"#399e2f\",\n                \"value\": 8");
                                s = s.Replace("\"color\": \"#4d9e28\",\n                \"value\": 11", "\"color\": \"#4d9e28\",\n                \"value\": 18");
                                s = s.Replace("\"color\": \"#5d9e21\",\n                \"value\": 12", "\"color\": \"#5d9e21\",\n                \"value\": 19");
                                s = s.Replace("\"color\": \"#6b9d1a\",\n                \"value\": 13", "\"color\": \"#6b9d1a\",\n                \"value\": 21");
                                s = s.Replace("\"color\": \"#799d15\",\n                \"value\": 14", "\"color\": \"#799d15\",\n                \"value\": 23");
                                s = s.Replace("\"color\": \"#859c12\",\n                \"value\": 15", "\"color\": \"#859c12\",\n                \"value\": 24");
                                s = s.Replace("\"color\": \"#919a10\",\n                \"value\": 16", "\"color\": \"#919a10\",\n                \"value\": 26");
                                s = s.Replace("\"color\": \"#9c9a12\",\n                \"value\": 17", "\"color\": \"#9c9a12\",\n                \"value\": 27");
                                s = s.Replace("\"color\": \"#a08b00\",\n                \"value\": 18", "\"color\": \"#a08b00\",\n                \"value\": 29");
                                s = s.Replace("\"color\": \"#a27c00\",\n                \"value\": 19", "\"color\": \"#a27c00\",\n                \"value\": 31");
                                s = s.Replace("\"color\": \"#a46c00\",\n                \"value\": 20", "\"color\": \"#a46c00\",\n                \"value\": 32");
                                s = s.Replace("\"color\": \"#a45c00\",\n                \"value\": 21", "\"color\": \"#a45c00\",\n                \"value\": 34");
                                s = s.Replace("\"color\": \"#a34b00\",\n                \"value\": 22", "\"color\": \"#a34b00\",\n                \"value\": 35");
                                s = s.Replace("\"color\": \"#a13908\",\n                \"value\": 23", "\"color\": \"#a13908\",\n                \"value\": 37");
                                s = s.Replace("\"color\": \"#9d2312\",\n                \"value\": 24", "\"color\": \"#9d2312\",\n                \"value\": 39");
                                s = s.Replace("\"color\": \"#9d0223\",\n                \"value\": 26", "\"color\": \"#9d0223\",\n                \"value\": 42");
                                s = s.Replace("\"color\": \"#990032\",\n                \"value\": 28", "\"color\": \"#990032\",\n                \"value\": 45");
                                s = s.Replace("\"color\": \"#8f003f\",\n                \"value\": 32", "\"color\": \"#8f003f\",\n                \"value\": 51");
                                s = s.Replace("\"color\": \"#85004a\",\n                \"value\": 40", "\"color\": \"#85004a\",\n                \"value\": 64");
                                s = s.Replace("\"color\": \"#7a0056\",\n                \"value\": 50", "\"color\": \"#7a0056\",\n                \"value\": 80");
                            }
                        }

                        if (pressure == "psi")
                        {
                            //Logfile.Log("Convert to psi");

                            if (f.EndsWith("Status.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("pressure as text", "pressure * 14.50377378 as text");
                                s = s.Replace("pressurebar", "pressurepsi");
                            }
                            else if (f.EndsWith("TPMS.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("Pressure as", "Pressure * 14.50377378 as");
                                s = s.Replace("\"decimals\": 4", "\"decimals\": 2");
                                s = s.Replace("pressurebar", "pressurepsi");
                            }
                            else if (f.EndsWith("Trip.json", StringComparison.Ordinal))
                            {
                                s = s.Replace("TPMS_FL as", "TPMS_FL * 14.50377378 as");
                                s = s.Replace("TPMS_FR as", "TPMS_FR * 14.50377378 as");
                                s = s.Replace("TPMS_RL 'TPMS RL'", "TPMS_RL * 14.50377378 'TPMS RL'");
                                s = s.Replace("TPMS_RR 'TPMS RR'", "TPMS_RR * 14.50377378 'TPMS RR'");
                            }
                        }

                        if (language != "de")
                        {
                            Logfile.Log("Convert to language: " + language);

                            s = ReplaceAliasTags(s, dictLanguage);
                            s = ReplaceValuesTags(s, dictLanguage);

                            if (f.EndsWith("Akku Trips.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Akku Trips", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "AVG Max Range","AVG Consumption","AVG Trip Days","AVG SOC Diff"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Alle Verbräuche - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Alle Verbräuche - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {"Außentemperatur [°C]", "Außentemperatur [°F]",
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Degradation.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Degradation", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Maximalreichweite [km]", "Maximalreichweite [mi]","mi Stand [mi]","km Stand [km]","Max. Reichweite (Monatsmittel) [km]","Max. Reichweite (Monatsmittel) [mi]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Firmware.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Degradation", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Firmware","Date Installed","Days since previous update","Min Days Between Updates","AVG Days Between Updates","Max Days Between Updates"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Ladehistorie.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Ladehistorie", dictLanguage);
                            }
                            else if (f.EndsWith("Laden.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Laden", dictLanguage);

                                s = ReplaceLanguageTags(s, new string[] {
                                    "SOC [%]", "Leistung [PS]", "Leistung [kW]", "Reichweite [mi]", "Reichweite [km]", "Ladespannung [V]", "Phasen",
                                    "Stromstärke [A]", "Außentemperatur [°C]", "Außentemperatur [°F]",
                                    "Angefordert [A]", "Pilot [A]", "Zelltemperatur [°C]", "Zelltemperatur [°F]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Speed Consumption.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Speed Consumption", dictLanguage);
                            }
                            else if (f.EndsWith("Status.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Status", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Current Status","SOC","Reichweite","Außentemperatur","Zelltemperatur","km Stand","Firmware","Nur verfügbar mit ScanMyTesla","N/A","Asleep","Online","Offline","Waking","Driving","Charging"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Trip.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Trip", dictLanguage);
                            }
                            else if (f.EndsWith("Vampir Drain.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Vampir Drain", dictLanguage);
                            }
                            else if (f.EndsWith("Vampir Drain Monatsstatistik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Vampir Drain Monatsstatistik", dictLanguage);
                            }
                            else if (f.EndsWith("Verbrauch.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Verbrauch", dictLanguage);

                                s = ReplaceNameTag(s, "Laden", dictLanguage);
                                s = ReplaceNameTag(s, "Laden fertig", dictLanguage);
                                s = ReplaceNameTag(s, "Schlafen", dictLanguage);
                                s = ReplaceNameTag(s, "Online", dictLanguage);

                                s = ReplaceLanguageTags(s, new string[] {
                                    "Geschwindigkeit [km/h]", "Geschwindigkeit [mph]", "Leistung [PS]", "Leistung [kW]", "Reichweite [mi]", "Reichweite [km]", "SOC [%]",
                                    "Außentemperatur [°C]", "Außentemperatur [°F]", "Höhe [m]","Innentemperatur [°C]","Innentemperatur [°F]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Verbrauchsstatstik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Verbrauchsstatistik", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "km Stand[km]","mi Stand [mi]","Verbrauch Monatsmittel [kWh]","Verbrauch Monatsmittel [Wh/mi]","Außentemperatur Monatsmittel [°C]",
                                    "Außentemperatur Monatsmittel [°F]","Verbrauch Tagesmittel [kWh]","Verbrauch Tagesmittel [Wh/mi]","Außentemperatur Tagesmittel [°C]",
                                    "Außentemperatur Tagesmittel [°F]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Visited.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Visited", dictLanguage);
                            }
                            else if (f.EndsWith("km Stand.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "km Stand", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "km Stand [km]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Ladestatistik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Ladestatistik", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl", "SOC Ladestatistik", "SOC Entladestatistik", "Geladen", "Ladezeit", "Anz. Ladungen", "AC", "DC", "PV", "Ladehub"
                                }, dictLanguage, true);

                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl", "SOC Entladestatistik"
                                }, dictLanguage, false);
                            }
                            else if (f.EndsWith("SOC Ladestatistik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "SOC Ladestatistik", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl", "SOC Ladestatistik"
                                }, dictLanguage, true);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl"
                                }, dictLanguage, false);

                            }
                            else if (f.EndsWith("SOC Entladestatistik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "SOC Entladestatistik", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl", "SOC Entladestatistik"
                                }, dictLanguage, true);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Anzahl"
                                }, dictLanguage, false);
                            }
                            else if (f.EndsWith("Trip Top Destinations.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Trip Top Ziele", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Trip Top Ziele", "Letzte Fahrt", "Ø Dauer Min", "Ø Verbrauch kWh/100km", "Ø Verbraucht kWh",
                                    "Anzahl Trips", "Anzahl", "Ziel", "Fahrzeug", "Ø Verbrauch Wh/mi"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Zellspannungen 01-20 - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Zellspannungen 01-20 - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Zellspannungen"
                                }, dictLanguage, true);

                                if (dictLanguage.ContainsKey("Zellspannung"))
                                {
                                    for (int x = 1; x < 99; x++)
                                        s = ReplaceLanguageTag(ref s, $"Zellspannung {x} [v]", dictLanguage["Zellspannung"] + " " + x + " [v]");
                                }
                            }
                            else if (f.EndsWith("Zellspannungen 21-40 - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Zellspannungen 21-40 - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Zellspannungen"
                                }, dictLanguage, true);

                                if (dictLanguage.ContainsKey("Zellspannung"))
                                {
                                    for (int x = 1; x < 99; x++)
                                        s = ReplaceLanguageTag(ref s, $"Zellspannung {x} [v]", dictLanguage["Zellspannung"] + " " + x + " [v]");
                                }
                            }
                            else if (f.EndsWith("Zellspannungen 41-60 - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Zellspannungen 41-60 - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Zellspannungen"
                                }, dictLanguage, true);

                                if (dictLanguage.ContainsKey("Zellspannung"))
                                {
                                    for (int x = 1; x < 99; x++)
                                        s = ReplaceLanguageTag(ref s, $"Zellspannung {x} [v]", dictLanguage["Zellspannung"] + " " + x + " [v]");
                                }
                            }
                            else if (f.EndsWith("Zellspannungen 61-80 - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Zellspannungen 61-80 - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Zellspannungen"
                                }, dictLanguage, true);

                                if (dictLanguage.ContainsKey("Zellspannung"))
                                {
                                    for (int x = 1; x < 99; x++)
                                        s = ReplaceLanguageTag(ref s, $"Zellspannung {x} [v]", dictLanguage["Zellspannung"] + " " + x + " [v]");
                                }
                            }
                            else if (f.EndsWith("Zellspannungen 81-99 - ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Zellspannungen 81-99 - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Zellspannungen"
                                }, dictLanguage, true);

                                if (dictLanguage.ContainsKey("Zellspannung"))
                                {
                                    for (int x = 1; x < 99; x++)
                                        s = ReplaceLanguageTag(ref s, $"Zellspannung {x} [v]", dictLanguage["Zellspannung"] + " " + x + " [v]");
                                }
                            }
                            else if (f.EndsWith("Trip Monatsstatistik.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Trip Monatsstatistik", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Jahr/Monat", "Fahrzeit [h]", "Strecke [km]", "Strecke [mi]", "Verbrauch [kWh]", "Ø Verbrauch [kWh]",
                                    "Trip Jahresstatistik", "Ø Verbrauch [Wh/mi]"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Alle Verbräuche -ScanMyTesla.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Alle Verbräuche - ScanMyTesla", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Außentemperatur [°C]","Zelltemperatur [°C]","Alle Verbräuche - ScanMyTesla"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Vehicle Alerts.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Fahrzeug Fehler", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Fehler", "Häufigkeit"
                                }, dictLanguage, true);
                            }
                            else if (f.EndsWith("Speed and Temperature.json", StringComparison.Ordinal))
                            {
                                s = ReplaceTitleTag(s, "Geschwindigkeit und Temperatur", dictLanguage);
                                s = ReplaceLanguageTags(s, new string[] {
                                    "Verbrauchsdaten",
                                    "Rohdaten aller Panels: Verbrauch pro Geschwindigkeits- und Temperaturintervall, geschätzte Reichweite und Anteil der gefahrenen Strecke.",
                                    "Geschwindigkeits- und Temperaturstatistik",
                                    "Verbrauch bei Geschwindigkeit und Temperatur [kWh/100km]",
                                    "Verbrauch bei Geschwindigkeit und Temperatur [kWh/100mi]",
                                    "Reichweite bei Geschwindigkeit und Temperatur [km]",
                                    "Reichweite bei Geschwindigkeit und Temperatur [mi]",
                                    "Reichweite basierend auf der aus den letzten Ladevorgängen geschätzten Batteriekapazität.",
                                    "Anteil der gefahrenen Strecke bei Geschwindigkeit und Temperatur [%]",
                                    "Verbrauch bei Temperatur",
                                    "Reichweite bei Temperatur",
                                    "Statistik zur gefahrenen Strecke",
                                    "Anteil der gefahrenen Strecke bei Temperatur",
                                    "Anteil der gefahrenen Strecke bei Geschwindigkeit",
                                    "Weitere Statistiken",
                                    "Verbrauch von Kurz- und Langstrecken bei Temperatur",
                                    "Kurzstrecke (1-10 km)",
                                    "Kurzstrecke (1-10 mi)",
                                    "Langstrecke (> 20 km)",
                                    "Langstrecke (> 20 mi)",
                                    "Verbrauch und Temperatur nach Datum",
                                    "Die Außentemperatur wird nur von Fahrzeugen mit aktivem Telemetrie-Abo aufgezeichnet. Die kostenlose Telemetrie-Stufe enthält keine Temperaturfelder. Ohne Abo endet die Temperaturlinie bzw. fehlt sie ganz.",
                                    "Temperatur",
                                    "Verwendete Datenpunkte",
                                    "Mindest-Samples",
                                    "Geschwindigkeitsschritt",
                                    "Temperaturschritt",
                                    "Geschw./Temp."
                                }, dictLanguage, true);
                            }
                            else
                            {
                                Logfile.Log("Title of " + f + " not translated!");
                            }
                        }

                        if (URL_Admin.Length > 0)
                        {
                            string temp_URL = URL_Admin;
                            if (!temp_URL.EndsWith("/", StringComparison.Ordinal))
                            {
                                temp_URL += "/";
                            }

                            s = s.Replace("http://raspberry/admin/", temp_URL);
                        }

                        if (useNewTrackmapPanel)
                        {
                            s = s.Replace("grafana-trackmap-panel", "pr0ps-trackmap-panel");
                        }

                        string title, uid, link;
                        GrafanaGetTitleAndLink(s, URL_Grafana, out title, out uid, out link);

                        string carLabel = "Car";
                        dictLanguage.TryGetValue("Car", out carLabel);

                        s = UpdateDefaultCar(s, defaultcar, defaultcarid, carLabel);

                        s = UpdateDatasourceUID(s, DatasourceUID);

                        if (!title.Contains("ScanMyTesla") && !title.Contains("Zelltemperaturen") && !title.Contains("SOC ") && !title.Contains("Chargertype") && !title.Contains("Mothership"))
                            dashboardlinks.Add(title + "|" + link);

                        File.WriteAllText(f, s);
                    }

                    try
                    {
                        dashboardlinks.Sort();

                        StringBuilder sb = new StringBuilder();
                        dashboardlinks.ForEach((s) => sb.Append(s).Append("\r\n"));

                        System.IO.File.WriteAllText("/etc/teslalogger/dashboardlinks.txt", sb.ToString(), Encoding.UTF8);
                    }
                    catch (Exception ex)
                    {
                        ex.ToExceptionless().FirstCarUserID().Submit();
                        Logfile.Log(ex.ToString());
                    }

                    Tools.CopyFilesRecursively(new DirectoryInfo("/etc/teslalogger/tmp/Grafana"), new DirectoryInfo("/var/lib/grafana/dashboards"));

                    // Grafana 13: the copy above only overwrites files, dashboards that were
                    // removed from the repository stay provisioned on existing installations -
                    // delete them here. "Speed Consumption" was replaced by "Speed and Temperature".
                    if (grafanaDashboardsDir.EndsWith("GrafanaDashboards13", StringComparison.Ordinal))
                    {
                        string obsoleteDashboard = "/var/lib/grafana/dashboards/Speed Consumption.json";
                        if (File.Exists(obsoleteDashboard))
                        {
                            File.Delete(obsoleteDashboard);
                            Logfile.Log("deleted obsolete dashboard " + obsoleteDashboard);
                        }
                    }

                    if (!Tools.IsDocker())
                    {
                        Tools.ExecMono("grafana-cli", "admin data-migration encrypt-datasource-passwords");
                    }

                    Tools.RestartGrafanaServer().Wait();

                    CopyLanguageFileToTimelinePanel(language);

                    CopySettingsToTimelinePanel();
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            finally
            {
                Logfile.Log("End Grafana update");
            }
        }

        internal static string UpdateDatasourceUID(string s, string v)
        {
            string pattern = "(\\\"datasource\\\":\\s+{\\s+\\\"type\\\":\\s+\\\"mysql\\\",\\s+\\\"uid\\\":\\s+\\\")(.*?)(\\\")";
            Regex r = new Regex(pattern, RegexOptions.Compiled | RegexOptions.Singleline);
            var m = r.Match(s);
            if (!m.Success)
            {
                // Logfile.Log("datasource not found!!!");
                return s;
            }

            s = r.Replace(s, "${1}" + v + "${3}");

            return s;
        }

        private static void UpdateGrafanaVersion()
        {
            string newversion = "13.2.4";
            string buildid = "38252365904";
            // Raspberry Pi 3 / Pi 4 run 32-bit OS (armhf) -> ARMv7 package
            string arch = "arm-7";

            string GrafanaVersion = Tools.GetGrafanaVersion();

            if (GrafanaVersion == "5.5.0-d3b39f39pre1"
                || GrafanaVersion == "6.3.5"
                || GrafanaVersion == "6.7.3"
                || GrafanaVersion == "7.2.0"
                || GrafanaVersion == "8.3.1"
                || GrafanaVersion == "8.3.2"
                || GrafanaVersion == "8.5.22"
                || GrafanaVersion == "10.0.1"
                || GrafanaVersion == "13.2.3"
                )
            {
                if (!Tools.GetOsRelease().Contains("buster"))
                {
                    Logfile.Log("Grafana update suspended because of old OS:" + Tools.GetOsRelease());
                    ExceptionlessClient.Default.CreateFeatureUsage("Grafana update suspended").FirstCarUserID().Submit();
                    return;
                }

                // Runs synchronously (no fire-and-forget thread): the caller must not run
                // grafana-cli / restart against the SQLite DB while the package is still
                // being installed, otherwise several writers hit grafana.db at once
                // ("database is locked") and a migration can be left half-applied.
                string GrafanaFilename = $"grafana_{newversion}_{buildid}_linux_{arch}.deb";

                Logfile.Log($"upgrade Grafana to {newversion}!");

                // Stop Grafana before touching the package so the old server (holding the
                // SQLite grafana.db) is not running while dpkg installs the new one.
                if (!Tools.IsDocker())
                    StopGrafanaServerForUpdate();

                if (File.Exists(GrafanaFilename))
                    File.Delete(GrafanaFilename);

                // use internal downloader
                string grafanaUrl = $"https://dl.grafana.com/grafana/release/{newversion}/grafana_{newversion}_{buildid}_linux_{arch}.deb";
                string grafanaFile = GrafanaFilename;
                if (!Tools.DownloadToFile(grafanaUrl, grafanaFile, 300, true).Result)
                {
                    // fallback to wget
                    Logfile.Log($"fallback o wget to download {grafanaUrl}");
                    Tools.ExecMono("wget", $"{grafanaUrl}  --show-progress");
                }

                if (File.Exists(GrafanaFilename))
                {
                    Logfile.Log(GrafanaFilename + " Sucessfully Downloaded -  Size:" + new FileInfo(GrafanaFilename).Length);

                    if (GrafanaVersion == "6.7.3") // first Raspberry PI4 install
                        Tools.ExecMono("dpkg", "-r grafana-rpi");

                    Tools.ExecMono("dpkg", $"-i --force-overwrite {GrafanaFilename}");
                }

                Logfile.Log("upgrade Grafana DONE!");

                // dpkg's postinst starts the new server, which runs the DB migrations.
                // Stop it again so grafana-cli below runs on a free (not locked) DB and
                // exactly one start happens at the end of the update.
                if (!Tools.IsDocker())
                    StopGrafanaServerForUpdate();

                Tools.CopyFilesRecursively(new DirectoryInfo("/etc/teslalogger/git/TeslaLogger/GrafanaPlugins"), new DirectoryInfo("/var/lib/grafana/plugins"));
            }
        }

        // Stop the Grafana service and make sure no grafana server process is left, so the
        // SQLite DB is never accessed by more than one process during the update.
        private static void StopGrafanaServerForUpdate()
        {
            Logfile.Log("Stopping Grafana for update");
            Tools.ExecMono("service", "grafana-server stop");

            // Safety net: kill a stray server binary a clean service stop did not reach
            // (e.g. an un-versioned grafana binary started outside the service).
            // -x matches the process name "grafana" only, not "grafana-cli".
            Tools.ExecMono("pkill", "-9 -x grafana");

            // Wait until the server process is really gone (max ~30s) before touching the DB.
            for (int i = 0; i < 30; i++)
            {
                string running = Tools.ExecMono("pgrep", "-x grafana", false);
                if (string.IsNullOrWhiteSpace(running))
                    break;
                Thread.Sleep(1000);
            }

            Logfile.Log("Grafana stopped for update");
        }

        internal static string AllowUnsignedPlugins(string path, bool overwrite)
        {
            try
            {
                Logfile.Log("Start Grafana.ini -> AllowUnsignedPlugins");

                var content = File.ReadAllText(path);
                if (content.Contains("[plugins]"))
                {
                    if (!content.Contains("allow_loading_unsigned_plugins"))
                    {
                        Logfile.Log("Grafana.ini -> AllowUnsignedPlugins with [plugin] section");
                        content = content.Replace("[plugins]", "[plugins]\r\nallow_loading_unsigned_plugins=natel-discrete-panel,pr0ps-trackmap-panel,teslalogger-timeline-panel\r\n");
                        if (overwrite)
                        {
                            File.WriteAllText(path, content);
                            Logfile.Log("Grafana.ini -> AllowUnsignedPlugins - Write File");
                        }
                        return content;
                    }

                    Logfile.Log("Grafana.ini -> AllowUnsignedPlugins - Plugins Section available");
                    return content;
                }

                if (content.Contains("allow_loading_unsigned_plugins"))
                {
                    Logfile.Log("Grafana.ini -> AllowUnsignedPlugins - allow_loading_unsigned_plugins available");
                    return content;
                }

                Logfile.Log("Grafana.ini -> AllowUnsignedPlugins");

                content += "[plugins]\r\nallow_loading_unsigned_plugins=natel-discrete-panel,pr0ps-trackmap-panel,teslalogger-timeline-panel\r\n";

                if (overwrite)
                {
                    File.WriteAllText(path, content);
                    Logfile.Log("Grafana.ini -> AllowUnsignedPlugins - Write File");
                }
                return content;
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return "";
        }

        public const string TimeLinePanelLanguagePath = "/var/lib/grafana/plugins/teslalogger-timeline-panel/dist/language.txt";
        public static void CopyLanguageFileToTimelinePanel(string language)
        {
            try
            {
                string languageFilepath = GetLanguageFilepath(language);
                if (File.Exists(languageFilepath))
                {
                    
                    Logfile.Log("Copy " + languageFilepath + " to " + TimeLinePanelLanguagePath);
                    File.Copy(languageFilepath, TimeLinePanelLanguagePath, true);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        public const string TimeLinePanelSettingsPath = "/var/lib/grafana/plugins/teslalogger-timeline-panel/dist/settings.json";
        public static void CopySettingsToTimelinePanel()
        {
            try
            {
                string settingsFilepath = "/etc/teslalogger/settings.json";
                if (Tools.IsDockerNET8())
                    settingsFilepath = "/etc/teslalogger/data/settings.json";

                if (File.Exists(settingsFilepath))
                {
                    Logfile.Log("Copy " + settingsFilepath + " to " + TimeLinePanelSettingsPath);
                    File.Copy(settingsFilepath, TimeLinePanelSettingsPath, true);
                }
                else
                    Logfile.Log("Copy: " + settingsFilepath + " NOT FOUND!!!");

            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        internal static string UpdateDefaultCar(string s, string name, string id, string carLabel)
        {
            try
            {
                if (name == null || name.Length == 0 || id == null || id.Length == 0)
                    return s;

                JObject j = JObject.Parse(s);

                JToken list = j.SelectToken("templating.list");
                if (!(list is JArray))
                    return s;

                bool changed = false;
                foreach (JToken token in list)
                {
                    if (!(token is JObject variable) || variable["name"]?.Value<string>() != "Car")
                        continue;

                    // variables with an "All" option (e.g. "Trip Top Destinations") keep "All" as default
                    if (variable["includeAll"]?.Value<bool?>() == true)
                        continue;

                    JObject current = variable["current"] as JObject;
                    if (current == null)
                    {
                        current = new JObject();
                        variable["current"] = current;
                    }

                    // keep the existing shape (single value or array, e.g. for multi select variables)
                    if (current["text"] is JArray || current["value"] is JArray)
                    {
                        current["text"] = new JArray(name);
                        current["value"] = new JArray(id);
                    }
                    else
                    {
                        current["text"] = name;
                        current["value"] = id;
                    }

                    if (carLabel != null && carLabel.Length > 0)
                        variable["label"] = carLabel;

                    changed = true;
                }

                if (!changed)
                    return s;

                return j.ToString(Formatting.Indented);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            return s;
        }

        internal static void GrafanaGetTitleAndLink(string json, string URL_Grafana, out string title, out string uid, out string link)
        {
            title = "";
            uid = "";
            link = "";
            try
            {
                dynamic j = JsonConvert.DeserializeObject(json);
                title = j["title"];
                uid = j["uid"];

                if (!URL_Grafana.EndsWith("/", StringComparison.Ordinal))
                {
                    URL_Grafana += "/";
                }

                link = URL_Grafana + "d/" + uid + "/" + title;
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "");
            }
        }

        internal static string ReplaceValuesTags(string content, Dictionary<string, string> dictLanguage)
        {
            try
            {
                Regex regexAlias = new Regex("\\\"displayName\\\",\\s*\\\"value\\\":.*?\\\"(.+)\\\"");

                MatchCollection matches = regexAlias.Matches(content);

                foreach (Match match in matches)
                {
                    content = ReplaceValueTag(content, match.Groups[1].Value, dictLanguage);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return content;
        }

        private static string ReplaceAliasTags(string content, Dictionary<string, string> dictLanguage)
        {
            try
            {
                Regex regexAlias = new Regex("\\\"alias\\\":.*?\\\"(.+)\\\"");

                MatchCollection matches = regexAlias.Matches(content);

                foreach (Match match in matches)
                {
                    content = ReplaceAliasTag(content, match.Groups[1].Value, dictLanguage);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return content;
        }

        private static string ReplaceAliasTag(string content, string v, Dictionary<string, string> dictLanguage)
        {
            if (!dictLanguage.ContainsKey(v))
            {
                Logfile.Log("Key '" + v + "' not Found in Translationfile! (Alias)");
                return content;
            }

            Regex regexAlias = new Regex("\\\"alias\\\":.*?\\\"" + v + "\\\"");
            string replace = "\"alias\": \"" + dictLanguage[v] + "\"";

            return regexAlias.Replace(content, replace);
        }

        private static string ReplaceValueTag(string content, string v, Dictionary<string, string> dictLanguage)
        {
            if (!dictLanguage.ContainsKey(v))
            {
                Logfile.Log("Key '" + v + "' not Found in Translationfile! (value)");
                return content;
            }

            Regex regexAlias = new Regex("\\\"value\\\":.*?\\\"" + v + "\\\"");
            string replace = "\"value\": \"" + dictLanguage[v] + "\"";

            return regexAlias.Replace(content, replace);
        }

        private static string ReplaceNameTag(string content, string v, Dictionary<string, string> dictLanguage)
        {
            if (!dictLanguage.ContainsKey(v))
            {
                Logfile.Log("Key '" + v + "' not Found in Translationfile! (name)");
                return content;
            }

            Regex regexAlias = new Regex("\\\"name\\\":.*?\\\"" + v + "\\\"");
            string replace = "\"name\": \"" + dictLanguage[v] + "\"";

            return regexAlias.Replace(content, replace);
        }

        internal static string ReplaceTitleTag(string content, string v, Dictionary<string, string> dictLanguage)
        {
            if (!dictLanguage.ContainsKey(v))
            {
                Logfile.Log("Key '" + v + "' not Found in Translationfile! (title)");
                return content;
            }

            Regex regexAlias = new Regex("\\\"title\\\":.*?\\\"" + v + "\\\"");
            string replace = "\"title\": \"" + dictLanguage[v] + "\"";

            return regexAlias.Replace(content, replace);
        }

        internal static string ReplaceLanguageTags(string content, string[] v, Dictionary<string, string> dictLanguage, bool quoted)
        {
            foreach (string l in v)
            {
                content = ReplaceLanguageTag(content, l, dictLanguage, quoted);
            }

            return content;
        }

        private static string ReplaceLanguageTag(string content, string v, Dictionary<string, string> dictLanguage, bool quoted)
        {
            if (!dictLanguage.ContainsKey(v))
            {
                Logfile.Log("Key '" + v + "' not Found in Translationfile!");
                return content;
            }

            if (quoted)
            {
                return ReplaceLanguageTag(ref content, v, dictLanguage[v]);
            }
            else
            {
                return content.Replace(v, dictLanguage[v]);
            }
        }

        private static string ReplaceLanguageTag(ref string content, string oldtext, string newtext)
        {
            content = content.Replace("'" + oldtext + "'", "'" + newtext + "'");
            return content.Replace("\"" + oldtext + "\"", "\"" + newtext + "\"");
        }

        public static void Chmod(string filename, int chmod, bool logging = true)
        {
            try
            {
                if (!Tools.RunOnLinux())
                {
                    return;
                }

                if (logging)
                {
                    Logfile.Log("chmod " + chmod + " " + filename);
                }

                using (System.Diagnostics.Process proc = new System.Diagnostics.Process
                {
                    EnableRaisingEvents = false
                })
                {
                    proc.StartInfo.FileName = "chmod";
                    proc.StartInfo.Arguments = chmod + " " + filename;
                    proc.Start();
                    proc.WaitForExit();
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("chmod " + filename + " " + ex.Message);
            }
        }

        public static void CheckForNewVersion()
        {
            lastTeslaLoggerVersionCheckObj.Wait();
            try
            {
                try
                {
                    for (int x = 0; x < Car.Allcars.Count; x++)
                    {
                        Car c = Car.Allcars[x];
                        if (c.GetCurrentState() == Car.TeslaState.Charge || c.GetCurrentState() == Car.TeslaState.Drive)
                            return;
                    }

                    TimeSpan ts = DateTime.UtcNow - lastTeslaLoggerVersionCheck;
                    if (ts.TotalMinutes > 240)
                    {
                        lastTeslaLoggerVersionCheck = DateTime.UtcNow;

                        string currentVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString();
                        Logfile.Log($"Checking TeslaLogger online update (current version: {currentVersion}) ...");

                        string online_version = WebHelper.GetOnlineTeslaloggerVersion();
                        if (string.IsNullOrEmpty(online_version))
                        {
                            // recheck in 10 Minutes
                            Logfile.Log("Empty Version String - recheck in 10 minutes");
                            lastTeslaLoggerVersionCheck = lastTeslaLoggerVersionCheck.AddMinutes(10);
                            return;
                        }

                        Tools.UpdateType updateType = Tools.GetOnlineUpdateSettings();

                        if (UpdateNeeded(currentVersion, online_version, updateType))
                        {
                            // if update doesn't work, it will retry tomorrow
                            lastTeslaLoggerVersionCheck = DateTime.UtcNow.AddDays(1);

                            Logfile.Log("---------------------------------------------");
                            Logfile.Log(" *** New Version Detected *** ");
                            Logfile.Log("Current Version: " + currentVersion);
                            Logfile.Log("Online Version: " + online_version);
                            Logfile.Log("Start update!");

                            string cmd_updated = "/etc/teslalogger/cmd_updated.txt";

                            if (File.Exists(cmd_updated))
                            {
                                File.Delete(cmd_updated);
                            }

                            if (Tools.IsDocker())
                            {
                                Logfile.Log("  Docker detected!");
                                File.WriteAllText("/tmp/teslalogger-cmd-restart.txt", "update");
                            }
                            else
                            {
                                Logfile.Log("Rebooting");

                                foreach (Car car in Car.Allcars)
                                {
                                    car.CurrentJSON.ToKVS();
                                }

                                Tools.ExecMono("reboot", "");
                            }
                        }
                        else
                        {
                            Logfile.Log($"TeslaLogger is up to date (current version: {currentVersion}, latest version online: {online_version}, update policy: {updateType})");
                        }

                        return;
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log(ex.ToString());
                }
            }
            finally
            {
                lastTeslaLoggerVersionCheckObj.Release();
            }
        }

        public static bool UpdateNeeded(string currentVersion, string online_version, Tools.UpdateType updateType)
        {
            /*
            if (updateType == Tools.UpdateType.none) // None isn't supported anymore, because Tesla may force me to do an update
            {
                return false;
            }*/

            if (updateType == Tools.UpdateType.stable || updateType == Tools.UpdateType.all || updateType == Tools.UpdateType.none)
            {
                Version cv = new Version(currentVersion);
                Version ov = new Version(online_version);

                if (cv.CompareTo(ov) < 0)
                {
                    if (updateType == Tools.UpdateType.all)
                    {
                        return true;
                    }

                    if (ov.Build == 0 && ov.Revision == 0)
                    {
                        return true;
                    }
                }

                return false;
            }

            return false;
        }
    }
}
