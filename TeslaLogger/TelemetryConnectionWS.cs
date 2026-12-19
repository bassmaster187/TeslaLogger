using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using MySql.Data.MySqlClient;
using System.Reflection;
using System.IO;
using Exceptionless;
using Newtonsoft.Json.Linq;
using System.Globalization;
using Google.Protobuf.WellKnownTypes;

namespace TeslaLogger
{
    class TelemetryConnectionWS : TelemetryConnection
    {
        private Car car;
        Thread t;
        CancellationTokenSource cts = new CancellationTokenSource();
        ClientWebSocket ws = null;
        Random r = new Random();

readonly string clientInstanceId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
        bool connect;
        bool relogin;

        // Reconnect-Backoff: reißt der Telemetrie-Server die Verbindung innerhalb von 15 Sekunden ab
        // (abgelaufenes Token, unbekannter VIN), darf nicht im Sekundentakt neu verbunden werden.
        DateTime connectedSinceUtc = DateTime.MinValue;
        int quickDisconnectCount = 0;

        void Log(string message)
        {
            car.Log("*** FT: " + message);
        }

        public TelemetryConnectionWS(Car car)
        {
            this.car = car;
            if (car == null)
return;

            parser = new TelemetryParser(car);
            parser.InitFromDB();
            parser.handleTokenRefreshed += (sender, e) => Relogin();

            Log($"Telemetry instance id: {clientInstanceId}");

            t = new Thread(() => { Run(); });
            t.Start();
        }

        public override void CloseConnection()
        {
            try
            {
                if (car.FleetAPI)
                    return;

                Log("Telemetry Server close connection!");
                connect = false;
                cts.Cancel();

            }
            catch (Exception ex)
            {
                car.Log("Telemetry CloseConnection " + ex.Message);
            }
        }

        public override void StopConnection()
        {
            try
            {
                Log("Telemetry Server stop connection!");
                connect = false;
                cts.Cancel();
            }
            catch (Exception ex)
            {
                car.Log("Telemetry StopConnection " + ex.Message);
            }
        }

        public override void StartConnection()
        {
            try
            {
                if (connect)
                    return;

                Log("Telemetry Server start connection");
                cts = new CancellationTokenSource();
                connect = true;
            }
            catch (Exception ex)
            {
                Log("Telemetry StartConnection " + ex.Message);
            }
        }

        public void Relogin()
        {
            Log("Relogin after token refresh");
            relogin = true;
            cts.Cancel();
            cts = new CancellationTokenSource();
        }

        private void Run()
        {
            // Make the idle state visible in the logfile: after StopConnection() (car thread exit,
            // car deleted or deactivated via web interface) this thread waits below forever without
            // reconnecting. Without logging that state is indistinguishable from a crashed thread -
            // support case 17.12.2026: one car's telemetry socket died while driving, the client
            // never attempted a reconnect and nothing was logged about it for hours.
            DateTime idleSinceUtc = DateTime.MinValue;
            DateTime lastIdleLogUtc = DateTime.MinValue;

            while (true)
            {
                try
                {
                    while (!connect)
                    {
                        if (idleSinceUtc == DateTime.MinValue)
                        {
                            idleSinceUtc = DateTime.UtcNow;
                            lastIdleLogUtc = idleSinceUtc;
                            Log("Telemetry idle: no connection requested (connect=false), no reconnect until StartConnection.");
                        }
                        else if (DateTime.UtcNow - lastIdleLogUtc >= TimeSpan.FromHours(1))
                        {
                            lastIdleLogUtc = DateTime.UtcNow;
                            Log("Telemetry still idle since " + (int)(DateTime.UtcNow - idleSinceUtc).TotalMinutes + " min.");
                        }

                        Thread.Sleep(1000);
                    }

                    idleSinceUtc = DateTime.MinValue;

                    ConnectToServer();

                    if (ws == null)
continue;

                    Login();

                    while (ws.State == WebSocketState.Open)
                    {
                        Thread.Sleep(100);

                        if (relogin)
                        {
                            Log("Reconnect to Telemetry Server with new token");
                            relogin = false;
                            break;
                        }

                        ReceiveAsync(ws).Wait();
                    }

                    if (connect)
                        NoteConnectionLength();
}

                catch (Exception ex)
                {
                    if (relogin)
                    {
                        relogin = false;
                        Log("Reconnect to Telemetry Server with new token");
                        NoteConnectionLength();
                        continue;
                    }

                    if (!connect && ex.InnerException is TaskCanceledException)
                        System.Diagnostics.Debug.WriteLine("Telemetry Cancel OK");
                    else if (IsRemoteCloseWithoutHandshake(ex, out string message))
                    {
                        Log(message);
                    }
                    else if (ex.InnerException?.InnerException is System.Net.Sockets.SocketException se)
                    {
                        Log(se.Message);
                        car.CreateExceptionlessClient(ex.InnerException).Submit();
                    }
                    else if (ex.InnerException?.InnerException != null)
                    {
                        Log(ex.InnerException.Message);
                        car.CreateExceptionlessClient(ex.InnerException).Submit();
                    }
                    else
                    {
                        Log("Telemetry Exception: " + ex);
                        car.CreateExceptionlessClient(ex).Submit();
                    }

                    var s = r.Next(30000, 60000);
                    Thread.Sleep(s);
                }
            }
        }

        private static bool IsRemoteCloseWithoutHandshake(Exception ex, out string message)
        {
            message = null;

            var websocketException = ex as WebSocketException
                ?? ex.InnerException as WebSocketException
                ?? ex.InnerException?.InnerException as WebSocketException;

            if (websocketException?.Message?.IndexOf("without completing the close handshake", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                message = websocketException.Message;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Merkt die Dauer der letzten Verbindung. War sie kürzer als 15 Sekunden, hat der
        /// Telemetrie-Server sie abgelehnt: dann gestaffelt pausieren. Ohne diese Pause reconnectet
        /// der Client sofort wieder (gemessen: 2,7 Verbindungen pro Sekunde pro Fahrzeug), weil jeder
        /// Login beim Server einen fleet_telemetry_config-POST mit abgelaufenem Token auslöst.
        /// </summary>
        private void NoteConnectionLength()
        {
            if (connectedSinceUtc == DateTime.MinValue)
                return;

            TimeSpan live = DateTime.UtcNow - connectedSinceUtc;
            connectedSinceUtc = DateTime.MinValue;

            if (live >= TimeSpan.FromSeconds(15))
            {
                quickDisconnectCount = 0;
                return;
            }

            quickDisconnectCount++;

            int backoffSec = ReconnectBackoffSec(quickDisconnectCount);
            Log("Reconnect backoff " + backoffSec + "s (connection lived " + (int)live.TotalSeconds + "s, count " + quickDisconnectCount + ")");
            Thread.Sleep(backoffSec * 1000 + r.Next(0, 1000));
        }

        /// <summary>Pause nach schnellen Trennungen: 5 s, 10 s, 20 s ... höchstens 5 Minuten.</summary>
        internal static int ReconnectBackoffSec(int quickDisconnectCount)
        {
            int backoffSec = 5;

            for (int i = 1; i < quickDisconnectCount && backoffSec < 300; i++)
                backoffSec = Math.Min(backoffSec * 2, 300);

            return backoffSec;
        }

        private void DisposeSocket()
        {
            try
            {
                ws?.Dispose();
            }
            catch (Exception ex)
            {
                Log("Error disposing websocket: " + ex.Message);
            }
            finally
            {
                ws = null;
            }
        }

        private async Task<bool> ReceiveAsync(WebSocket socket)
        {
            var buffer = new ArraySegment<byte>(new byte[1024]);
            WebSocketReceiveResult result;

            string data;

            using (MemoryStream ms = new MemoryStream())
            {
                do
                {
                    result = await socket.ReceiveAsync(buffer, cts.Token);
                    ms.Write(buffer.Array!, buffer.Offset, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    Log($"CLOSE status={result.CloseStatus} desc={result.CloseStatusDescription ?? "<empty>"}");

                    if (socket.State == WebSocketState.CloseReceived || socket.State == WebSocketState.Open)
                    {
                        try
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "CloseAck", CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            Log("CloseOutputAsync failed: " + ex.Message);
                        }
                    }

                    return false;
                }

                ms.Seek(0, SeekOrigin.Begin);
                data = Encoding.UTF8.GetString(ms.ToArray());
            }

            await parser.handleMessageAsync(data);
            return true;
        }

        private void ConnectToServer()
        {
            Log("Connect to Telemetry Server (WS)");

            if (ws != null)
                ws.Dispose();

            ws = null;

            try
            {
                var cws = new ClientWebSocket();
                Task tc = cws.ConnectAsync(new Uri(TelemetrySettings.TelemetryServerURL), cts.Token);
                tc.Wait();

                ws = cws;
                connectedSinceUtc = DateTime.UtcNow;
            }
            catch (Exception ex)
            {
                if (ex is AggregateException ex2)
                {
                    Log("Connect to Telemetry Server (WS) Error: " + ex2.InnerException?.Message);
                    if (ex2.InnerException != null)
                        car.CreateExceptionlessClient(ex2.InnerException).Submit();
                    else
                        car.CreateExceptionlessClient(ex2).Submit();

                    Thread.Sleep(60000);
                }
                else
                {
                    Log("Connect to Telemetry Server (WS) Error: " + ex.Message);
                    car.CreateExceptionlessClient(ex).Submit();
                    Thread.Sleep(60000);
                }
            }
        }

        private void Login()
        {
            if (car.webhelper != null && car.webhelper.nextTeslaTokenFromRefreshToken < DateTime.UtcNow)
            {
                Log("Token expiring soon, refreshing before Telemetry Server login");
                car.webhelper.UpdateTeslaTokenFromRefreshToken();
            }

            string configname = "";
            if (car.FleetAPI)
                configname = "paid";

            Log("Login to Telemetry Server");
            string vin = car.Vin;
            // vin = "LRW3E7EK6NC483045"; // xxx
            string fw = car.CurrentJSON.current_car_version;
            if (fw?.Contains(" ") == true)
                fw = fw.Substring(0, fw.IndexOf(" ")).Trim();

            Dictionary<string, object> login = new Dictionary<string, object>{
                    { "msg_type", "login"},
                    { "vin", vin},
                    { "token", car.TaskerHash},
                    { "FW", fw},
                    { "accesstoken", car.Tesla_Token}, 
                    { "regionurl", car.webhelper.apiaddress},
                    { "config", configname},
                    { "version", Assembly.GetExecutingAssembly().GetName().Version.ToString() },
                    { "client_instance_id", clientInstanceId }
                };

            var jLogin = JsonConvert.SerializeObject(login);
            SendString(ws, jLogin);
        }

        public Task SendString(ClientWebSocket ws, string data)
        {
            var encoded = Encoding.UTF8.GetBytes(data);
            var buffer = new ArraySegment<byte>(encoded, 0, encoded.Length);
            return ws.SendAsync(buffer, WebSocketMessageType.Text, true, cts.Token);
        }
    }
}
