using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using TeslaLogger;

namespace TeslaLoggerNET8.Mercedes
{
    /// <summary>
    /// Lifecycle manager for the mbapi2020 standalone Python daemon (main.py of the
    /// mbapi2020 fork). One long-running daemon process is started per Mercedes ME
    /// account; it logs in, keeps the Mercedes websocket connection and merges all
    /// signals into one &lt;VIN&gt;.json file per vehicle. The car threads never talk to
    /// Mercedes themselves - they only read those JSON files (MercedesWebHelper).
    ///
    /// Unlike the Lucid integration (one short Python call per poll) the daemon must
    /// stay alive, because a fresh process would re-login and lose the push stream.
    /// A crashed daemon is restarted with an exponential backoff.
    /// </summary>
    internal class MercedesDaemon
    {
        private const int RestartBackoffStartSec = 60;
        private const int RestartBackoffMaxSec = 1800;

        // A daemon that stays up this long counts as healthy again.
        private const int HealthyRuntimeSec = 1800;

        private class DaemonInstance
        {
            internal Process process;
            internal string accountKey;
            internal DateTime lastStartUtc = DateTime.MinValue;
            internal int consecutiveFailures = 0;
        }

        private static readonly Dictionary<string, DaemonInstance> instances = new Dictionary<string, DaemonInstance>();
        private static readonly object syncRoot = new object();

        /// <summary>
        /// Directory of the standalone fork layer: /etc/mbapi2020/standalone in the
        /// Docker image (mirroring /etc/lucidapi), the development checkout on Windows.
        /// </summary>
        private static string StandaloneDir()
        {
            if (Directory.Exists("/etc/mbapi2020/standalone"))
                return "/etc/mbapi2020/standalone";

            return @"C:\dev\mbapi2020\mbapi2020\standalone";
        }

        /// <summary>One daemon (and one output/data directory tree) per MB account.</summary>
        private static string AccountDir(string accountKey)
        {
            // /etc/teslalogger/data is the persistent compose volume - token caches must
            // survive container recreation (updates), /etc/mbapi2020 alone does not.
            string baseDir =
                Directory.Exists("/etc/teslalogger/data") ? "/etc/teslalogger/data/mbapi2020" :
                Directory.Exists("/etc/mbapi2020") ? "/etc/mbapi2020" :
                Path.Combine(StandaloneDir(), "teslalogger_accounts");
            return Path.Combine(baseDir, "accounts", accountKey);
        }

        /// <summary>Output directory the daemon writes &lt;VIN&gt;.json into.</summary>
        internal static string OutputDir(string accountKey)
        {
            return Path.Combine(AccountDir(accountKey), "out");
        }

        internal static string AccountKey(string email, string region)
        {
            byte[] temp = System.Text.Encoding.UTF8.GetBytes(email + "|" + region);

            string hash = string.Empty;
            using (DamienG.Security.Cryptography.Crc32 crc32 = new DamienG.Security.Cryptography.Crc32())
            {
                foreach (byte b in crc32.ComputeHash(temp))
                    hash += b.ToString("x2").ToLower();
            }

            return hash;
        }

        /// <summary>Path of the JSON file the daemon writes for one VIN.</summary>
        internal static string JsonFilePath(string email, string region, string vin)
        {
            return Path.Combine(OutputDir(AccountKey(email, region)), vin + ".json");
        }

        /// <summary>
        /// Start the daemon of one account if it is not already running. Honors the
        /// restart backoff after crashes. Never throws - failures only go to the logfile.
        /// </summary>
        internal static void EnsureRunning(string email, string password, string region, Car car)
        {
            if (string.IsNullOrEmpty(email))
                return;

            lock (syncRoot)
            {
                string key = AccountKey(email, region);

                if (!instances.TryGetValue(key, out DaemonInstance instance))
                {
                    instance = new DaemonInstance { accountKey = key };
                    instances[key] = instance;
                }

                if (instance.process != null)
                {
                    bool exited;
                    try
                    {
                        exited = instance.process.HasExited;
                    }
                    catch (Exception)
                    {
                        exited = true;
                    }

                    if (!exited)
                        return;

                    // The daemon died - report and apply the backoff below.
                    string exitCode = "?";
                    try
                    {
                        exitCode = instance.process.ExitCode.ToString();
                    }
                    catch (Exception)
                    {
                        // exit code unavailable
                    }

                    double runtimeSec = (DateTime.UtcNow - instance.lastStartUtc).TotalSeconds;
                    if (runtimeSec > HealthyRuntimeSec)
                        instance.consecutiveFailures = 0;
                    else
                        instance.consecutiveFailures++;

                    car?.Log($"MercedesDaemon[{key}] exited with code {exitCode} after {Math.Round(runtimeSec)} s");
                    Logfile.Log($"MercedesDaemon[{key}] exited with code {exitCode} after {Math.Round(runtimeSec)} s");

                    instance.process.Dispose();
                    instance.process = null;
                }

                if (instance.lastStartUtc != DateTime.MinValue && instance.consecutiveFailures > 0)
                {
                    int backoffSec = Math.Min(RestartBackoffStartSec * (1 << Math.Min(instance.consecutiveFailures - 1, 10)), RestartBackoffMaxSec);
                    if ((DateTime.UtcNow - instance.lastStartUtc).TotalSeconds < backoffSec)
                        return;
                }

                StartDaemon(instance, email, password, region, car);
            }
        }

        private static void StartDaemon(DaemonInstance instance, string email, string password, string region, Car car)
        {
            string standaloneDir = StandaloneDir();
            string accountDir = AccountDir(instance.accountKey);
            string dataDir = Path.Combine(accountDir, "data");
            string outputDir = Path.Combine(accountDir, "out");
            string configPath = Path.Combine(accountDir, "config.yaml");
            string mainPy = Path.Combine(standaloneDir, "main.py");

            try
            {
                if (!File.Exists(mainPy))
                {
                    car?.Log($"MercedesDaemon: {mainPy} not found - the mbapi2020 standalone layer is not installed");
                    return;
                }

                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(outputDir);

                StringBuilder config = new StringBuilder();
                config.AppendLine("# generated by TeslaLogger - edits are overwritten on every daemon start");
                config.AppendLine($"username: \"{YamlEscape(email)}\"");
                config.AppendLine($"password: \"{YamlEscape(password)}\"");
                config.AppendLine($"region: \"{YamlEscape(region)}\"");
                config.AppendLine($"data_dir: \"{YamlEscape(dataDir)}\"");
                config.AppendLine($"output_dir: \"{YamlEscape(outputDir)}\"");
                config.AppendLine("poll_interval: 180");
                config.AppendLine("write_interval: 15");
                config.AppendLine("keep_valid_on_error: true");
                config.AppendLine("log_level: \"INFO\"");
                File.WriteAllText(configPath, config.ToString(), new UTF8Encoding(false));

                try
                {
                    // The config contains the account password - owner access only.
                    File.SetUnixFileMode(configPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch (Exception)
                {
                    // no-op on non-Unix platforms
                }

                ProcessStartInfo processInfo = new ProcessStartInfo
                {
                    FileName = Tools.RunOnLinux() ? "python3.13" : "py",
                    Arguments = $"\"{mainPy}\" --config \"{configPath}\"",
                    WorkingDirectory = standaloneDir,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };

                void AttachLogging(Process p)
                {
                    p.ErrorDataReceived += (sender, e) =>
                    {
                        if (!string.IsNullOrEmpty(e.Data))
                            Logfile.Log($"MercedesDaemon[{instance.accountKey}]: {e.Data}");
                    };
                    p.OutputDataReceived += (sender, e) =>
                    {
                        // main.py has no stdout protocol; anything it prints is diagnostic.
                        if (!string.IsNullOrEmpty(e.Data))
                            Logfile.Log($"MercedesDaemon[{instance.accountKey}]: {e.Data}");
                    };
                }

                Process process = new Process { StartInfo = processInfo };
                AttachLogging(process);

                try
                {
                    process.Start();
                }
                catch (Exception) when (Tools.RunOnLinux())
                {
                    // The base image may ship python3 instead of python3.13.
                    process.Dispose();
                    processInfo.FileName = "python3";
                    process = new Process { StartInfo = processInfo };
                    AttachLogging(process);
                    process.Start();
                }

                process.BeginErrorReadLine();
                process.BeginOutputReadLine();

                instance.process = process;
                instance.lastStartUtc = DateTime.UtcNow;

                car?.Log($"MercedesDaemon[{instance.accountKey}] started, output dir {outputDir}");
            }
            catch (Exception ex)
            {
                instance.consecutiveFailures++;
                instance.lastStartUtc = DateTime.UtcNow;
                car?.Log("MercedesDaemon start error: " + ex.Message);
                Logfile.Log($"MercedesDaemon[{instance.accountKey}] start error: {ex}");
            }
        }

        private static string YamlEscape(string value)
        {
            return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
        }
    }
}
