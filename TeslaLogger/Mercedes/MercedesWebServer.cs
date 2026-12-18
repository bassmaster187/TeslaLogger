using Microsoft.AspNetCore.Http;
using Newtonsoft.Json;
using MySql.Data.MySqlClient;
using System;
using System.Net;
using TeslaLogger;

namespace TeslaLoggerNET8.Mercedes
{
    /// <summary>
    /// Admin panel endpoints under /mercedes/ : getallcars (one-shot listcars.py run)
    /// and savecar (insert / delete the cars row), mirroring LucidWebServer.
    /// </summary>
    public class MercedesWebServer
    {
        internal static void HandleRequest(Uri url, HttpListenerRequest request, HttpListenerResponse response)
        {
            if (url.Segments.Length > 2)
            {
                switch (url.Segments[2])
                {
                    case "getallcars":
                        GetAllCars(url, request, response);
                        break;
                    case "savecar":
                        SaveCar(url, request, response);
                        break;
                }
            }
        }

        private static void GetAllCars(Uri url, HttpListenerRequest request, HttpListenerResponse response)
        {
            Logfile.Log("MercedesGetAllCars");

            string istream = WebServer.GetDataFromRequestInputStream(request);
            dynamic r = JsonConvert.DeserializeObject(istream);

            string name = r["email"];
            string password = r["password"];
            string region = r["region"];

            string json = MercedesWebHelper.PythonListCars(name, password, region, out string error);

            if (!string.IsNullOrEmpty(error))
            {
                // The page shows anything starting with "Error:" as an alert.
                WebServer.WriteString(response, error);
                return;
            }

            WebServer.WriteString(response, json, "application/json");
        }

        private static void SaveCar(Uri url, HttpListenerRequest request, HttpListenerResponse response)
        {
            Logfile.Log("MercedesSaveCar");

            string istream = WebServer.GetDataFromRequestInputStream(request);
            dynamic r = JsonConvert.DeserializeObject(istream);

            string id = r["id"];

            if (id == "-1") // new car
            {
                Logfile.Log("Insert Password");

                string name = r["email"];
                string password = r["password"];
                string region = r["region"];
                string VIN = r["vin"];
                string model = r["model"];

                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();

                    using (MySqlCommand cmd = new MySqlCommand(@"
SELECT
    MAX(a) + 1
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
                        int newid = 1;
                        object queryresult = SQLTracer.TraceSc(cmd);
                        if (queryresult != null && !int.TryParse(queryresult.ToString(), out newid))
                        {
                            // assign default id 1 if parsing the queryresult fails
                            newid = 1;
                        }

                        Logfile.Log($"New CarID: {newid} SQL Query result: <{queryresult}>");

                        using (var cmd2 = new MySqlCommand("insert cars (id, tesla_name, tesla_password, vin, display_name, car_type, fleetAPIaddress, model_name) values (@id, @tesla_name, @tesla_password, @vin, @display_name, 'MERCEDES', @fleetAPIaddress, @model_name)", con))
                        {
                            cmd2.Parameters.AddWithValue("@id", newid);
                            cmd2.Parameters.AddWithValue("@tesla_name", name);
                            cmd2.Parameters.AddWithValue("@tesla_password", password);
                            cmd2.Parameters.AddWithValue("@vin", VIN);
                            cmd2.Parameters.AddWithValue("@display_name", "Car " + newid);
                            cmd2.Parameters.AddWithValue("@fleetAPIaddress", region);
                            cmd2.Parameters.AddWithValue("@model_name", string.IsNullOrEmpty(model) ? (object)DBNull.Value : "Mercedes " + model);
                            _ = SQLTracer.TraceNQ(cmd2, out _);

                            var dt = DBHelper.GetCarDT(Convert.ToInt32(newid));
                            if (dt?.Rows?.Count > 0)
                                Program.StartCarThread(dt.Rows[0]);

                            WebServer.WriteString(response, "ID:" + newid);
                        }
                    }
                }
            }
            else if (Tools.IsPropertyExist(r, "deletecar"))
            {
                int dbid = Convert.ToInt32(r["id"]);
                Logfile.Log("Mercedes Delete Car #" + dbid);

                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();

                    // remember the account before the row is gone
                    Car c = Car.GetCarByID(dbid);

                    using (var cmd2 = new MySqlCommand("delete from cars where id = @id", con))
                    {
                        cmd2.Parameters.AddWithValue("@id", dbid);
                        _ = SQLTracer.TraceNQ(cmd2, out _);
                    }

                    if (c != null)
                    {
                        c.ExitCarThread("Car deleted!");
                        MercedesDaemon.StopIfUnused(c.TeslaName, c.FleetApiAddress);
                    }

                    WebServer.WriteString(response, "OK");
                }
            }
            else // existing car: update account credentials / region
            {
                int dbid = Convert.ToInt32(r["id"]);

                string name = Tools.IsPropertyExist(r, "email") ? r["email"] : "";
                string password = Tools.IsPropertyExist(r, "password") ? r["password"] : "";
                string region = Tools.IsPropertyExist(r, "region") ? r["region"] : "";

                if (string.IsNullOrEmpty(name))
                {
                    Logfile.Log("Mercedes Update Car #" + dbid + ": no email given, nothing updated");
                    WebServer.WriteString(response, "Error: no email given");
                    return;
                }

                Logfile.Log("Mercedes Update Car #" + dbid);

                using (MySqlConnection con = new MySqlConnection(DBHelper.DBConnectionstring))
                {
                    con.Open();

                    // the old account's daemon must stop when no other car uses it
                    Car oldCar = Car.GetCarByID(dbid);

                    using (var cmd2 = new MySqlCommand("update cars set tesla_name = @tesla_name, tesla_password = @tesla_password, fleetAPIaddress = @fleetAPIaddress where id = @id", con))
                    {
                        cmd2.Parameters.AddWithValue("@tesla_name", name);
                        cmd2.Parameters.AddWithValue("@tesla_password", password);
                        cmd2.Parameters.AddWithValue("@fleetAPIaddress", region);
                        cmd2.Parameters.AddWithValue("@id", dbid);
                        _ = SQLTracer.TraceNQ(cmd2, out _);

                        if (oldCar != null && (oldCar.TeslaName != name || oldCar.FleetApiAddress != region))
                            MercedesDaemon.StopIfUnused(oldCar.TeslaName, oldCar.FleetApiAddress);

                        WebServer.WriteString(response, "OK");
                    }
                }
            }
        }
    }
}
