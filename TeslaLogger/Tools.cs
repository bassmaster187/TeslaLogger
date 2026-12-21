using Exceptionless;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Caching;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TeslaLogger
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1303:Literale nicht als lokalisierte Parameter übergeben", Justification = "<Pending>")]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Keine allgemeinen Ausnahmetypen abfangen", Justification = "<Pending>")]
    public static class Tools
    {

        public static readonly System.Globalization.CultureInfo ciEnUS = new System.Globalization.CultureInfo("en-US");
        public static readonly System.Globalization.CultureInfo ciDeDE = new System.Globalization.CultureInfo("de-DE");
        private static int _startSleepingHour = -1;
        private static int _startSleepingMinutes = -1;
        private static string _power = "hp";
        private static string _temperature = "celsius";
        private static string _length = "km";
        private static string _pressure = "bar";
        private static string _language = "de";
        private static string _URL_Admin = "";
        private static string _URL_Grafana = "http://raspberry:3000/";
        private static string _Range = "IR";
        private static string _defaultcar = "";
        private static string _defaultcarid = "";
        internal static DateTime lastGrafanaSettings = DateTime.UtcNow.AddDays(-1);
        internal static DateTime lastSleepingHourMinutsUpdated = DateTime.UtcNow.AddDays(-1);
        internal static bool? _StreamingPos; // defaults to null;

        internal static bool UseNearbySuCService()
        {
            return Tools.IsShareData();
        }

        private static string _OSVersion = string.Empty;

        public enum UpdateType { all, stable, none };

        internal static ConcurrentQueue<Tuple<DateTime, string>> debugBuffer = new ConcurrentQueue<Tuple<DateTime, string>>();
        internal static bool dotnet8;

        public static void SetThreadEnUS()
        {
            Thread.CurrentThread.CurrentCulture = ciEnUS;
        }

        public static long ToUnixTime(DateTime dateTime)
        {
            return (long)(dateTime - new DateTime(1970, 1, 1)).TotalSeconds;
        }

        public static void DebugLog(MySqlCommand cmd, string prefix = "", [CallerFilePath] string callerFilePath = null, [CallerLineNumber] int callerLineNumber = 0, [CallerMemberName] string callerMemberName = null)
        {
            try
            {
                string msg = "SQL" + Environment.NewLine + ExpandSQLCommand(cmd).Trim();
                DebugLog($"{callerMemberName}: " + msg, null, prefix, callerFilePath, callerLineNumber);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                DebugLog("Exception in SQL DEBUG", ex, prefix);
            }
        }

        public static void DebugLog(MySqlDataReader dr, [CallerFilePath] string callerFilePath = null, [CallerLineNumber] int callerLineNumber = 0, [CallerMemberName] string callerMemberName = null)
        {
            if (dr != null)
            {
                string msg = "RAWSQL:";
                for (int column = 0; column < dr.FieldCount; column++)
                {
                    msg += (column == 0 ? "" : "|") + dr.GetName(column) + "<" + dr.GetValue(column) + ">";
                }
                DebugLog($"{callerMemberName}: " + msg, null, "", callerFilePath, callerLineNumber);
            }
        }

        public static void DebugLog(DataTable dt, [CallerFilePath] string callerFilePath = null, [CallerLineNumber] int callerLineNumber = 0, [CallerMemberName] string callerMemberName = null)
        {
            string msg = callerMemberName + Environment.NewLine;
            if (dt != null)
            {
                // https://stackoverflow.com/questions/15547959/print-contents-of-a-datatable
                Dictionary<string, int> colWidths = new Dictionary<string, int>();

                foreach (DataColumn col in dt.Columns)
                {
                    msg += col.ColumnName;
                    var maxLabelSize = dt.Rows.OfType<DataRow>()
                            .Select(m => (m.Field<object>(col.ColumnName)?.ToString() ?? "").Length)
                            .OrderByDescending(m => m).FirstOrDefault();

                    colWidths.Add(col.ColumnName, maxLabelSize);
                    for (int i = 0; i < maxLabelSize - col.ColumnName.Length + 10; i++)
                    {
                        msg += " ";
                    }
                }

                msg += Environment.NewLine;

                foreach (DataRow dataRow in dt.Rows)
                {
                    for (int j = 0; j < dataRow.ItemArray.Length; j++)
                    {
                        string value = string.IsNullOrEmpty(dataRow.ItemArray[j].ToString()) ? "<NULL>" : dataRow.ItemArray[j].ToString();
                        msg += value;
                        for (int i = 0; i < colWidths[dt.Columns[j].ColumnName] - value.Length + 10; i++)
                        {
                            msg += " ";
                        }
                    }
                    msg += Environment.NewLine;
                }
            }
            DebugLog(msg, null, "", callerFilePath, callerLineNumber);
        }

        internal static string ExpandSQLCommand(MySqlCommand cmd)
        {
            string msg = string.Empty;
            if (cmd != null && cmd.Parameters != null)
            {
                msg = cmd.CommandText;
                foreach (MySqlParameter p in cmd.Parameters)
                {
                    string pValue = "";
                    switch (p.DbType)
                    {
                        case DbType.AnsiString:
                        case DbType.AnsiStringFixedLength:
                        case DbType.Date:
                        case DbType.DateTime:
                        case DbType.DateTime2:
                        case DbType.Guid:
                        case DbType.String:
                        case DbType.StringFixedLength:
                        case DbType.Time:
                            if (p.Value != null)
                            {
                                pValue = $"'{p.Value.ToString().Replace("'", "\\'")}'";
                            }
                            else
                            {
                                pValue = "'NULL'";
                            }
                            break;
                        case DbType.Decimal:
                        case DbType.Double:
                        case DbType.Int16:
                        case DbType.Int32:
                        case DbType.Int64:
                        case DbType.UInt16:
                        case DbType.UInt32:
                        case DbType.UInt64:
                        case DbType.VarNumeric:
                        case DbType.Object:
                        case DbType.SByte:
                        case DbType.Single:
                        case DbType.Binary:
                        case DbType.Boolean:
                        case DbType.Byte:
                        case DbType.Currency:
                        case DbType.DateTimeOffset:
                        case DbType.Xml:
                        default:
                            if (p.Value != null)
                            {
                                pValue = p.Value.ToString();
                            }
                            else
                            {
                                pValue = "NULL";
                            }
                            break;
                    }
                    msg = msg.Replace(p.ParameterName, pValue);
                }
            }
            return msg;
        }

        public static void StartOVMS()
        {
            string OVMSClientPath = "/etc/teslalogger/OVMS/OVMS.dll";

            try
            {
                if (!System.IO.File.Exists(OVMSClientPath))
                {
                    Logfile.Log("OVMS.exe not found!");
                    return;
                }

                using (System.Diagnostics.Process proc = new System.Diagnostics.Process
                {
                    EnableRaisingEvents = false
                })
                {
                    proc.StartInfo.UseShellExecute = false;
                    proc.StartInfo.RedirectStandardOutput = true;
                    proc.StartInfo.FileName = "dotnet";
                    proc.StartInfo.Arguments = OVMSClientPath + " nodate";

                    proc.Start();

                    while (!proc.StandardOutput.EndOfStream)
                    {
                        string line = proc.StandardOutput.ReadLine();
                        Logfile.Log(line);
                    }

                    proc.WaitForExit();
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            finally
            {
                Logfile.Log("OVMS terminated");
            }
        }

        public static void DebugLog(string text, Exception ex = null, string prefix = "", [CallerFilePath] string callerFilePath = null, [CallerLineNumber] int callerLineNumber = 0)
        {
            string temp = "DEBUG : " + prefix + text + " (" + Path.GetFileName(callerFilePath) + ":" + callerLineNumber + ")";
            AddToBuffer(temp);
            if (Program.VERBOSE)
            {
                Logfile.Log(temp);
            }
            if (ex != null)
            {
                string exmsg = $"DEBUG : Exception {ex.GetType()} {ex}";
                AddToBuffer(exmsg);
                if (Program.VERBOSE)
                {
                    Logfile.Log(exmsg);
                }
            }
        }

        private static void AddToBuffer(string msg)
        {
            DateTime dt = DateTime.Now;
            try
            {
                debugBuffer.Enqueue(new Tuple<DateTime, string>(DateTime.Now, msg));
                while (debugBuffer.Count > 1000)
                {
                    _ = debugBuffer.TryDequeue(out _);
                }
            }
            // ignore failed inserts
            catch (Exception) { }
        }

        // source: https://stackoverflow.com/questions/6994852
        private static void TraceException(Exception e)
        {
            try
            {
                MethodBase site = e.TargetSite;//Get the methodname from the exception.
                string methodName = site == null ? "" : site.Name;//avoid null ref if it's null.
                methodName = ExtractBracketed(methodName);

                StackTrace stkTrace = new System.Diagnostics.StackTrace(e, true);
                for (int i = 0; i < 3; i++)
                {
                    //In most cases GetFrame(0) will contain valid information, but not always. That's why a small loop is needed. 
                    var frame = stkTrace.GetFrame(i);
                    int lineNum = frame.GetFileLineNumber();//get the line and column numbers
                    int colNum = frame.GetFileColumnNumber();
                    string className = ExtractBracketed(frame.GetMethod().ReflectedType.FullName);
                    Logfile.Log(ThreadAndDateInfo + "Exception: " + className + "." + methodName + ", Ln " + lineNum + " Col " + colNum + ": " + e.Message);
                    if (lineNum + colNum > 0)
                        break; //exit the for loop if you have valid info. If not, try going up one frame...
                }

            }
            catch (Exception ee)
            {
                ee.ToExceptionless().FirstCarUserID().Submit();
                //Avoid any situation that the Trace is what crashes you application. While trace can log to a file. Console normally not output to the same place.
                Logfile.Log("Tracing exception in TraceException(Exception e)" + ee.Message);
            }
        }

        private static string ExtractBracketed(string str)
        {
            string s;
            if (str.IndexOf('<') > -1) //using the Regex when the string does not contain <brackets> returns an empty string.
                s = Regex.Match(str, @"\<([^>]*)\>").Groups[1].Value;
            else
                s = str;
            if (s.Length == 0)
                return "'Emtpy'"; //for log visibility we want to know if something it's empty.
            else
                return s;

        }

        private static string ThreadAndDateInfo
        {
            //returns thread number and precise date and time.
            get { return "[" + Thread.CurrentThread.ManagedThreadId + " - " + DateTime.Now.ToString("dd/MM HH:mm:ss.ffffff", Tools.ciEnUS) + "] "; }
        }

        public static string GetMonoRuntimeVersion()
        {
            Type type = Type.GetType("Mono.Runtime");
            if (type != null)
            {
                MethodInfo displayName = type.GetMethod("GetDisplayName", BindingFlags.NonPublic | BindingFlags.Static);
                if (displayName != null)
                {
                    return displayName.Invoke(null, null).ToString();
                }
            }

            return "NULL";
        }

        public static string GetOsRelease()
        {
            try
            {
                string path = @"/etc/os-release";
                if (File.Exists(path))
                {
                    var l = File.ReadAllLines(path);
                    foreach (var line in l)
                    {
                        if (line.Contains("PRETTY_NAME"))
                        {
                            var a = line.Split('=');
                            return a[1].Replace("\"", "");
                        }
                    }
                }
                else
                {
                    return "-";
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }

            return "";
        }

        public static bool IsMono()
        {
            return GetMonoRuntimeVersion() != "NULL";
        }

        public static void CopyFilesRecursively(DirectoryInfo source, DirectoryInfo target, string excludeFile = null, bool writeToLogfile = true)
        {
            if (source != null && target != null)
            {
                try
                {
                    foreach (DirectoryInfo dir in source.GetDirectories())
                    {
                        CopyFilesRecursively(dir, target.CreateSubdirectory(dir.Name));
                    }

                    foreach (FileInfo file in source.GetFiles())
                    {
                        if (excludeFile != null && file.Name == excludeFile)
                        {
                            Logfile.Log($"CopyFilesRecursively: skip {excludeFile}");
                        }
                        else
                        {
                            string p = Path.Combine(target.FullName, file.Name);
                            if (writeToLogfile)
                                Logfile.Log("Copy '" + file.FullName + "' to '" + p + "'");

                            File.Copy(file.FullName, p, true);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ex.ToExceptionless().FirstCarUserID().Submit();
                    Logfile.Log("CopyFilesRecursively Exception: " + ex.ToString());
                }
            }
            else
            {
                Logfile.Log($"CopyFilesRecursively: source or target is null - source:{source} target:{target}");
            }
        }

        /// <summary>
        /// Mercedes VINs use the German WMIs (WDD/WDB classic, W1x/W2x/W4x/W9x modern,
        /// WME smart). BMW (WBA/WBY), VW (WV) and Audi (WAU/WUA) are excluded on purpose.
        /// No decoding is attempted - the model name comes from the mbapi2020 master data.
        /// </summary>
        internal static bool IsMercedesVin(string vin)
        {
            if (string.IsNullOrEmpty(vin) || vin.Length < 3)
                return false;

            if (vin.StartsWith("WDD", StringComparison.Ordinal)
                || vin.StartsWith("WDB", StringComparison.Ordinal)
                || vin.StartsWith("WME", StringComparison.Ordinal))
                return true;

            // Modern Mercedes WMIs: W1xx / W2xx / W4xx / W9xx (e.g. W1V = EQV, W1KE = GLC)
            if (vin[0] == 'W' && (vin[1] == '1' || vin[1] == '2' || vin[1] == '4' || vin[1] == '9'))
                return true;

            return false;
        }

        internal static object VINDecoder(string vin, out int year, out string carType, out bool AWD, out bool MIC, out string battery, out string motor, out bool MIG)
        {
            if (vin == null || vin == "")
            {
                year = 0;
                carType = "";
                AWD = false;
                MIC = false;
                battery = "";
                motor = "";
                MIG = false;
                return "?";
            }

            if (vin.StartsWith("50E") || vin.StartsWith("7UU"))
            {
                year = 0;
                carType = "";
                AWD = false;
                MIC = false;
                battery = "";
                motor = "";
                MIG = false;
                return LucidVINDecoder(vin, out year, out carType, out AWD, out MIC, out battery, out motor);
            }

            if (IsMercedesVin(vin))
            {
                year = 0;
                carType = "Mercedes";
                AWD = false;
                MIC = false;
                battery = "";
                motor = "";
                MIG = false;
                return carType;
            }


            year = 0;
            carType = "";
            AWD = false;
            MIC = false;
            MIG = false;
            battery = "";
            motor = "";

            try
            {
                // source https://github.com/mseminatore/TeslaJS/blob/master/teslajs.js
                int dateCode = (int)vin[9];
                year = 2010 + dateCode - (int)'A';
                carType = "n/a";
                battery = "n/a";
                motor = "n/a";
                if (dateCode > 73) // skip I
                {
                    year--;
                } 
                if (dateCode > 79) // skip O
                {
                    year--;
                }
                if (dateCode > 81) // skip Q
                {
                    year--;
                }
                switch (vin[3])
                {
                    case 'S':
                        carType = "Model S";
                        break;
                    case '3':
                        carType = "Model 3";
                        break;
                    case 'X':
                        carType = "Model X";
                        break;
                    case 'Y':
                        carType = "Model Y";
                        break;
                    case 'R':
                        carType = "Roadster";
                        break;
                }
                // Check for AWD config 2, 4 or B
                if (
                        vin[7] == '2' || // Dual Motor (standard) (Designated for Model S & Model X)
                        vin[7] == '4' || // Dual Motor (performance) (Designated for Model S & Model X)
                        vin[7] == '5' || // Dual Motor Models S und Model X 2021 Refresh
                        vin[7] == '6' || // Triple Motor Models S und Model X 2021 Plaid
                        vin[7] == 'B' || // Dual motor - standard Model 3
                        vin[7] == 'C' || // Dual motor - performance Model 3
                        vin[7] == 'E' || // Dual motor - Model Y
                        vin[7] == 'F' || // Dual motor Performance - Model Y
                        vin[7] == 'K' || // Dual motor Standard "Hairpin Windings"
                        vin[7] == 'L' || // Dual motor Performance "Hairpin Windings"
                        vin[7] == 'T'    // Dual motor Performance "Highland"
                    )
                {
                    AWD = true;
                }
                // check made in China
                if (vin.StartsWith("LRW", StringComparison.Ordinal))
                {
                    MIC = true;
                }
                else if (vin.StartsWith("XP7"))
                {
                    MIG = true;
                }

                // battery type, source https://teslawissen.ch/tesla-vin-nummer-des-fahrzeugs-dekodieren/
                switch (vin[6])
                {
                    case 'E':
                        if (MIC)
                            battery = "NMC";
                        else
                            if (vin[7] == 'S') battery = "LFP"; //Y SR MIG BYD
                        break;
                    case 'F':
                        battery = "LFP";
                        break;
                    case 'H':
                        battery = "hcNMC";
                        break;
                    case 'S':
                        battery = "stdNMC";
                        break;
                    case 'V':
                        battery = "uhcNMC";
                        break;
                }
                // motor, source https://teslawissen.ch/tesla-vin-nummer-des-fahrzeugs-dekodieren/
                switch (vin[7])
                {
                    case '1':
                        motor = "single";
                        break;
                    case '2':
                        motor = "dual";
                        break;
                    case '3':
                        motor = "single performance";
                        break;
                    case '4':
                        motor = "dual performance";
                        break;
                    case '5':
                        motor = "dual 2021 refresh";
                        break;
                    case '6':
                        motor = "triple 2021 plaid";
                        break;
                    case 'A':
                        motor = "3 single";
                        break;
                    case 'B':
                        motor = "3 dual";
                        break;
                    case 'C':
                        motor = "3 dual performance";
                        break;
                    case 'D':
                        motor = "Y single";
                        break;
                    case 'E':
                        motor = "Y dual";
                        break;
                    case 'K':
                    case 'L':
                        motor = "3/Y dual";
                        break;
                    case 'F':
                        motor = "Y dual performance";
                        break;
                    case 'J':
                    case 'S':
                        motor = "3/Y single";
                        break;
                    case 'T':
                        motor = "3 dual performance highland";
                        break;
                }

                return $"{carType} {year} AWD:{AWD} MIC:{MIC} battery:{battery} motor:{motor} MIG:{MIG}";
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return "?";
        }

        private static object LucidVINDecoder(string vin, out int year, out string carType, out bool aWD, out bool mIC, out string battery, out string motor)
        {
            aWD = true;
            mIC = false;

            carType = vin[3] == 'A' ? "Lucid Air" : "Lucid Gravity";
            switch (vin[5])
            {
                case 'P':
                    carType += " Pure";
                    break;
                case 'D':
                    carType += " Dream";
                    break;
                case 'G':
                    carType += " Grand Touring";
                    break;
                case 'T':
                    carType += " Touring";
                    break;
                case 'S':
                    carType += " Sapphire";
                    break;
                default:
                    carType += " ???";
                    break;

            }

            switch (vin[9])
            {
                case 'P':
                    year = 2022;
                    break;
                case 'Q':
                    year = 2023;
                    break;
                case 'R':
                    year = 2024;
                    break;
                case 'S':
                    year = 2025;
                    break;
                case 'T':
                    year = 2026;
                    break;
                default:
                    // unknown year
                    year = 0;
                    break;

            }

            battery = "NMC";
            motor = "";

            switch (vin[6])
            {
                case 'A':
                    motor = "Dual Motor 828kw";
                    break;
                case 'B':
                    motor = "Dual Motor 597kw";
                    break;
                case 'C':
                    motor = "Dual Motor 695kw";
                    break;
                case 'D':
                    motor = "Dual Motor 783kw";
                    break;
                case 'E':
                    motor = "?";
                    break;
                case 'F':
                    motor = "Dual Motor ???kw";
                    break;
                default:
                    motor = "?";    
                    break;
            }

            string market = "";

            switch (vin[11])
            {
                case '0':
                    market = "USA";
                    break;
                case '3':
                    market = "Canada";
                    break;
                case '1':
                    market = "Europe";
                    break;
                default:
                    market = "?";
                    break;
            }

            return carType + " / " + year +  " motor: " + motor + " market: " + market;
        }

        public static void CopyFile(string srcFile, string directory)
        {
            try
            {
                Logfile.Log("Copy '" + srcFile + "' to '" + directory + "'");
                File.Copy(srcFile, directory, true);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("CopyFile Exception: " + ex.ToString());
            }
        }

        public static string DataTableToJSONWithJavaScriptSerializer(DataTable table)
        {
            List<Dictionary<string, object>> parentRow = new List<Dictionary<string, object>>();
            Dictionary<string, object> childRow;
            if (table != null)
            {
                foreach (DataRow row in table.Rows)
                {
                    childRow = new Dictionary<string, object>();
                    foreach (DataColumn col in table.Columns)
                    {
                        childRow.Add(col.ColumnName, row[col]);
                    }
                    parentRow.Add(childRow);
                }
            }
            return JsonConvert.SerializeObject(parentRow);
        }

        internal static void EndSleeping(out int stopSleepingHour, out int stopSleepingMinute)
        {
            stopSleepingHour = -1;
            stopSleepingMinute = -1;
            string json = "";

            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    return;
                }

                json = File.ReadAllText(filePath);

                dynamic j = JsonConvert.DeserializeObject(json);

                if (j.ContainsKey("SleepTimeSpanEnable"))
                {
                    bool SleepTimeSpanEnable = j["SleepTimeSpanEnable"];

                    if (SleepTimeSpanEnable)
                    {
                        string start = j["SleepTimeSpanEnd"];
                        string[] s = start.Split(':');

                        _ = int.TryParse(s[0], out stopSleepingHour);
                        _ = int.TryParse(s[1], out stopSleepingMinute);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().AddObject(json, "JSON").Submit();
                Logfile.Log(ex.ToString());
            }
        }

        internal static int GetHttpPort()
        {
            int httpport = 5000; // default
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return httpport;
                }
                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, "HTTPPort"))
                {
                    int.TryParse(j["HTTPPort"].ToString(), out httpport);

                    if (httpport == 0)
                    {
                        httpport = 5000;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            return httpport;
        }

        internal static bool CombineChargingStates()
        {
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return false;
                }
                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, "CombineChargingStates"))
                {
                    if (bool.TryParse(j["CombineChargingStates"].ToString(), out bool combineChargingStates))
                    {
                        return combineChargingStates;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            return true;
        }

        internal static bool UseOpenTopoData()
        {
            return true; // Use by default

            /*
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return false;
                }
                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, "UseOpenTopoData"))
                {
                    if(bool.TryParse(j["UseOpenTopoData"], out bool useOpenTopoData)) {
                        return useOpenTopoData;
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }
            return false;
            */
        }

        internal static bool StreamingPos()
        {
            try
            {
                if (_StreamingPos != null)
                    return (bool)_StreamingPos;

                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return false;
                }
                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, "StreamingPos"))
                {
                    if (bool.TryParse(j["StreamingPos"].ToString(), out bool streamingPos))
                    {
                        Logfile.Log("StreamingPos: " + streamingPos);
                        _StreamingPos = streamingPos;
                        return streamingPos;
                    }
                }

                Logfile.Log("StreamingPos not found in settings.json");
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            _StreamingPos = false;
            return false;
        }

        internal static void StartSleeping(out int startSleepingHour, out int startSleepingMinutes)
        {
            TimeSpan ts = DateTime.UtcNow - lastSleepingHourMinutsUpdated;
            if (ts.TotalMinutes < 5)
            {
                startSleepingHour = _startSleepingHour;
                startSleepingMinutes = _startSleepingMinutes;
                return;
            }

            startSleepingHour = -1;
            startSleepingMinutes = -1;

            string json = "";
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    lastSleepingHourMinutsUpdated = DateTime.UtcNow;
                    return;
                }

                json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);

                if (IsPropertyExist(j, "SleepTimeSpanEnable") && IsPropertyExist(j, "SleepTimeSpanStart"))
                {
                    if (bool.Parse(j["SleepTimeSpanEnable"].ToString()))
                    {
                        string start = j["SleepTimeSpanStart"];
                        string[] s = start.Split(':');

                        if (s.Length >= 2)
                        {
                            _ = int.TryParse(s[0], out startSleepingHour);
                            _ = int.TryParse(s[1], out startSleepingMinutes);
                        }
                    }
                }

                _startSleepingHour = startSleepingHour;
                _startSleepingMinutes = startSleepingMinutes;

                lastSleepingHourMinutsUpdated = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().AddObject(json, "JSON").Submit();
                Logfile.Log(ex.ToString());
            }
        }

        // timeout in seconds
        // https://docs.microsoft.com/de-de/dotnet/api/system.diagnostics.process.exitcode?view=netcore-3.1
        public static string ExecMono(string cmd, string param, bool logging = true, bool stderr2stdout = false, int timeout = 0)
        {
            Logfile.Log("Exec_mono: " + cmd + " " + param);

            StringBuilder sb = new StringBuilder();

            bool bTimeout = false;

            try
            {
                if (!Tools.RunOnLinux())
                {
                    return "";
                }

                using (Process proc = new Process())
                {
                    proc.EnableRaisingEvents = false;
                    proc.StartInfo.UseShellExecute = false;
                    proc.StartInfo.RedirectStandardOutput = true;
                    proc.StartInfo.RedirectStandardError = true;
                    proc.StartInfo.FileName = cmd;
                    proc.StartInfo.Arguments = param;

                    proc.Start();

                    do
                    {
                        if (!proc.HasExited)
                        {
                            proc.Refresh();

                            if (timeout > 0 && (DateTime.Now - proc.StartTime).TotalSeconds > timeout)
                            {
                                proc.Kill();
                                bTimeout = true;
                            }
                        }
                    }
                    while (!proc.WaitForExit(100));

                    string line = proc.StandardOutput.ReadToEnd().Replace('\r', '\n');

                    if (logging && line.Length > 0)
                    {
                        Logfile.Log(" " + line);
                    }

                    sb.AppendLine(line);
                    line = proc.StandardError.ReadToEnd().Replace('\r', '\n');

                    if (logging && line.Length > 0)
                    {
                        if (stderr2stdout)
                        {
                            Logfile.Log(" " + line);
                        }
                        else
                        {
                            Logfile.Log("Error: " + line);
                        }
                    }

                    sb.AppendLine(line);
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log("Exception " + cmd + " " + ex.Message);
                return "Exception";
            }
            return bTimeout ? "Timeout! " + sb.ToString() : sb.ToString();
        }

        internal static string ObfuscateVIN(string input)
        {
            if (input == null)
                return null;

            string obfuscated = string.Empty;
            for (int i = 0; i < input.Length; i++)
            {
                if (i >= 11) // Obfuscate Serial Number of VIN
                {
                    obfuscated += "X";
                }
                else
                {
                    obfuscated += input[i];
                }
            }
            return obfuscated;
        }

        internal static bool UseScanMyTesla()
        {
            try
            {
                if (ApplicationSettings.Default.UseScanMyTesla)
                {
                    return true;
                }

                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    return false;
                }

                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);

                if (IsPropertyExist(j, "ScanMyTesla"))
                {
                    return bool.Parse(j["ScanMyTesla"].ToString());
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return false;
        }

        internal static UpdateType GetOnlineUpdateSettings()
        {
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    return UpdateType.all;
                }

                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);

                if (IsPropertyExist(j, "update"))
                {
                    if (j["update"] == "stable")
                    {
                        return UpdateType.stable;
                    }
                    else if (j["update"] == "none")
                    {
                        return UpdateType.stable;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return UpdateType.all;
        }

        internal static void GrafanaSettings(out string power, out string temperature, out string length, out string pressure, out string language, out string URL_Admin, out string Range, out string URL_Grafana, out string defaultcar, out string defaultcarid)
        {
            TimeSpan ts = DateTime.UtcNow - lastGrafanaSettings;
            if (ts.TotalMinutes < 10)
            {
                power = _power;
                temperature = _temperature;
                length = _length;
                pressure = _pressure;
                language = _language;
                URL_Admin = _URL_Admin;
                Range = _Range;
                URL_Grafana = _URL_Grafana;
                defaultcar = _defaultcar;
                defaultcarid = _defaultcarid;
                return;
            }

            power = "hp";
            temperature = "celsius";
            length = "km";
            pressure = "bar";
            language = "de";
            URL_Admin = Environment.GetEnvironmentVariable("TESLALOGGER_URL_ADMIN") ?? "";
            Range = "IR";
            string environmentGrafanaUrl = Environment.GetEnvironmentVariable("TESLALOGGER_URL_GRAFANA");
            bool isHomeAssistant = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SUPERVISOR_TOKEN"));
            URL_Grafana = !string.IsNullOrWhiteSpace(environmentGrafanaUrl)
                ? environmentGrafanaUrl
                : (isHomeAssistant ? "" : "http://raspberry:3000/");
            defaultcar = "";
            defaultcarid = "";

            string json = null;

            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    lastGrafanaSettings = DateTime.UtcNow;
                    return;
                }

                json = File.ReadAllText(filePath);

                dynamic j = JsonConvert.DeserializeObject(json);

                if (IsPropertyExist(j, "Power"))
                {
                    power = j["Power"];
                }

                if (IsPropertyExist(j, "Temperature"))
                {
                    temperature = j["Temperature"];
                }

                if (IsPropertyExist(j, "Length"))
                {
                    length = j["Length"];
                }

                if (IsPropertyExist(j, "Pressure"))
                {
                    pressure = j["Pressure"];
                }

                if (IsPropertyExist(j, "Language"))
                {
                    language = j["Language"];
                }

                if (IsPropertyExist(j, "URL_Admin"))
                {
                    if (j["URL_Admin"].ToString().Length > 0)
                    {
                        URL_Admin = j["URL_Admin"];
                    }
                }

                if (IsPropertyExist(j, "Range"))
                {
                    if (j["Range"]?.ToString()?.Length > 0)
                    {
                        Range = j["Range"];
                    }
                }

                if (IsPropertyExist(j, "URL_Grafana"))
                {
                    if (j["URL_Grafana"]?.ToString()?.Length > 0)
                    {
                        URL_Grafana = j["URL_Grafana"];
                    }
                }

                if (IsPropertyExist(j, "defaultcar"))
                {
                    if (j["defaultcar"]?.ToString()?.Length > 0)
                    {
                        defaultcar = j["defaultcar"];
                    }
                }

                if (IsPropertyExist(j, "defaultcarid"))
                {
                    if (j["defaultcarid"]?.ToString()?.Length > 0)
                    {
                        defaultcarid = j["defaultcarid"];
                    }
                }

                // Home Assistant supplies browser-reachable relative ingress
                // paths through the Supervisor. They take precedence over
                // saved settings only when the add-on provides them.
                string environmentAdminUrl = Environment.GetEnvironmentVariable("TESLALOGGER_URL_ADMIN");
                if (!string.IsNullOrWhiteSpace(environmentAdminUrl))
                {
                    URL_Admin = environmentAdminUrl;
                }

                if (!string.IsNullOrWhiteSpace(environmentGrafanaUrl))
                {
                    URL_Grafana = environmentGrafanaUrl;
                }
                else if (isHomeAssistant && (URL_Grafana == "http://raspberry:3000/" || URL_Grafana == "http://localhost:3000/"))
                {
                    // Do not emit host/container-only defaults as browser links
                    // when the Supervisor could not provide Grafana Ingress.
                    URL_Grafana = "";
                }

                _power = power;
                _temperature = temperature;
                _length = length;
                _pressure = pressure;
                _language = language;
                _URL_Admin = URL_Admin;
                _Range = Range;
                _URL_Grafana = URL_Grafana;
                _defaultcar = defaultcar;
                _defaultcarid = defaultcarid;

                lastGrafanaSettings = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().AddObject(json, "JSON").AddObject(Tools.ConvertString2Base64(json), "JSON-Base64").Submit();
                Logfile.Log(ex.ToString());
            }
        }

        public static string ConvertString2Base64(string content)
        {
            string base64 = "";
            try
            {
                if (content != null)
                {
                    var t = System.Text.UTF8Encoding.UTF8.GetBytes(content);
                    base64 = Convert.ToBase64String(t);
                }
            }
            catch (Exception)
            { }

            return base64;
        }

        public static bool IsPropertyExist(object settings, string name)
        {
            if (settings == null)
                return false;

            if (settings is Newtonsoft.Json.Linq.JObject)
            {
                return ((Newtonsoft.Json.Linq.JObject)settings).ContainsKey(name);
            }

            if (!(settings is IDictionary<string, object>))
                return false;

            return settings is IDictionary<string, object> dictionary && dictionary.ContainsKey(name);
        }

        public static string GetGrafanaVersion()
        {
            try
            {
                string filename = "/usr/share/grafana/VERSION";

                if (File.Exists(filename))
                {
                    return File.ReadAllText(filename).Trim();
                }

                // no VERSION file (Docker or tarball install): fall back to the HTTP API.
                // short timeout: a still starting Grafana may accept the connection but not answer.
                string host = Tools.IsDocker() ? "grafana:3000" : "localhost:3000";
                using (HttpClient httpClient = new HttpClient())
                {
                    httpClient.Timeout = TimeSpan.FromSeconds(10);
                    string temp = httpClient.GetStringAsync($"http://{host}/api/health").GetAwaiter().GetResult();
                    dynamic j = JsonConvert.DeserializeObject(temp);
                    return j["version"];
                }

            }
            catch (Exception ex)
            {
                if (ex is HttpRequestException hre)
                {
                    if (hre.InnerException is SocketException se)
                    {
                        if (se.SocketErrorCode == SocketError.HostNotFound)
                        {
                            return "NRF";
                        }
                        else if (se.SocketErrorCode == SocketError.ConnectionRefused)
                        {
                            return "CF";
                        }
                    }
                }

                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "GetGrafanaVersion");
            }

            return "?";
        }

        public static bool IsDocker()
        {
            try
            {
                string filename = "/tmp/teslalogger-DOCKER";

                if (File.Exists(filename))
                {
                    return true;
                }

            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "IsDocker");
            }

            return false;
        }

        public static bool IsUnitTest()
        {
            try
            {
                foreach(var ass in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if(ass.FullName.StartsWith("NUnit.framework", StringComparison.CurrentCultureIgnoreCase) ||
                       ass.FullName.StartsWith("Microsoft.VisualStudio.QualityTools.UnitTestFramework", StringComparison.InvariantCultureIgnoreCase) ||
                       ass.FullName.StartsWith("Microsoft.VisualStudio.TestPlatform.MSTest.TestAdapter", StringComparison.InvariantCultureIgnoreCase)||
                       ass.FullName.StartsWith("Microsoft.TestPlatform", StringComparison.InvariantCultureIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "IsUnitTest");
            }
            return false;
        }

        public static bool RunOnLinux()
        {
            return Environment.OSVersion.Platform == PlatformID.Unix;
        }

        public static bool IsDotnet8()
        {
            return Environment.Version?.ToString()?.StartsWith("8.0") == true;
        }

        public static bool IsRaspberry_NET8()
        {
            if (!Tools.IsDocker() && !Tools.IsDockerNET8() && Tools.IsDotnet8() && RunOnLinux())
                return true;
            
            return false;
        }

        public static bool IsDockerNET8()
        {
            try
            {
                string filename = "/tmp/teslalogger-dockernet8";

                if (File.Exists(filename))
                {
                    return true;
                }

            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "IsDockerNET8");
            }

            return false;
        }

        public static bool IsShareData()
        {
            try
            {
                if (IsDocker())
                {
                    return File.Exists("/tmp/sharedata.txt");
                }

                string filepath = Path.Combine("/etc/teslalogger", "sharedata.txt");
                if (File.Exists(filepath))
                {
                    return true;
                }

                filepath = Path.Combine(FileManager.GetExecutingPath(), "sharedata.txt");
                if (File.Exists(filepath))
                {
                    return true;
                }

                filepath = Path.Combine(FileManager.GetExecutingPath(), "sharedata.txt.txt");
                if (File.Exists(filepath))
                {
                    return true;
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.ExceptionWriter(ex, "IsShareData");
            }

            return false;

        }

        internal static string GetOsVersion()
        {
            if (!string.IsNullOrEmpty(_OSVersion))
            {
                return _OSVersion;
            }

            string ret = "";
            try
            {
                ret = Environment.OSVersion.ToString();

                string modelPath = "/proc/device-tree/model";

                if (File.Exists(modelPath))
                {
                    string model = File.ReadAllText(modelPath);

                    if (model.Contains("Raspberry Pi "))
                    {
                        model += " /";
                        model = model.Replace("Raspberry Pi ", "RPI");
                        model = model.Replace("Model", "");
                        model = model.Replace("Rev", "");
                        model = model.Replace("Plus", "+");
                        model = model.Replace("  ", " ");

                        model = model.Replace("RPI3 B +", "RPI3B+");
                        model = model.Replace("RPI4 B", "RPI4B");

                        ret = ret.Replace("Unix", model);
                    }
                }
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            ret = ret.Replace("\0", ""); // remove null bytes

            _OSVersion = ret;
            return ret;
        }


        public static double CalculateBearing(double lat1, double lon1, double lat2, double lon2, bool reverse)
        {
            double dLon = ToRadians(lon2 - lon1);
            double lat1Rad = ToRadians(lat1);
            double lat2Rad = ToRadians(lat2);

            double y = Math.Sin(dLon) * Math.Cos(lat2Rad);
            double x = Math.Cos(lat1Rad) * Math.Sin(lat2Rad) - Math.Sin(lat1Rad) * Math.Cos(lat2Rad) * Math.Cos(dLon);

            double bearing = Math.Atan2(y, x);
            bearing = ToDegrees(bearing);

            if(reverse)
            {
                bearing += 180;
            }

            bearing = (bearing + 360) % 360; // Normalize to 0-360

            return bearing;
        }

        private static double ToRadians(double degrees)
        {
            return degrees * (Math.PI / 180);
        }

        private static double ToDegrees(double radians)
        {
            return radians * (180 / Math.PI);
        }

        // source: https://www.limilabs.com/blog/json-net-formatter
        // StringWalker, IndentWriter, JsonFormatter
        // license: You can do whatever you want with it. (lesnikowski@limilabs.com)

        private class StringWalker
        {
            private readonly string _s;

            public int Index { get; private set; }
            public bool IsEscaped { get; private set; }
            public char CurrentChar { get; private set; }

            public StringWalker(string s)
            {
                _s = s;
                Index = -1;
            }

            public bool MoveNext()
            {
                if (Index == _s.Length - 1)
                {
                    return false;
                }

                IsEscaped = IsEscaped == false && CurrentChar == '\\';
                Index++;
                CurrentChar = _s[Index];
                return true;
            }
        };

        private class IndentWriter
        {
            private readonly StringBuilder _result = new StringBuilder();
            private int _indentLevel;

            public void Indent()
            {
                _indentLevel++;
            }

            public void UnIndent()
            {
                if (_indentLevel > 0)
                {
                    _indentLevel--;
                }
            }

            public void WriteLine(string line)
            {
                _result.AppendLine(CreateIndent() + line);
            }

            private string CreateIndent()
            {
                StringBuilder indent = new StringBuilder();
                for (int i = 0; i < _indentLevel; i++)
                {
                    indent.Append("    ");
                }

                return indent.ToString();
            }

            public override string ToString()
            {
                return _result.ToString();
            }
        };

        internal class JsonFormatter
        {
            private readonly StringWalker _walker;
            private readonly IndentWriter _writer = new IndentWriter();
            private readonly StringBuilder _currentLine = new StringBuilder();
            private bool _quoted;

            public JsonFormatter(string json)
            {
                _walker = new StringWalker(json);
                ResetLine();
            }

            public void ResetLine()
            {
                _currentLine.Length = 0;
            }

            public string Format()
            {
                while (MoveNextChar())
                {
                    if (_quoted == false && IsOpenBracket())
                    {
                        WriteCurrentLine();
                        AddCharToLine();
                        WriteCurrentLine();
                        _writer.Indent();
                    }
                    else if (_quoted == false && IsCloseBracket())
                    {
                        WriteCurrentLine();
                        _writer.UnIndent();
                        AddCharToLine();
                    }
                    else if (_quoted == false && IsColon())
                    {
                        AddCharToLine();
                        WriteCurrentLine();
                    }
                    else
                    {
                        AddCharToLine();
                    }
                }
                WriteCurrentLine();
                return _writer.ToString();
            }

            private bool MoveNextChar()
            {
                bool success = _walker.MoveNext();
                if (IsApostrophe())
                {
                    _quoted = !_quoted;
                }
                return success;
            }

            public bool IsApostrophe()
            {
                return _walker.CurrentChar == '"' && _walker.IsEscaped == false;
            }

            public bool IsOpenBracket()
            {
                return _walker.CurrentChar == '{'
                    || _walker.CurrentChar == '[';
            }

            public bool IsCloseBracket()
            {
                return _walker.CurrentChar == '}'
                    || _walker.CurrentChar == ']';
            }

            public bool IsColon()
            {
                return _walker.CurrentChar == ',';
            }

            private void AddCharToLine()
            {
                _currentLine.Append(_walker.CurrentChar);
            }

            private void WriteCurrentLine()
            {
                string line = _currentLine.ToString().Trim();
                if (line.Length > 0)
                {
                    _writer.WriteLine(line);
                }
                ResetLine();
            }
        }

        [MethodImpl(MethodImplOptions.Synchronized)]
        public static void Housekeeping()
        {
            try
            {
                // df and du before cleanup
                LogDiskUsage();
                // log DB usage
                LogDBUsage();
                // cleanup Exceptions
                CleanupExceptionsDir();
                // cleanup database
                CleanupDatabaseTableMothership();
                // cleanup backup folder
                CleanupBackupFolder();

                CreateBackupForDocker();

                CleanupLogfile();

                // run housekeeping regularly:
                // - after 24h
                // - but only if car is asleep, otherwise wait another hour
                CreateMemoryCacheItem(24);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
        }

        private static void CleanupLogfile()
        {
            try
            {
                var nohup = FileManager.GetLogfilePath();

                // check if nohup.out is bigger than 10MB
                if (new FileInfo(nohup).Length > 10000000)
                {
                    // check or create logs dir
                    var LogDir = Path.Combine(Logfile.GetExecutingPath(), "logs");
                    if (!Directory.Exists(LogDir))
                    {
                        Directory.CreateDirectory(Path.Combine(Logfile.GetExecutingPath(), "logs"));
                    }
                    var targetFile = Path.Combine(Path.Combine(Logfile.GetExecutingPath(), "logs"), $"nohup-{DateTime.UtcNow:yyyyMMddHHmmssfff}");
                    // copy to logs dir with timestamp
                    ExecMono("/bin/cp", nohup + " " + targetFile);
                    // gzip copied file
                    ExecMono("/bin/gzip", targetFile);
                    // empty nohup.out
                    File.WriteAllText(nohup, "");
                    // cleanup old logfile backups
                    // old means older than 90 days
                    DirectoryInfo di = new DirectoryInfo(LogDir);
                    FileInfo[] files = di.GetFiles();
                    if (files.Length > 0)
                    {
                        IOrderedEnumerable<FileInfo> ds = di.GetFiles().OrderBy(p => p.LastWriteTime);
                        foreach (FileInfo fi in ds)
                        {
                            if ((DateTime.Now - fi.LastWriteTime).TotalDays > 90)
                            {
                                Logfile.Log("CleanupLogfile: delete " + fi.FullName + " (" + fi.Length + " bytes)");
                                fi.Delete();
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

        private static void CreateBackupForDocker()
        {
            if (!IsDocker())
                return;

            var ts = DateTime.Now - Program.uptime;
            if (ts.TotalHours < 24)
                return;

            Logfile.Log("Start backup for Docker");
            Tools.ExecMono("/bin/bash", "/etc/teslalogger/backup.sh");
        }

        public static void CleanupBackupFolder(long freeDiskSpaceNeededMB = 2048, int keepDays = 14)
        {
            if (Tools.IsDocker())
                return;

            bool filesFoundForDeletion = false;
            int countDeletedFiles = 0;

            if (FreeDiskSpaceMB() > freeDiskSpaceNeededMB)
            {  // enough space available?
                Tools.DebugLog($"CleanupBackupFolder: FreeDiskSpaceMB() {FreeDiskSpaceMB()} > freeDiskSpaceNeeded {freeDiskSpaceNeededMB}");
                return;
            }

            var path = FileManager.GetBackupPath();
            var di = new DirectoryInfo(path);

            if (di.Exists)
            {
                FileInfo[] files = di.GetFiles();
                if (files.Length > 0)
                {
                    IOrderedEnumerable<FileInfo> ds = di.GetFiles().OrderBy(p => p.LastWriteTime);

                    FileInfo dsFileSize = di.GetFiles().OrderBy(p => p.Length).Last<FileInfo>();
                    Tools.DebugLog($"CleanupBackupFolder: largest file {dsFileSize.Name} has {dsFileSize.Length} bytes");

                    // make sure we can store 10 backups
                    freeDiskSpaceNeededMB = Math.Max(freeDiskSpaceNeededMB, (dsFileSize.Length / 1024 / 1024) * 10);

                    foreach (FileInfo fi in ds)
                    {
                        if (FreeDiskSpaceMB() > freeDiskSpaceNeededMB)
                        {  // already deleted enough?
                            Tools.DebugLog($"CleanupBackupFolder: FreeDiskSpaceMB() {FreeDiskSpaceMB()} > freeDiskSpaceNeeded {freeDiskSpaceNeededMB}");
                            return;
                        }

                        if ((DateTime.Now - fi.LastWriteTime).TotalDays >= keepDays)
                        {
                            try
                            {
                                Logfile.Log($"Housekeeping: (rule: file older than {keepDays} days) delete file " + fi.Name);
                                fi.Delete();
                                filesFoundForDeletion = true;
                                countDeletedFiles++;
                            }
                            catch (Exception ex)
                            {
                                ex.ToExceptionless().FirstCarUserID().Submit();
                                Logfile.Log(ex.ToString());
                            }
                        }
                    }

                    // finally make sure that we have at least 1GB free
                    int retries = 0;
                    while (FreeDiskSpaceMB() < 1024 && retries < 32)
                    {
                        retries++;
                        // the loop above may already have deleted every backup file - without a file
                        // left there is nothing to delete and First() would throw "Sequence contains no elements"
                        FileInfo fi = di.GetFiles().OrderBy(p => p.LastWriteTime).FirstOrDefault();
                        if (fi == null)
                            break;
                        try
                        {
                            Logfile.Log("Housekeeping: (rule: at least 1024mb free) delete file " + fi.Name);
                            fi.Delete();
                            filesFoundForDeletion = true;
                            countDeletedFiles++;
                        }
                        catch (Exception ex)
                        {
                            ex.ToExceptionless().FirstCarUserID().Submit();
                            Logfile.Log(ex.ToString());
                        }
                    }
                }
            }
            else
            {
                Logfile.Log("Directory for Backup does not exist: " + path);
            }


            if (filesFoundForDeletion)
            {
                Logfile.Log($"Housekeeping: {countDeletedFiles} file(s) deleted in Backup directory, Free Disk Space now: {FreeDiskSpaceMB()} MB");
            }
        }

        internal static long FreeDiskSpaceMB()
        {
            DirectoryInfo di = new DirectoryInfo(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));

            DriveInfo driveinfo = new DriveInfo(di.Root.FullName);
            long freeMB = driveinfo.AvailableFreeSpace / 1024 / 1024;
            return freeMB;
        }

        private static void LogDBUsage()
        {
            /*
             * https://chartio.com/resources/tutorials/how-to-get-the-size-of-a-table-in-mysql/
             */
            Logfile.Log($"Housekeeping: database usage ({DBHelper.Database})");
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand(
@"SELECT
  TABLE_NAME,
  ROUND(DATA_LENGTH / 1024 / 1024),
  ROUND(INDEX_LENGTH / 1024 / 1024),
  TABLE_ROWS
FROM
  information_schema.TABLES
WHERE
  TABLE_SCHEMA = @dbname
  AND TABLE_TYPE = 'BASE TABLE'", con))
                {
                    cmd.Parameters.AddWithValue("@dbname", DBHelper.Database);
                    try
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        while (dr.Read())
                        {
                            Logfile.Log($"Table: {dr[0],20} data:{dr[1],5} MB index:{dr[2],5} MB rows:{dr[3],10}");
                        }
                    }
                    catch (Exception) { }
                }
            }
        }

        private static void CreateMemoryCacheItem(double hours = 24.0)
        {
            CacheItemPolicy policy = new CacheItemPolicy();
            policy.AbsoluteExpiration = DateTime.Now.AddHours(hours);
            CacheEntryRemovedCallback removeCallback = new CacheEntryRemovedCallback(HousekeepingCallback);
            policy.RemovedCallback = removeCallback;
            _ = MemoryCache.Default.Add(Program.TLMemCacheKey.Housekeeping.ToString(), policy, policy);
        }

        private static void HousekeepingCallback(CacheEntryRemovedArguments arguments)
        {
            bool allCarsAsleep = true;
            foreach (Car car in Car.Allcars)
            {
                // first car to return false will set allCarsAsleep to false and it'll stay false
                allCarsAsleep &= car.TLUpdatePossible();
            }
            if (allCarsAsleep)
            {
                // CacheItem was removed and all cars are asleep, so run housekeeping
                Program.RunHousekeepingInBackground();
            }
            else
            {
                // wait another hour to try again
                Logfile.Log("Housekeeping: at least one car is not asleep, try again in one hour");
                CreateMemoryCacheItem(1);
            }
        }

        private static void CleanupDatabaseTableMothership()
        {
            long mothershipCount = 0;
            long mothershipMaxId = 0;
            long mothershipMinId = 0;
            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                using (MySqlCommand cmd = new MySqlCommand("SELECT COUNT(id), MAX(id), MIN(id) FROM mothership WHERE ts < @tsdate", con))
                {
                    cmd.Parameters.AddWithValue("@tsdate", DateTime.Now.AddDays(-GetMothershipKeepDays()));
                    try
                    {
                        MySqlDataReader dr = SQLTracer.TraceDR(cmd);
                        if (dr.Read())
                        {
                            _ = long.TryParse(dr[0].ToString(), out mothershipCount);
                            _ = long.TryParse(dr[1].ToString(), out mothershipMaxId);
                            _ = long.TryParse(dr[2].ToString(), out mothershipMinId);
                            Logfile.Log($"Housekeeping: database.mothership older than {GetMothershipKeepDays()} days count: {mothershipCount} minID:{mothershipMinId} maxID:{mothershipMaxId}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Logfile.Log(ex.ToString());
                    }
                    con.Close();
                }
            }
            if (mothershipCount >= 1000)
            {
                // split into chunks to keep database load low
                for (long dbupdate = mothershipMinId + 1000; dbupdate <= mothershipMaxId; dbupdate += 1000)
                {
                    using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                    {
                        Logfile.Log($"Housekeeping: delete database.mothership chunk {dbupdate}");
                        con.Open();
                        string SQLcmd = "DELETE FROM mothership where id < @maxid";
                        using (MySqlCommand cmd = new MySqlCommand(SQLcmd, con))
                        {
                            cmd.Parameters.AddWithValue("@maxid", dbupdate);
                            try
                            {
                                _ = SQLTracer.TraceNQ(cmd, out _);
                            }
                            catch (Exception ex)
                            {
                                Logfile.Log(ex.ToString());
                            }
                            con.Close();
                        }
                    }
                    Thread.Sleep(1000);
                }
                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    Logfile.Log($"Housekeeping: OPTIMIZE TABLE mothership");
                    con.Open();
                    string SQLcmd = "OPTIMIZE TABLE mothership";
                    using (MySqlCommand cmd = new MySqlCommand(SQLcmd, con))
                    {
                        try
                        {
                            cmd.CommandTimeout = 60000;
                            _ = SQLTracer.TraceNQ(cmd, out _);
                        }
                        catch (Exception ex)
                        {
                            Logfile.Log(ex.ToString());
                        }
                        con.Close();
                    }
                }
            }
        }

        internal static void CleanupExceptionsDir()
        {
            bool filesFoundForDeletion = false;
            int countDeletedFiles = 0;
            if (Directory.Exists(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) + "/Exception"))
            {
                foreach (string fs in Directory.EnumerateFiles(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) + "/Exception"))
                {
                    if ((DateTime.Now - File.GetLastWriteTime(fs)).TotalDays > 30)
                    {
                        try
                        {
                            //Logfile.Log("Housekeeping: delete file " + fs);
                            File.Delete(fs);
                            filesFoundForDeletion = true;
                            countDeletedFiles++;
                        }
                        catch (Exception ex)
                        {
                            Logfile.Log(ex.ToString());
                        }
                    }
                }
            }
            if (filesFoundForDeletion)
            {
                Logfile.Log($"Housekeeping: {countDeletedFiles} file(s) deleted in Exception directory");
                if (Directory.Exists(System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) + "/Exception"))
                {
                    ExecMono("/usr/bin/du", "-sk " + System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) + "/Exception", true, true);
                }
            }
        }

        internal static void LogDiskUsage()
        {
            _ = ExecMono("/bin/df", "-k", true, true);
            var backupPath = FileManager.GetBackupPath();
            if (Directory.Exists(backupPath))
            {
                _ = ExecMono("/usr/bin/du", "-sk " + backupPath, true, true);
            }
            if (Directory.Exists(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) + "/Exception"))
            {
                _ = ExecMono("/usr/bin/du", "-sk " + Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) + "/Exception", true, true);
            }

            var logfilePath = FileManager.GetLogfilePath();

            if (File.Exists(logfilePath))
            {
                _ = ExecMono("/usr/bin/du", "-sk " + logfilePath, true, true);
            }
        }

        public static string ObfuscateString(string input)
        {
            if (input == null)
                return null;

            string obfuscated = string.Empty;
            for (int i = 0; i < input.Length; i++)
            {
                if (i % 3 == 0 || i % 5 == 0)
                {
                    obfuscated += "X";
                }
                else
                {
                    obfuscated += input[i];
                }
            }
            return obfuscated;
        }

        internal async static Task<bool> DownloadToFile(string url, string path, int timeout = 60, bool overwrite = false)
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri))
            {
                return await DownloadToFile(uri, path, timeout, overwrite).ConfigureAwait(true);
            }
            return false;
        }

        internal async static Task<bool> DownloadToFile(Uri uri, string path, int timeout = 60, bool overwrite = false)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }
            if (File.Exists(path) && !overwrite)
            {
                return false;
            }
            using (HttpClient httpClient = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(timeout)
            })
            {
                try
                {
                    if (File.Exists(path) && overwrite)
                    {
                        File.Decrypt(path);
                    }
                    FileInfo fileInfo = new FileInfo(path);
                    HttpResponseMessage response = await httpClient.GetAsync(uri).ConfigureAwait(false);
                    _ = response.EnsureSuccessStatusCode();
                    using (Stream responseContentStream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        using (FileStream outputFileStream = File.Create(fileInfo.FullName))
                        {
                            responseContentStream.Seek(0, SeekOrigin.Begin);
                            responseContentStream.CopyTo(outputFileStream);
                            outputFileStream.Close();
                        }
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    DebugLog("DownloadToFile exception:", ex);
                    try
                    {
                        // clean up in case of error
                        File.Delete(path);
                    }
                    catch (Exception ex2)
                    {
                        DebugLog("DownloadToFile exception:", ex2);
                    }
                }
            }
            return false;
        }

        internal static int GetMothershipKeepDays()
        {
            int days = 14; // default
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return days;
                }
                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, "MothershipKeepDays"))
                {
                    int.TryParse(j["MothershipKeepDays"].ToString(), out days);

                    if (days == 0)
                    {
                        days = 14; // default
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }
            return days;
        }

        internal static int GetSettingsInt(string name, int Default)
        {
            int value = 0;
            string json = "";
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);
                if (!File.Exists(filePath))
                {
                    Logfile.Log("settings file not found at " + filePath);
                    return Default;
                }
                json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);
                if (IsPropertyExist(j, name))
                {
                    if (int.TryParse(j[name].ToString(), out value))
                        return value;
                }
            }
            catch (Exception ex)
            {
                Logfile.Log("GetSettingsInt:" + name + "\r\n" + ex.ToString());

                ex.ToExceptionless().FirstCarUserID().AddObject(json, "JSON").Submit();
            }
            return Default;
        }

        internal static string GetMapProvider()
        {
            string mapProvider = "OSMMapProvider"; // default
            try
            {
                string filePath = FileManager.GetFilePath(TLFilename.SettingsFilename);

                if (!File.Exists(filePath))
                {
                    return mapProvider;
                }

                string json = File.ReadAllText(filePath);
                dynamic j = JsonConvert.DeserializeObject(json);

                if (IsPropertyExist(j, "MapProvider"))
                {
                    if (j["MapProvider"] == "MapQuest")
                    {
                        return "MapQuest";
                    }
                }
            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }

            return mapProvider;
        }

        internal static void ExternalLog(string text)
        {
            /*

            try
            {
                text = "V:" + Assembly.GetExecutingAssembly().GetName().Version + " - " + text;
                var c = WebHelper.httpclient_teslalogger_de;

                UriBuilder b = new UriBuilder("https://teslalogger.de/log.php");
                b.Port = -1;
                var q = HttpUtility.ParseQueryString(b.Query);
                q["t"] = text;
                b.Query = q.ToString();
                string url = b.ToString();

                HttpResponseMessage result = c.GetAsync(new Uri(url)).Result;
                string resultContent = result.Content.ReadAsStringAsync().Result;

            }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
            }
            */
        }

        public static string ConvertBase64toString(string base64)
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }

        public static string GetNET8Version()
        {
            try
            {
                string ret = null;
                if (IsDockerNET8())
                    ret = Tools.ExecMono("/usr/bin/dotnet", "--info");
                else
                    ret = Tools.ExecMono("/home/cli/dotnet", "--info");

                if (ret?.Contains("Version:") == true)
                {
                    var m = Regex.Match(ret, "Version:\\s+([0-9\\.]+)");
                    if (m.Success)
                        return m.Groups[1].Value;
                }
                }
            catch (Exception ex)
            {
                Logfile.Log(ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();
            }

            return "";
        }

        public static int CalculateSleepSeconds(int RateLimitPerDay, int UsedCommands, DateTime utcnow)
        {
            var remainingCommands = RateLimitPerDay - UsedCommands;

            var min = utcnow.Hour * 60 + utcnow.Minute;
            var minutesperday = 1440;
            var remainminutes = minutesperday - min;
            var remainsecounds = remainminutes * 60;

            var sleepPerCommand = remainsecounds / remainingCommands;

            if (sleepPerCommand < 10)
                sleepPerCommand = 10;

            return (int)sleepPerCommand;
        }

        internal static double MphToKmhRounded(double speed_mph)
        {
            int speed_floor = (int)(speed_mph * 1.609344);
            // handle special speed_floor as Math.Round is off by +1
            if (
                speed_floor == 30
                || speed_floor == 33
                || speed_floor == 83
                || speed_floor == 123
                || speed_floor == 133
                )
            {
                return speed_floor;
            }
            return Math.Round(speed_mph / 0.62137119223733);
        }

        internal static double MlToKm(double miles, int decimals = 3)
        {
            return Math.Round(miles * 1.609344, decimals);
        }

        internal static double KmToMl(double km, int decimals = 3)
        {
            return Math.Round(km / 1.609344, decimals);
        }

        public static async Task RestartGrafanaServer()
        {
            try
            {
                if (!Tools.IsDocker())
                {
                    Tools.ExecMono("service", "grafana-server restart");
                    return;
                }
                else
                {
                    Logfile.Log("Restart Grafana Docker container via linux socket");

                    string socketPath = "/var/run/docker.sock";

                    var handler = new SocketsHttpHandler
                    {
                        ConnectCallback = async (context, cancellationToken) =>
                        {
                            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                            var endpoint = new UnixDomainSocketEndPoint(socketPath);
                            await socket.ConnectAsync(endpoint);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                    };

                    using var client = new HttpClient(handler);
                    var requestUri = "http://localhost/containers/teslalogger-grafana/restart";

                    var request = new HttpRequestMessage(HttpMethod.Post, requestUri);
                    var response = await client.SendAsync(request);

                    Console.WriteLine($"Status: {response.StatusCode}");
                    var content = await response.Content.ReadAsStringAsync();
                    Console.WriteLine($"Body: {content}");
                }
            }
            catch (HttpRequestException hre)
            {
                if (hre.Message.StartsWith("Cannot assign requested address"))
                {
                    Logfile.Log("Error restarting Grafana Docker container: Cannot assign requested address (localhost:80)");
                    Logfile.Log("Error restarting Grafana Docker container: do you have the latest docker-compose.yml file??? Can't access docker socket!");
                }
                else
                {
                    Logfile.Log("Error restarting Grafana Docker container: " + hre.ToString());
                    hre.ToExceptionless().FirstCarUserID().Submit();
                }
            }
            catch (Exception ex)
            {
                Logfile.Log("Error restarting Grafana Docker container: " + ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();
            }
        }

        public static string GetDockerContainerImage(string containerName)
        {
            try
            {
                string socketPath = "/var/run/docker.sock";

                var handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (context, cancellationToken) =>
                    {
                        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        var endpoint = new UnixDomainSocketEndPoint(socketPath);
                        await socket.ConnectAsync(endpoint);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                };

                using var client = new HttpClient(handler);
                var requestUri = $"http://localhost/containers/{containerName}/json";

                var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
                var response = client.SendAsync(request).Result;

                if (response.IsSuccessStatusCode)
                {
                    var content = response.Content.ReadAsStringAsync().Result;
                    var json = JsonConvert.DeserializeObject<dynamic>(content);
                    return json?.Config?.Image?.ToString() ?? json?.Image?.ToString();
                }
            }
            catch (Exception ex)
            {
                Logfile.Log("Error getting Docker container image: " + ex.Message);
            }

            return null;
        }

        static bool? _composeIsLatest;
        static DateTime _composeCheckTime = DateTime.MinValue;

        public const int LATEST_COMPOSE_VERSION = 1;

        public static int? DockerComposeVersion()
        {
            // The version is set in the docker-compose.yml as an environment variable
            // on the teslalogger service. Not present on outdated compose files.
            return int.TryParse(Environment.GetEnvironmentVariable("COMPOSE_VERSION"), out int version) ? version : (int?)null;
        }

        public static bool? DockerComposeIsLatest()
        {
            // true = latest, false = outdated, null = unknown (not in docker)
            // The COMPOSE_VERSION env var is the source of truth: if it's not set,
            // the compose file is outdated.
            if (!Tools.IsDocker())
                return null;

            if (_composeIsLatest != null && (DateTime.UtcNow - _composeCheckTime).TotalMinutes < 10)
                return _composeIsLatest;

            int? composeVersion = DockerComposeVersion();
            if (composeVersion == null)
            {
                _composeIsLatest = false;
                _composeCheckTime = DateTime.UtcNow;
                Logfile.Log("Docker compose check: COMPOSE_VERSION env var not set (outdated)");
            }
            else
            {
                _composeIsLatest = composeVersion == LATEST_COMPOSE_VERSION;
                _composeCheckTime = DateTime.UtcNow;
                Logfile.Log("Docker compose check: version " + composeVersion +
                    (_composeIsLatest.Value ? " (latest)" : " (outdated, expected " + LATEST_COMPOSE_VERSION + ")"));
            }

            return _composeIsLatest;
        }
    }

    public static class EventBuilderExtension
    {
        static String lastFirstCar;

        // identifies this Teslalogger installation: tasker_hash of the first car (cached).
        // used for Exceptionless user identity and for the central update log (update_log.php)
        public static string GetFirstCarUserID()
        {
            return GetFirstCarUserID(out bool _);
        }

        // dbAnswered: the database replied, even if no car is configured yet - this distinguishes
        // "database is still starting" (retry makes sense) from "fresh installation without cars" (retry is pointless)
        public static string GetFirstCarUserID(out bool dbAnswered)
        {
            dbAnswered = false;

            if (lastFirstCar != null)
            {
                dbAnswered = true;
                return lastFirstCar;
            }

            using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
            {
                con.Open();
                dbAnswered = true;
                using (MySqlCommand cmd = new MySqlCommand("SELECT tasker_hash FROM cars where length(tasker_hash) >= 8 limit 1", con))
                {
                    object o = cmd.ExecuteScalar()?.ToString();
                    if (o is String && o.ToString().Length >= 8)
                    {
                        lastFirstCar = o.ToString();
                        return lastFirstCar;
                    }
                }
            }
            return null;
        }

        public static EventBuilder FirstCarUserID(this EventBuilder v)
        {
            try
            {
                string firstCar = GetFirstCarUserID();
                if (firstCar != null)
                    return v.SetUserIdentity(firstCar);
            }
            catch (Exception)
            {
                // Logfile.Log(ex.ToString());
            }

            return v;
        }
    }

    public static class StringCipher
    {
        // This constant is used to determine the keysize of the encryption algorithm in bits.
        // We divide this by 8 within the code below to get the equivalent number of bytes.
        private const int Keysize = 128;

        // This constant determines the number of iterations for the password bytes generation function.
        private const int DerivationIterations = 1000;

        public static string Encrypt(string plainText, string passPhrase)
        {
            // Salt and IV is randomly generated each time, but is preprended to encrypted cipher text
            // so that the same Salt and IV values can be used when decrypting.  
            var saltStringBytes = Generate128BitsOfRandomEntropy();
            var ivStringBytes = Generate128BitsOfRandomEntropy();
            var plainTextBytes = Encoding.UTF8.GetBytes(plainText);
            using (var password = new Rfc2898DeriveBytes(passPhrase, saltStringBytes, DerivationIterations))
            {
                var keyBytes = password.GetBytes(Keysize / 8);
                using (var symmetricKey = new RijndaelManaged())
                {
                    symmetricKey.BlockSize = 128;
                    symmetricKey.Mode = CipherMode.CBC;
                    symmetricKey.Padding = PaddingMode.PKCS7;
                    using (var encryptor = symmetricKey.CreateEncryptor(keyBytes, ivStringBytes))
                    {
                        using (var memoryStream = new MemoryStream())
                        {
                            using (var cryptoStream = new CryptoStream(memoryStream, encryptor, CryptoStreamMode.Write))
                            {
                                cryptoStream.Write(plainTextBytes, 0, plainTextBytes.Length);
                                cryptoStream.FlushFinalBlock();
                                // Create the final bytes as a concatenation of the random salt bytes, the random iv bytes and the cipher bytes.
                                var cipherTextBytes = saltStringBytes;
                                cipherTextBytes = cipherTextBytes.Concat(ivStringBytes).ToArray();
                                cipherTextBytes = cipherTextBytes.Concat(memoryStream.ToArray()).ToArray();
                                memoryStream.Close();
                                cryptoStream.Close();
                                return Convert.ToBase64String(cipherTextBytes);
                            }
                        }
                    }
                }
            }
        }

        public static string Decrypt(string cipherText, string passPhrase)
        {
            // Get the complete stream of bytes that represent:
            // [32 bytes of Salt] + [32 bytes of IV] + [n bytes of CipherText]
            var cipherTextBytesWithSaltAndIv = Convert.FromBase64String(cipherText);
            // Get the saltbytes by extracting the first 32 bytes from the supplied cipherText bytes.
            var saltStringBytes = cipherTextBytesWithSaltAndIv.Take(Keysize / 8).ToArray();
            // Get the IV bytes by extracting the next 32 bytes from the supplied cipherText bytes.
            var ivStringBytes = cipherTextBytesWithSaltAndIv.Skip(Keysize / 8).Take(Keysize / 8).ToArray();
            // Get the actual cipher text bytes by removing the first 64 bytes from the cipherText string.
            var cipherTextBytes = cipherTextBytesWithSaltAndIv.Skip((Keysize / 8) * 2).Take(cipherTextBytesWithSaltAndIv.Length - ((Keysize / 8) * 2)).ToArray();

            using (var password = new Rfc2898DeriveBytes(passPhrase, saltStringBytes, DerivationIterations))
            {
                var keyBytes = password.GetBytes(Keysize / 8);
                using (var symmetricKey = new RijndaelManaged())
                {
                    symmetricKey.BlockSize = 128;
                    symmetricKey.Mode = CipherMode.CBC;
                    symmetricKey.Padding = PaddingMode.PKCS7;
                    using (var decryptor = symmetricKey.CreateDecryptor(keyBytes, ivStringBytes))
                    {
                        using (var memoryStream = new MemoryStream(cipherTextBytes))
                        {
                            using (var cryptoStream = new CryptoStream(memoryStream, decryptor, CryptoStreamMode.Read))
                            using (var streamReader = new StreamReader(cryptoStream, Encoding.UTF8))
                            {
                                return streamReader.ReadToEnd();
                            }
                        }
                    }
                }
            }
        }

        private static byte[] Generate128BitsOfRandomEntropy()
        {
            var randomBytes = new byte[16]; // 16 Bytes will give us 128 bits.
            using (var rngCsp = new RNGCryptoServiceProvider())
            {
                // Fill the array with cryptographically secure random bytes.
                rngCsp.GetBytes(randomBytes);
            }
            return randomBytes;
        }

        public static string GetPassPhrase()
        {
            try
            {
                var path = FileManager.GetFilePath(TLFilename.EncryptionFilename);

                if (!File.Exists(path))
                {
                    string createdPassPhrase = Guid.NewGuid().ToString();
                    File.WriteAllText(path, createdPassPhrase);
                    Logfile.Log("Create encryption passphrase");
                }

                return File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }
            return "";
        }

        public static string Encrypt(string token)
        {
            try
            {
                var PassPhrase = StringCipher.GetPassPhrase();
                if (!String.IsNullOrEmpty(PassPhrase))
                {
                    var encrypted = StringCipher.Encrypt(token, PassPhrase);
                    token = "encrypted:" + encrypted;
                }

                return token;
            }
            catch (Exception ex)
            {
                ex.ToExceptionless().FirstCarUserID().Submit();
                Logfile.Log(ex.ToString());
            }

            return token;
        }

        public static string Decrypt(string token)
        {
            try
            {
                if (String.IsNullOrEmpty(token))
                    return token;

                if (token.StartsWith("encrypted:"))
                {
                    token = token.Substring(10);

                    var PassPhrase = StringCipher.GetPassPhrase();
                    if (!String.IsNullOrEmpty(PassPhrase))
                    {
                        var decrypted = StringCipher.Decrypt(token, PassPhrase);
                        return decrypted;
                    }

                    return token;
                }
            }
            catch (CryptographicException ex)
            {
                Logfile.Log("Error in decryption!!!\r\n" + ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();

                return "";
            }
            catch (Exception ex)
            {
                Logfile.Log("Error in decryption!!!\r\n" + ex.ToString());
                ex.ToExceptionless().FirstCarUserID().Submit();
            }

            return token;
        }
    }
}

