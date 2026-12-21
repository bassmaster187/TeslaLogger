using System;
using TeslaLogger;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Runtime.Caching;
using System.Net;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Threading;
using SRTM;
using System.Web;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Data;
using System.Linq;
using System.Security.Cryptography;

namespace UnitTestsTeslalogger
{
    [TestClass]
    public class UnitTestBase
    {
        // [TestMethod]
        public void TestJapanese()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);

            Tools.SetThreadEnUS();
            long unixTimestamp = (long)(DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1))).TotalSeconds;
            unixTimestamp *= 1000;
            c.DbHelper.InsertPosAsync(unixTimestamp.ToString(), 48.456691, 10.030241, 0, 0, 1, 0, 0, 0, 0, 0, "0");
            int startid = c.DbHelper.GetMaxPosid(true);
            c.DbHelper.StartDriveState(DateTime.Now);

            c.DbHelper.InsertPosAsync(unixTimestamp.ToString(), 35.677121, 139.751033, 0, 0, 2, 0, 0, 0, 0, 0, "0");
            int endid = c.DbHelper.GetMaxPosid(true);
            c.DbHelper.CloseDriveState(DateTime.Now);
        }


        [TestMethod]
        public void Car_Cyberbeast()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "cybertruck";
            wh.car.CarSpecialType = "founder";
            wh.car.TrimBadging = "cyberbeast";
            wh.car.Vin = "7G2CEHEE7RAxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("Cyberbeast", wh.car.ModelName);
            Assert.AreEqual(0.256, wh.car.WhTR);
        }


        [TestMethod]
        public void Car_S85D()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "85d";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 85D", wh.car.ModelName);
            Assert.AreEqual(0.186, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S85D_350V()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "85d";
            wh.car.CarVoltageAt50SOC = 336;
            wh.UpdateEfficiency();

            Assert.AreEqual("S 85D 350V", wh.car.ModelName);
            Assert.AreEqual(0.186, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S_P85()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models";
            wh.car.CarSpecialType = "signature";
            wh.car.TrimBadging = "p85";
            wh.UpdateEfficiency();

            Assert.AreEqual("S P85", wh.car.ModelName);
            Assert.AreEqual(0.201, wh.car.WhTR);
        }


        [TestMethod]
        public void Car_M3_LR_RWD()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 515, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "model3";
            wh.car.DBWhTR = 0.145;
            wh.car.TrimBadging = "";
            wh.car.Vin = "5YJ3E7EA9KFxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR RWD 2019", wh.car.ModelName);
            Assert.AreEqual(0.145, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_RWD2()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 535, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3E7EA9KFxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.145;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR RWD 2019", wh.car.ModelName);
            Assert.AreEqual(0.145, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_RWD_2023()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 535, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7ES7PCXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.142;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR RWD 2023", wh.car.ModelName);
            Assert.AreEqual(0.142, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_RWD_2025()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 619, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7EJ5TCXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.132;
            wh.car.TrimBadging = "74";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR RWD 2025", wh.car.ModelName);
            Assert.AreEqual(0.132, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P_2019()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Performance
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 422, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3E7EB1KFXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "p74d";
            wh.car.DBWhTR = 0.152;
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P", wh.car.ModelName);
            Assert.AreEqual(0.152, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_RWD_2019()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;


            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 488, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3E7EA5KFXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "74";
            wh.car.DBWhTR = 0.145;
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR RWD 2019", wh.car.ModelName);
            Assert.AreEqual(0.145, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P_2021()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Performance
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 505, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3E7EC2MFXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.158;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P 2021", wh.car.ModelName);
            Assert.AreEqual(0.158, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P_2024_MIC()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Performance
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 505, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7ET7RCXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.147;
            wh.car.TrimBadging = "p74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P 2024", wh.car.ModelName);
            Assert.AreEqual(0.147, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_2024_MIC_Without_vehicle_config()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Highland
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 550, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7EK2RCXXXXXX";
            wh.car.CarType = "";
            wh.car.CarSpecialType = "";
            wh.car.DBWhTR = 0.141;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR 2024", wh.car.ModelName);
            Assert.AreEqual(0.141, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_2024_MIC()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Highland
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 550, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7EK2RCXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.141;
            wh.car.TrimBadging = "74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR 2024", wh.car.ModelName);
            Assert.AreEqual(0.141, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P_2024_MIC_Without_vehicle_config()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Performance
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 505, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7ET7RCXXXXXX";
            wh.car.CarType = "";
            wh.car.CarSpecialType = "";
            wh.car.DBWhTR = 0;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P 2024", wh.car.ModelName);
            Assert.AreEqual(0.147, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P_2021_MIC()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 LR Performance
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 505, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7EL1MCXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.152;
            wh.car.TrimBadging = "p74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P 2021", wh.car.ModelName);
            Assert.AreEqual(0.158, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 460, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "74d";
            wh.car.Vin = "5YJ3E7EB7KFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR", wh.car.ModelName);
            Assert.AreEqual(0.152, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_DegradedBattery()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 430, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "74d";
            wh.car.Vin = "5YJ3E7EB7KFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR", wh.car.ModelName);
            Assert.AreEqual(0.152, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_P()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 491, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3F7EC1LFXXXXXX";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.152;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR P", wh.car.ModelName);
            Assert.AreEqual(0.158, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_LFP()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 407, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7FA9LCxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.133;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ LFP", wh.car.ModelName);
            Assert.AreEqual(0.133, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_LFP_2021()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 420, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7FA1MCxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 127;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ LFP 2021", wh.car.ModelName);
            Assert.AreEqual(0.127, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_LFP_2021_60kWh()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 430, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7FA3MCCxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 138;
            wh.car.TrimBadging = "50";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ LFP 2021", wh.car.ModelName);
            Assert.AreEqual(0.127, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_LFP_2022()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 430, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7FR2NCxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 138;
            wh.car.TrimBadging = "50";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ LFP 2021", wh.car.ModelName);
            Assert.AreEqual(0.138, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_LFP_2021_without_charging()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 0, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7FA1MCxxxxxx";
            wh.car.CarType = "model3";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 127;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ LFP 2021", wh.car.ModelName);
            Assert.AreEqual(0.127, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_SRPlus_2021()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            //2021 Model 3 SR+
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 407, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJ3E7EA3MFXXXXXX";
            wh.car.CarType = ""; // sometimes empty !!!
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.126;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 SR+ 2021", wh.car.ModelName);
            Assert.AreEqual(0.126, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_M3_LR_2021()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 531, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRW3E7EK2PCXXXXXX";
            wh.car.CarType = ""; // sometimes empty !!!
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "74d";
            wh.car.DBWhTR = 0.126;
            wh.UpdateEfficiency();

            Assert.AreEqual("M3 LR FL", wh.car.ModelName);
            Assert.AreEqual(0.139, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_75D()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.145;
            wh.car.TrimBadging = "75d";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 75D", wh.car.ModelName);
            Assert.AreEqual(0.186, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S_75D_400V()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;
            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.145;
            wh.car.TrimBadging = "75d";
            wh.car.CarVoltageAt50SOC = 380;
            wh.UpdateEfficiency();

            Assert.AreEqual("S 75D 400V", wh.car.ModelName);
            Assert.AreEqual(0.186, wh.car.WhTR);
        }


        [TestMethod]
        public void Car_S_90D()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "90d";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 90D", wh.car.ModelName);
            Assert.AreEqual(0.188, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S_Raven_SR()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 443, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.163;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("S Raven SR", wh.car.ModelName);
            Assert.AreEqual(0.163, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S_Raven_LR()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 560, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.169;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("S Raven LR", wh.car.ModelName);
            Assert.AreEqual(0.173, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_S_100D_Raven()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 594, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJSA7E28LFXXXXXX";
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.162;
            wh.car.TrimBadging = "100d";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 100D Raven", wh.car.ModelName);
            Assert.AreEqual(0.162, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsFalse(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_Raven_LR_P()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 546, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "5YJSA7E43LFXXXXXX";
            wh.car.CarType = "models2";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.173;
            wh.car.TrimBadging = "";
            wh.UpdateEfficiency();

            Assert.AreEqual("S Raven LR P", wh.car.ModelName);
            Assert.AreEqual(0.173, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsFalse(supportedByFleetTelemetry);
        }


        [TestMethod]
        public void Car_X_100D()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "modelx";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "100d";
            wh.UpdateEfficiency();

            Assert.AreEqual("X 100D", wh.car.ModelName);
            Assert.AreEqual(0.217, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_X_P100D_founder()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "modelx";
            wh.car.CarSpecialType = "founder";
            wh.car.TrimBadging = "p100d";
            wh.UpdateEfficiency();

            Assert.AreEqual("X P100D", wh.car.ModelName);
            Assert.AreEqual(0.226, wh.car.WhTR);
        }
        
        [TestMethod]
        public void Car_X_100DRaven()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "modelx";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "100d";
            wh.car.Raven = true;
            wh.car.Vin = "5YJXCCE2XLFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("X 100D", wh.car.ModelName); // Raven suffix will be appended later
            Assert.AreEqual(0.184, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsFalse(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_X_2021_Plaid()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "tamarind";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "p100d";
            wh.car.Vin = "7SAXCBE62NFxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("X 2021 Plaid", wh.car.ModelName);
            Assert.AreEqual(0.193, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_X_2021_Plaid_vin()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            // wh.car.CarType = "tamarind";
            // wh.car.CarSpecialType = "base";
            // wh.car.TrimBadging = "p100d";
            wh.car.Vin = "7SAXCBE62NFxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("X 2021 Plaid", wh.car.ModelName);
            Assert.AreEqual(0.193, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_2021_Plaid()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "lychee";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "p100d";
            wh.car.Vin = "5YJSA7E66PFxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 2021 Plaid", wh.car.ModelName);
            Assert.AreEqual(0.172, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_2021_Plaidvin()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            // wh.car.CarType = "lychee";
            // wh.car.CarSpecialType = "base";
            // wh.car.TrimBadging = "p100d";
            wh.car.Vin = "5YJSA7E66PFxxxxxx";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 2021 Plaid", wh.car.ModelName);
            Assert.AreEqual(0.172, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_2021_LRvinTelemetry()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "100d";
            wh.car.Vin = "SYJSA7E53PFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 2021 LR", wh.car.ModelName);
            Assert.AreEqual(0.151, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_S_2021_PlaidvinTelemetry()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "models";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "p100d";
            wh.car.Vin = "5YJSA7E66PFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("S 2021 Plaid", wh.car.ModelName);
            Assert.AreEqual(0.172, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_X_2021_LRvinTelemetry()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            wh.car.CarType = "modelx";
            wh.car.CarSpecialType = "base";
            wh.car.TrimBadging = "100d";
            wh.car.Vin = "7SAXCCE50PFXXXXXX";
            wh.UpdateEfficiency();

            Assert.AreEqual("X 2021 LR", wh.car.ModelName);
            Assert.AreEqual(0.181, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_Y_LR_AWD_US()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
            wh.car.CarType = "modely";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.148;
            wh.car.TrimBadging = "74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("Y LR AWD (US)", wh.car.ModelName);
            Assert.AreEqual(0.148, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_Y_LR_AWD_MIC_2021()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 500, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRWYGCEK3MCXXXXXX";
            wh.car.CarType = "modely";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.148;
            wh.car.TrimBadging = "74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("Y LR AWD (MIC 2021)", wh.car.ModelName);
            Assert.AreEqual(0.148, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_Y_LR_AWD_MIC_2022()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "LRWYGCEKXNCXXXXXX";
            wh.car.CarType = "modely";
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 0.148;
            wh.car.TrimBadging = "74d";
            wh.UpdateEfficiency();

            Assert.AreEqual("Y LR AWD (MIC 2022)", wh.car.ModelName);
            Assert.AreEqual(0.148, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_Y_LR_AWD_MIG_2022()
        {
            string[] VINSs = {
                "XP7YGCEK9PB",
                "XP7YGCEK1PB" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.148;
                wh.car.TrimBadging = "74d";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y LR AWD (MIG)", wh.car.ModelName);
                Assert.AreEqual(0.148, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }

        [TestMethod]
        public void Car_Y_LR_AWD_MIG_2026()
        {
            string[] VINSs = {
                "XP7YGCEK0TB",
                "XP7YGCEK1TB",
                "XP7YGCEK2TB",
                "XP7YGCEK3TB",
                "XP7YGCEK4TB",
                "XP7YGCEK5TB",
                "XP7YGCEK7TB",
                "XP7YGCEK8TB",
                "XP7YGCEK9TB",
                "XP7YGCEKXTB" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 560, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.148;
                wh.car.TrimBadging = "74d";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y LR AWD (MIG 2026+)", wh.car.ModelName);
                Assert.AreEqual(0.148, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }

        [TestMethod]
        public void Car_Y_SR_MIG_BYD()
        {
            string[] VINSs = {
                "XP7YGCEJ1PB",
                "XP7YGCEJ2PB",
                "XP7YGCEJ3PB",
                "XP7YGCEJ6PB",
                "XP7YGCEJ7PB",
                "XP7YGCEJ8PB",
                "XP7YGCEJ9PB",
                "XP7YGCES0RB",
                "XP7YGCES1RB",
                "XP7YGCES4RB",
                "XP7YGCES8PB",
                "XP7YGCES9RB" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.142;
                wh.car.TrimBadging = "50";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y SR (MIG BYD)", wh.car.ModelName);
                Assert.AreEqual(0.142, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }

        [TestMethod]
        public void Car_Y_SR_MIG_CATL()
        {
            string[] VINSs = { "XP7YGCFS2RB", "XP7YGCFSXRB" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.142;
                wh.car.TrimBadging = "50";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y SR (MIG CATL)", wh.car.ModelName);
                Assert.AreEqual(0.142, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }
        [TestMethod]
        public void Car_Y_SR_CATL_64()
        {
            string[] VINSs = { "XP7YGCFR0TB" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 453, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.141;
                wh.car.TrimBadging = "50";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y SR (MIG CATL 2026+)", wh.car.ModelName);
                Assert.AreEqual(0.141, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }

        [TestMethod]
        public void Car_Y_SR_MIC()
        {
            string[] VINSs = { "LRWYGCFSXPC" };

            foreach (string vin in VINSs)
            {
                Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
                WebHelper wh = c.webhelper;

                MemoryCache.Default.Remove("GetAvgMaxRage_0");
                MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
                wh.car.Vin = vin + "XXXXXX";
                wh.car.CarType = "modely";
                wh.car.CarSpecialType = "base";
                wh.car.DBWhTR = 0.142;
                wh.car.TrimBadging = "50";
                wh.UpdateEfficiency();

                Assert.AreEqual("Y SR (MIC)", wh.car.ModelName);
                Assert.AreEqual(0.142, wh.car.WhTR);

                bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
                Assert.IsTrue(supportedByFleetTelemetry);
            }
        }

        [TestMethod]
        public void Car_YP_MIG_First30()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "XP7YGCELONBXXXXXX";
            wh.car.CarType = "modely"; // ???
            wh.car.CarSpecialType = "base"; // ???
            wh.car.DBWhTR = 0.165; // ???
            wh.car.TrimBadging = "p74d"; // ???
            wh.UpdateEfficiency();

            Assert.AreEqual("Y P (MIG)", wh.car.ModelName);
            Assert.AreEqual(0.165, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_Y_LR_RWD()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 520, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "XP7YGCER0RBXXXXXX";
            wh.car.CarType = "modely"; 
            wh.car.CarSpecialType = "base";
            wh.car.DBWhTR = 149; 
            wh.car.TrimBadging = "74"; 
            wh.UpdateEfficiency();

            Assert.AreEqual("Y LR RWD", wh.car.ModelName);
            Assert.AreEqual(0.149, wh.car.WhTR);

            bool supportedByFleetTelemetry = c.SupportedByFleetTelemetry();
            Assert.IsTrue(supportedByFleetTelemetry);
        }

        [TestMethod]
        public void Car_Lucid_Air_pure()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 650, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "50EA1PFA4PAXXXXXX";
            wh.car.CarType = "LUCID";
            wh.car.CarSpecialType = "";
            wh.car.DBWhTR = 134;
            wh.car.TrimBadging = "PURE";
            wh.UpdateEfficiency();

            Assert.AreEqual("Lucid Air PURE", wh.car.ModelName);
            Assert.AreEqual(0.134, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_Lucid_Gravity_GT()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 650, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "7UUG1GHL9TAXXXXXX";
            wh.car.CarType = "LUCID";
            wh.car.CarSpecialType = "Gravity";
            wh.car.DBWhTR = 134;
            wh.car.TrimBadging = "GRAND TOURING";
            wh.UpdateEfficiency();

            Assert.AreEqual("Lucid Gravity GRAND TOURING", wh.car.ModelName);
            Assert.AreEqual(0.134, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_Lucid_Air_pure_2025()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 684, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "50EA1PGB3SAXXXXXX";
            wh.car.CarType = "LUCID";
            wh.car.CarSpecialType = "";
            wh.car.DBWhTR = 119;
            wh.car.TrimBadging = "PURE";
            wh.UpdateEfficiency();

            Assert.AreEqual("Lucid Air PURE 2025", wh.car.ModelName);
            Assert.AreEqual(0.119, wh.car.WhTR);
        }

        [TestMethod]
        public void Car_Lucid_Air_TOURING()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            MemoryCache.Default.Remove("GetAvgMaxRage_0");
            MemoryCache.Default.Add("GetAvgMaxRage_0", 684, DateTime.Now.AddMinutes(1));
            wh.car.Vin = "50EA1TEA2PAXXXXXX";
            wh.car.CarType = "LUCID";
            wh.car.CarSpecialType = "";
            wh.car.DBWhTR = 134;
            wh.car.TrimBadging = "TOURING";
            wh.UpdateEfficiency();

            Assert.AreEqual("Lucid Air TOURING", wh.car.ModelName);
            Assert.AreEqual(0.134, wh.car.WhTR);
        }

        [TestMethod]
        public void VersionCheck()
        {
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.0", Tools.UpdateType.all));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.1", Tools.UpdateType.all));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.1", "1.0.0.0", Tools.UpdateType.all));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.0", Tools.UpdateType.stable));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.1", Tools.UpdateType.stable));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.1.0", Tools.UpdateType.stable));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.1.0.0", Tools.UpdateType.stable));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.2.3.4", Tools.UpdateType.stable));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.0.0.1", Tools.UpdateType.stable));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.0.0.0", Tools.UpdateType.stable));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.1.0.0", Tools.UpdateType.stable));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.1", "1.0.0.0", Tools.UpdateType.stable));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.0", Tools.UpdateType.none));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.1", Tools.UpdateType.none));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.1", "1.0.0.0", Tools.UpdateType.none));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.1.0.0", Tools.UpdateType.none));

            // None is now the same as stable
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.0.1", Tools.UpdateType.none));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.0.1.0", Tools.UpdateType.none));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.1.0.0", Tools.UpdateType.none));
            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "1.2.3.4", Tools.UpdateType.none));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.0.0.1", Tools.UpdateType.none));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.0.0.0", Tools.UpdateType.none));
            Assert.IsTrue(UpdateTeslalogger.UpdateNeeded("1.0.0.0", "2.1.0.0", Tools.UpdateType.none));

            Assert.IsFalse(UpdateTeslalogger.UpdateNeeded("1.0.0.1", "1.0.0.0", Tools.UpdateType.none));
        }

        private static string GetDashboardPath(string folder, string file)
        {
            string path = GetDashboardPathIfExists(folder, file);
            if (path == null)
                throw new System.IO.FileNotFoundException("Dashboard not found: " + folder + "/" + file);
            return path;
        }

        private static string GetDashboardPathIfExists(string folder, string file)
        {
            // works from both bin\Debug (legacy) and bin\Debug\net8.0 (net8) output directories
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string candidate = System.IO.Path.Combine(dir, "TeslaLogger", folder, file);
                if (System.IO.File.Exists(candidate))
                    return candidate;
                dir = System.IO.Path.GetDirectoryName(dir);
            }
            return null;
        }

        private static string GetLanguageFilePath(string language)
        {
            string dir = AppContext.BaseDirectory;
            for (int i = 0; i < 6 && dir != null; i++)
            {
                string candidate = System.IO.Path.Combine(dir, "TeslaLogger", "bin", "language-" + language + ".txt");
                if (System.IO.File.Exists(candidate))
                    return candidate;
                dir = System.IO.Path.GetDirectoryName(dir);
            }
            throw new System.IO.FileNotFoundException("Language file not found: language-" + language + ".txt");
        }

        [TestMethod]
        public void ParseDashboard()
        {
            string dashboard = System.IO.File.ReadAllText(GetDashboardPath("Grafana", "Verbrauch.json"));
            string title, uid, link;
            UpdateTeslalogger.GrafanaGetTitleAndLink(dashboard, "http://raspberry:3000/", out title, out uid, out link);
            Assert.AreEqual("Verbrauch", title);
            Assert.AreEqual("zm7wN6Zgz", uid);
            Assert.AreEqual("http://raspberry:3000/d/zm7wN6Zgz/Verbrauch", link);
        }

        [TestMethod]
        public void UpdateDefaultCar()
        {
            string dashboard = System.IO.File.ReadAllText(GetDashboardPath("Grafana", "Verbrauch.json"));
            dashboard = UpdateTeslalogger.UpdateDefaultCar(dashboard, "BATmobil", "2", "Fahrzeug");

            Assert.IsTrue(dashboard.Contains("\"text\": \"BATmobil\","));
            Assert.IsTrue(dashboard.Contains("\"label\": \"Fahrzeug\","));


            dashboard = System.IO.File.ReadAllText(GetDashboardPath("Grafana", "Trip.json"));
            dashboard = UpdateTeslalogger.UpdateDefaultCar(dashboard, "BATmobil", "2", "Fahrzeug");

            Assert.IsTrue(dashboard.Contains("\"text\": \"BATmobil\","));
            Assert.IsTrue(dashboard.Contains("\"label\": \"Fahrzeug\","));

            // new dashboards (Grafana 13) already have a value set
            dashboard = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "Verbrauch.json"));
            dashboard = UpdateTeslalogger.UpdateDefaultCar(dashboard, "BATmobil", "2", "Fahrzeug");

            Assert.IsTrue(dashboard.Contains("\"text\": \"BATmobil\","));
            Assert.IsFalse(dashboard.Contains("\"text\": \"Tessi\""));
            Assert.IsTrue(dashboard.Contains("\"label\": \"Fahrzeug\","));

            // multi select variable with array values
            dashboard = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "Visited.json"));
            dashboard = UpdateTeslalogger.UpdateDefaultCar(dashboard, "BATmobil", "2", "Fahrzeug");

            JToken car = GetCarVariable(dashboard);
            Assert.IsNotNull(car);
            Assert.AreEqual("BATmobil", ((JArray)car["current"]["text"])[0].Value<string>());
            Assert.AreEqual("2", ((JArray)car["current"]["value"])[0].Value<string>());

            // includeAll variable keeps "All" as default (no single car selected)
            string allCars = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "Trip Top Destinations.json"));
            Assert.AreEqual(allCars, UpdateTeslalogger.UpdateDefaultCar(allCars, "BATmobil", "2", "Fahrzeug"));

            // dashboard without a car variable stays untouched
            string noCar = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "km Stand.json"));
            Assert.AreEqual(noCar, UpdateTeslalogger.UpdateDefaultCar(noCar, "BATmobil", "2", "Fahrzeug"));
        }

        [TestMethod]
        public void SpeedAndTemperatureDashboard()
        {
            string dashboard = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "Speed and Temperature.json"));

            // datasource uid is exchanged for the Raspberry Pi installation
            dashboard = UpdateTeslalogger.UpdateDatasourceUID(dashboard, "000000001");
            Assert.IsTrue(dashboard.Contains("\"uid\": \"000000001\""));
            Assert.IsFalse(dashboard.Contains("PC0C98BF192F75B00"));

            // default car and translated car label
            dashboard = UpdateTeslalogger.UpdateDefaultCar(dashboard, "BATmobil", "2", "Fahrzeug");
            Assert.IsTrue(dashboard.Contains("\"text\": \"BATmobil\""));
            Assert.IsTrue(dashboard.Contains("\"label\": \"Fahrzeug\""));

            // still valid JSON with title and uid for the admin panel dashboard links
            string title, uid, link;
            UpdateTeslalogger.GrafanaGetTitleAndLink(dashboard, "http://raspberry:3000/", out title, out uid, out link);
            Assert.AreEqual("Geschwindigkeit und Temperatur", title);
            Assert.AreEqual("SpeedTemp22", uid);

            // the old Speed Consumption dashboard was replaced by this one and must not be
            // shipped for Grafana 13 any more (UpdateGrafana deletes it on existing installs)
            Assert.IsNull(GetDashboardPathIfExists("GrafanaDashboards13", "Speed Consumption.json"),
                "GrafanaDashboards13/Speed Consumption.json must be deleted, it is replaced by Speed and Temperature.json");
        }

        [TestMethod]
        public void SpeedAndTemperatureDashboardTranslations()
        {
            // the dashboard source text is German and gets translated for language != de,
            // every key used by the "Speed and Temperature.json" branch of UpdateGrafana
            // must exist in every language file
            string[] keys = {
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
            };

            string dashboard = System.IO.File.ReadAllText(GetDashboardPath("GrafanaDashboards13", "Speed and Temperature.json"));

            // every key is actually present in the dashboard (as a quoted JSON/SQL string).
            // mi variants are generated by the mile branch of UpdateGrafana, they are
            // covered by the unit conversion anchors below instead.
            foreach (string key in keys)
            {
                if (key.Contains("mi]") || key.Contains("(1-10 mi)") || key.Contains("(> 20 mi)"))
                    continue;
                Assert.IsTrue(dashboard.Contains("\"" + key + "\"") || dashboard.Contains("'" + key + "'"),
                    "key is not used in the dashboard: " + key);
            }

            // every key has a translation in every language file
            string[] languages = { "cn", "da", "de", "en", "es", "fr", "it", "nl", "no", "pl", "pt", "ru", "sv", "ta", "tr" };
            foreach (string language in languages)
            {
                string content = System.IO.File.ReadAllText(GetLanguageFilePath(language));
                foreach (string key in keys)
                    // "\n" + key matches both LF (the endings git stores these files with) and CRLF
                    Assert.IsTrue(content.Contains("\n" + key + "=") || content.StartsWith(key + "="),
                        language + ": key is missing in language-" + language + ".txt: " + key);
            }

            // the English replacement produces valid JSON again.
            // the dictionary is read from TeslaLogger/bin directly: GetLanguageDictionary
            // resolves its path relative to the app's bin\Debug\net8.0 output, which does
            // not exist for the unit test host process.
            Dictionary<string, string> dictLanguage = new Dictionary<string, string>();
            foreach (string line in System.IO.File.ReadAllLines(GetLanguageFilePath("en")))
            {
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal) || !line.Contains("="))
                    continue;
                int pos = line.IndexOf('=');
                string key = line.Substring(0, pos).Trim();
                string value = line.Substring(pos + 1);
                if (value.StartsWith("\"", StringComparison.Ordinal) && value.EndsWith("\"", StringComparison.Ordinal))
                    value = value.Substring(1, value.Length - 2);
                value = value.Replace("\"_QQ_\"", "\"");
                if (!dictLanguage.ContainsKey(key) && value.Trim().Length > 0)
                    dictLanguage.Add(key, value);
            }
            Assert.IsTrue(dictLanguage.ContainsKey("Geschwindigkeit und Temperatur"), "en dictionary does not contain the dashboard title");
            string translated = UpdateTeslalogger.ReplaceTitleTag(dashboard, "Geschwindigkeit und Temperatur", dictLanguage);
            translated = UpdateTeslalogger.ReplaceValuesTags(translated, dictLanguage);
            translated = UpdateTeslalogger.ReplaceLanguageTags(translated, keys, dictLanguage, true);
            Assert.IsTrue(translated.Contains("\"title\": \"Speed and Temperature\""));
            Assert.IsTrue(translated.Contains("Short trips (1-10 km)"));
            JObject.Parse(translated); // must still be valid JSON

            // unit conversion anchors of the fahrenheit and mile branches (UpdateGrafana)
            // must exist unchanged in the dashboard file
            string[] anchors = {
                "AVG(p.outside_temp/($temperature_step*1.0))",
                "ROUND(outside_temp_avg/($temperature_step*1.0))",
                "AVG(outside_temp_avg) AS temperature",
                "\"unit\": \"celsius\"",
                "CASE WHEN p.speed >= 75 THEN (p.power/1.35962)*(ROUND(p.speed/($speed_step*1.0))*$speed_step/p.speed) ELSE p.power/1.35962 END AS power",
                "ROUND(p.speed/($speed_step*1.0))*$speed_step AS speed",
                "km_diff BETWEEN 1 AND 10",
                "km_diff > 20",
                "velocitykmh",
                "lengthkm",
                "axisSoftMax\": 30",
                "Temperatur [km]",
                "[kWh/100km]",
                "\"min\": -25",
                "\"max\": 35"
            };
            foreach (string anchor in anchors)
                Assert.IsTrue(dashboard.Contains(anchor), "unit conversion anchor missing in dashboard: " + anchor);
        }

        private static JToken GetCarVariable(string dashboard)
        {
            JArray list = (JArray)JObject.Parse(dashboard).SelectToken("templating.list");
            return list.FirstOrDefault((JToken t) => t["name"]?.Value<string>() == "Car");
        }

        [TestMethod]
        public void UpdateDatasource()
        {
            var dashboard = System.IO.File.ReadAllText(GetDashboardPath("Grafana", "Trip.json"));
            dashboard = UpdateTeslalogger.UpdateDatasourceUID(dashboard, "000000001");

            Assert.IsTrue(dashboard.Contains("\"uid\": \"000000001\""));
        }

        [TestMethod]
        public void POI()
        {
            var geofence = Geofence.GetInstance();

            var a = geofence.GetPOI(48.456708, 10.029897);
            Assert.AreEqual(a.name, "⚡⚡⚡ Supercharger-V3 DE-Ulm");

            a = geofence.GetPOI(48.456616, 10.030200);
            Assert.AreEqual(a.name, "⚡⚡⚡ Supercharger-V3 DE-Ulm");

            a = geofence.GetPOI(48.456790, 10.030014);
            Assert.AreEqual(a.name, "⚡⚡⚡ Supercharger-V3 DE-Ulm");

            a = geofence.GetPOI(48.456691, 10.030241);
            Assert.AreEqual(a.name, "⚡⚡⚡ Supercharger-V3 DE-Ulm");

            a = geofence.GetPOI(48.456888, 10.029635);
            Assert.AreEqual(a.name, "EnBW DE-Rasthof Seligweiler");
        }

        [TestMethod]
        public void UpdateLanguage()
        {
            Dictionary<string, string> dictLanguage = UpdateTeslalogger.GetLanguageDictionary("ru");

            string s = System.IO.File.ReadAllText("../../../TeslaLogger/Grafana/Verbrauchsstatstik.json");
            s = UpdateTeslalogger.ReplaceTitleTag(s, "Verbrauchsstatistik", dictLanguage);
            s = UpdateTeslalogger.ReplaceLanguageTags(s, new string[] {
                                    "km Stand [km]","mi Stand [mi]","Verbrauch Monatsmittel [kWh]","Außentemperatur Monatsmittel [°C]","Außentemperatur Monatsmittel [°F]","Verbrauch Tagesmittel [kWh]","Außentemperatur Tagesmittel [°C]", "Außentemperatur Tagesmittel [°F]"
                                }, dictLanguage, true);

            Assert.IsFalse(s.Contains("km Stand [km]"));

        }

        [TestMethod]
        public void UpdateLanguageNewTable()
        {
            Dictionary<string, string> dictLanguage = UpdateTeslalogger.GetLanguageDictionary("ru");

            string s = System.IO.File.ReadAllText("../../../TeslaLogger/Grafana/Trip.json");
            s = UpdateTeslalogger.ReplaceValuesTags(s, dictLanguage);
            Assert.IsFalse(s.Contains("Start Adresse"));
        }

        [TestMethod]
        public void AllowUnsignedPlugins()
        {
            UpdateTeslalogger.AllowUnsignedPlugins("../../grafana.ini", false);
        }


        [TestMethod]
        public void CreateAuthTokenFromRefreshToken()
        {
            /*
            DBHelper.ExecuteSQLQuery("update cars set tesla_token = '', tesla_token_expire='2020-01-01' where id = 1");
            
            Thread t = new Thread(() => Program.GetAllCars());
            t.Start();

            for (int x = 0; x < 300; x++)
            {
                string tt = DBHelper.ExecuteSQLScalar("Select tesla_token from cars where id=1").ToString();
                if (tt.Length > 10)
                {
                    t.Abort();
                    return;
                }

                System.Threading.Thread.Sleep(1000);
            }

            t.Abort();

            Assert.Fail("could not get Auth Token from Refresh Token!");
            */
        }

        [TestMethod]
        public void CreateAuthTokenWithoutRefreshToken()
        {
            /*
            DBHelper.ExecuteSQLQuery("update cars set tesla_token = '', refresh_token = '', tesla_token_expire='2020-01-01' where id = 1");

            Thread t = new Thread(() => Program.GetAllCars());
            t.Start();

            for (int x = 0; x < 300; x++)
            {
                string tt = DBHelper.ExecuteSQLScalar("Select tesla_token from cars where id=1").ToString();
                if (tt.Length > 10)
                {
                    t.Abort();
                    return;
                }

                System.Threading.Thread.Sleep(1000);
            }

            t.Abort();

            Assert.Fail("could not get Auth Token from Refresh Token!");
            */
        }

        [TestMethod]
        public void SendDataToAbetterrouteplanner()
        {
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            long ts = Tools.ToUnixTime(DateTime.Now) / 1000;

            wh.SendDataToAbetterrouteplannerAsync(ts, 55, 0, false, 0, 0, 0).Wait();
        }

        [TestMethod]
        public void UpdateApacheConfig()
        {
            var temp = UpdateTeslalogger.UpdateApacheConfig("../../apache2.conf", false);
            var expected = System.IO.File.ReadAllText("../../apache2-ready.conf");
            Assert.AreEqual(expected, temp);
        }

        [TestMethod]
        public void UpdateApacheConfigUnchanged()
        {
            var temp = UpdateTeslalogger.UpdateApacheConfig("../../apache2-ready.conf", false);
            var expected = System.IO.File.ReadAllText("../../apache2-ready.conf");
            Assert.AreEqual(expected, temp);
        }

        [TestMethod]
        public void Srtm()
        {
            string path = "srtmcache";
            if (System.IO.Directory.Exists(path))
                System.IO.Directory.Delete(path, true);

            System.IO.Directory.CreateDirectory(path);

            var srtmData = new SRTMData(path);

            // get elevations for some locations
            int? elevation = srtmData.GetElevation(47.267222, 11.392778);
            Console.WriteLine("Elevation of Innsbruck: {0}m", elevation);
            Assert.AreEqual(584, elevation);

            elevation = srtmData.GetElevation(-16.5, -68.15);
            Console.WriteLine("Elevation of La Paz: {0}m", elevation);
            Assert.AreEqual(3782, elevation);

            elevation = srtmData.GetElevation(27.702983735525862f, 85.2978515625f);
            Console.WriteLine("Elevation of Kathmandu {0}m", elevation);
            Assert.AreEqual(1312, elevation);

            elevation = srtmData.GetElevation(21.030673628606102f, 105.853271484375f);
            Console.WriteLine("Elevation of Ha Noi {0}m", elevation);
            Assert.AreEqual(14, elevation);
        }

        // [TestMethod]
        public void CheckJsonString()
        {
            string resultContent = System.IO.File.ReadAllText("../../CheckJsonString.txt");
            object jsonResult = JsonConvert.DeserializeObject(resultContent);
            Assert.IsNotNull(jsonResult);
        }

        // [TestMethod]
        public void CheckExportColumn()
        {
            ShareData.UpdateDataTable("chargingstate");
        }

        // [TestMethod]
        public void GeocacheBasic()
        {
            GeocodeCache.useGeocodeCache = false;

            // xx GeocodeCache.ClearCache();
            GeocodeCache.Insert(10, 20, "Test");
            string temp = GeocodeCache.Search(10, 20);
            Assert.AreEqual("Test", temp);
            temp = GeocodeCache.Search(11, 20);
            Assert.IsNull(temp);

            GeocodeCache.Insert(10, 20, "Test");
            temp = GeocodeCache.Search(10, 20);
            Assert.AreEqual("Test", temp);

            // xx GeocodeCache.ClearCache();
        }

        [TestMethod]
        public void TeslaApiVehicles1()
        {
            var json = System.IO.File.ReadAllText("../../TeslaApiVehicles.txt");
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJSA7E21JF230000", "", null, false);
            var t = new TeslaAPIState(c);
            t.ParseAPI(json, "vehicles");

            t.GetString("vin", out string vin);
            Assert.AreEqual("5YJSA7E21JF230000", vin);

            t.GetString("state", out string state);
            Assert.AreEqual("online", state);

            t.GetBool("in_service", out bool in_service);
            Assert.AreEqual(false, in_service);

            t.GetString("id", out string id);
            Assert.AreEqual("1492932463490000", id);

            t.GetString("vehicle_id", out string vehicle_id);
            Assert.AreEqual("163110000", vehicle_id);

            t.GetString("display_name", out string display_name);
            Assert.AreEqual("Teslarossa", display_name);

        }

        [TestMethod]
        public void TeslaApiVehicles2()
        {
            var json = System.IO.File.ReadAllText("../../TeslaApiVehicles.txt");
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "5YJ3E7EA3LF760000", "", null, false);
            var t = new TeslaAPIState(c);
            t.ParseAPI(json, "vehicles");

            t.GetString("vin", out string vin);
            Assert.AreEqual("5YJ3E7EA3LF760000", vin);

            t.GetString("state", out string state);
            Assert.AreEqual("asleep", state);

            t.GetBool("in_service", out bool in_service);
            Assert.AreEqual(false, in_service);

            t.GetString("id", out string id);
            Assert.AreEqual("1492932263280000", id);

            t.GetString("vehicle_id", out string vehicle_id);
            Assert.AreEqual("95020000", vehicle_id);

            t.GetString("display_name", out string display_name);
            Assert.AreEqual("Tessi", display_name);

        }

        [TestMethod]
        public void TeslaApiVehiclesEmpty()
        {
            var json = "{\"response\":[],\"Count\":0}";
            Car c = new Car(1, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            var t = new TeslaAPIState(c);
            var ret = t.ParseAPI(json, "vehicles");

            Assert.IsFalse(ret);
        }

        // [TestMethod] file is outdated
        public void TeslaApiUpdateAvailable()
        {
            var json = System.IO.File.ReadAllText("../../vehicle_state_with_update_available.txt");
            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            var t = new TeslaAPIState(c);
            t.ParseAPI(json, "vehicle_state");

            t.GetString("software_update.status", out string status);
            Assert.AreEqual("available", status);

            t.GetInt("software_update.download_perc", out int download_perc);
            Assert.AreEqual(100, download_perc);

            t.GetInt("software_update.expected_duration_sec", out int expected_duration_sec);
            Assert.AreEqual(1500, expected_duration_sec);

            t.GetInt("software_update.install_perc", out int install_perc);
            Assert.AreEqual(10, install_perc);

            t.GetString("software_update.version", out string version);
            Assert.AreEqual("2022.4.5.3", version);
        }

        [TestMethod]
        public void TestEncryption()
        {
            var body = "hfsdohfoiHZIOUzhhr9083urhf983u4z098ZH)(/z0ß98zhgo8/ZT9ßp8uzh)PO(/Z noifjn398ru039euoiH)(Pzru9p83u4rjoifhnejj09f8u3094rj3f9843ur09ujoi";
            var pass = "27dbeab3-1574-4bad-a7b5-d7dadb0de2d1";
            var wrongPass = "hjiodgfodfgj";

            string encrypted = StringCipher.Encrypt(body, pass);
            string decrypted = StringCipher.Decrypt(encrypted, pass);

            Assert.AreEqual(body, decrypted);
            Assert.AreNotEqual(body, encrypted);

            var expectedExceptionCatched = false;

            try
            {
                string decryptedWrong = StringCipher.Decrypt(encrypted, wrongPass);
                Assert.Fail("Should throw an exception");
            }
            catch (CryptographicException ex)
            {
                expectedExceptionCatched = true;
                System.Diagnostics.Debug.WriteLine("Expected CryptographicException catched");
            }

            if (!expectedExceptionCatched)
                Assert.Fail("Expected CryptographicException not thrown");
        }

        /*
        [TestMethod]
        public void RefreshAuthTokenFromRefrehToken()
        {
            // ServicePointManager.SecurityProtocol = SecurityProtocolType.Ssl3 | SecurityProtocolType.Tls | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls12;

            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "ffffffff", null);

            c.CarInDB = 1;
            c.webhelper.UpdateTeslaTokenFromRefreshToken();
        }
        */

        // [TestMethod]
        public void TestAuthTesla()
        {
            TeslaAuth t = new TeslaAuth();
            var url = t.GetLoginUrlForBrowser();
            string newurl = "https://auth.tesla.com/void/callback?code=1c0939d1421cd504cca7405b76c92b25fb6b2419e88e2231b568c70e7671&state=xqXt8LsGQle0UximPatd&issuer=https%3A%2F%2Fauth.tesla.com%2Foauth2%2Fv3";
            var tokens = t.GetTokenAfterLoginAsync(newurl).Result;
        }

        [TestMethod]
        public void SleepRateLimit()
        {
            DateTime startOfDay = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, 0, 0 ,0, DateTimeKind.Utc);
            int s = Tools.CalculateSleepSeconds(300, 0, startOfDay);
            Assert.AreEqual(s, 288);

            DateTime oneHourRemaining = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, 23, 0, 0, DateTimeKind.Utc);
            int s2 = Tools.CalculateSleepSeconds(300, 100, oneHourRemaining);
            Assert.AreEqual(s2, 18);

            DateTime fiveMinuteRemaining = new DateTime(DateTime.Now.Year, DateTime.Now.Month, DateTime.Now.Day, 23, 55, 0, DateTimeKind.Utc);

            int s3 = Tools.CalculateSleepSeconds(300, 0, fiveMinuteRemaining);
            Assert.AreEqual(s2, 18);
        }

        [TestMethod]
        public void ParsePackCurrent()
        {
            string data =
                "{\"data\":[{\"key\":\"PackCurrent\",\"value\":{\"stringValue\":\"121.900\"}},{\"key\":\"ChargeState\",\"value\":{\"stringValue\":\"Idle\"}},{\"key\":\"FastChargerPresent\",\"value\":{\"stringValue\":\"true\"}}],\"createdAt\":\"2024-07-07T15:11:05.839516023Z\",\"vin\":\"5YJ3E7EA3LF123456\"}";
            dynamic j = JsonConvert.DeserializeObject(data);
            dynamic jData = j["data"];

            Car c = new Car(0, "", "", 0, "", DateTime.Now, "", "", "", "", "", "", "", null, false);
            WebHelper wh = c.webhelper;

            TelemetryParser f = new TelemetryParser(c);
            double? current = f.PackCurrent(jData, DateTime.Now);
            Assert.AreEqual(current, 121.9d);

        }

        [TestMethod]
        public void IsInUnitTest()
        {
            var inTest = Tools.IsUnitTest();
            Assert.IsTrue(inTest, "Should detect that we are in unit test");
        }

        [TestMethod]
        public void TestJWT1()
        {
            string token = "eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCIsImtpZCI6InFEc3NoM2FTV0cyT05YTTdLMzFWV0VVRW5BNCJ9.eyJpc3MiOiJodHRwczovL2F1dGgudGVzbGEuY29tL29hdXRoMi92My9udHMiLCJhenAiOiI5MWQ0ZGEyYTM0NjgtNGI4MS1hZGJhLWQyYjI3MWJlZGZhMiIsInN1YiI6ImVhZTU4YzE4LWRiODEtNGZhZC05NDU2LTJiZDJhOWYyZjg0MCIsImF1ZCI6WyJodHRwczovL2ZsZWV0LWFwaS5wcmQubmEudm4uY2xvdWQudGVzbGEuY29tIiwiaHR0cHM6Ly9mbGVldC1hcGkucHJkLmV1LnZuLmNsb3VkLnRlc2xhLmNvbSIsImh0dHBzOi8vYXV0aC50ZXNsYS5jb20vb2F1dGgyL3YzL3VzZXJpbmZvIl0sInNjcCI6WyJvZmZsaW5lX2FjY2VzcyIsIm9wZW5pZCIsInVzZXJfZGF0YSIsInZlaGljbGVfZGV2aWNlX2RhdGEiLCJ2ZWhpY2xlX2NtZHMiLCJ2ZWhpY2xlX2NoYXJnaW5nX2NtZHMiXSwiYW1yIjpbInB3ZCIsIm1mYSIsIm90cCJdLCJleHAiOjE3MzgwNzA4ODQsImlhdCI6MTczODA0MjA4NCwib3VfY29kZSI6IkVVIiwibG9jYWxlIjoiZGEtREsiLCJhY2NvdW50X3R5cGUiOiJidXNpbmVzcyIsIm9wZW5fc291cmNlIjpudWxsLCJhY2NvdW50X2lkIjoiNGZjZTM3OWMtMmU0NS00Y2Y0LTkwYmMtNDZhMzE5MTZkZDE0IiwiYXV0aF90aW1lIjoxNzM4MDQyMDg0LCJub25jZSI6bnVsbH0.XXXXXXXXXXXXXX";
            WebHelper.CheckJWT(token, out bool vehicle_location, out bool offline_access);
            Assert.IsFalse(vehicle_location);
            Assert.IsTrue(offline_access);
        }
        // https://github.com/bassmaster187/TeslaLogger/issues/1792
        // The token refresh used to run inside the lock of GetHttpClientTeslaAPI() and SetNewAccessToken()
        // waited for IsOnlineAsync().Result. IsOnlineAsync() continues on another thread and calls back into
        // GetHttpClientTeslaAPI(), so both threads waited for each other and the car was not logged any more
        // until a restart. The test keeps the two calls from slipping back in.
        [TestMethod]
        public void TokenRefreshDoesNotBlockTheTeslaApiOfTheCar()
        {
            string dir = AppContext.BaseDirectory;
            string source = null;
            for (int i = 0; i < 6 && source == null; i++)
            {
                string candidate = System.IO.Path.Combine(dir, "TeslaLogger", "WebHelper.cs");
                if (System.IO.File.Exists(candidate))
                    source = System.IO.File.ReadAllText(candidate);
                else
                    dir = System.IO.Path.GetDirectoryName(dir);
            }
            Assert.IsNotNull(source, "WebHelper.cs not found");

            string signature = "HttpClient GetHttpClientTeslaAPI()";
            int pos = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.IsTrue(pos >= 0, signature + " not found");

            string before = source.Substring(Math.Max(0, pos - 120), Math.Min(120, pos));
            Assert.IsFalse(before.Contains("[MethodImpl(MethodImplOptions.Synchronized)]"),
                "GetHttpClientTeslaAPI() must not lock the whole WebHelper instance, the token refresh would run inside that lock");

            string getHttpClientTeslaAPI = GetMethodSource(source, signature);
            Assert.IsFalse(getHttpClientTeslaAPI.Contains("UpdateTeslaTokenFromRefreshToken()"),
                "GetHttpClientTeslaAPI() must not refresh the token itself, CheckRefreshToken() also moves nextTeslaTokenFromRefreshToken forward");
            Assert.IsTrue(getHttpClientTeslaAPI.Contains("CheckRefreshToken()"),
                "GetHttpClientTeslaAPI() must keep refreshing the token through CheckRefreshToken()");

            string setNewAccessToken = GetMethodSource(source, "void SetNewAccessToken(string access_token)");
            Assert.IsFalse(setNewAccessToken.Contains(".Result") || setNewAccessToken.Contains(".Wait()") || setNewAccessToken.Contains("GetAwaiter()"),
                "SetNewAccessToken() must not wait for IsOnlineAsync(), that blocks the thread which holds the api lock of the car");

            string checkRefreshToken = GetMethodSource(source, "internal virtual void CheckRefreshToken()");
            int marker = FindAssignment(checkRefreshToken, "nextTeslaTokenFromRefreshToken");
            int claim = checkRefreshToken.IndexOf("lock (", StringComparison.Ordinal);
            int refresh = checkRefreshToken.IndexOf("UpdateTeslaTokenFromRefreshToken()", StringComparison.Ordinal);
            Assert.IsTrue(marker >= 0, "CheckRefreshToken() must move nextTeslaTokenFromRefreshToken forward, otherwise every api call retries the refresh");
            Assert.IsTrue(claim >= 0, "CheckRefreshToken() must give the refresh to only one thread, two refreshes invalidate the rotated refresh_token");
            Assert.IsTrue(refresh >= 0, "CheckRefreshToken() must refresh the token, GetHttpClientTeslaAPI() relies on it");

            int claimEnd = FindBlockEnd(checkRefreshToken, claim);
            Assert.IsTrue(marker > claim && marker < claimEnd,
                "CheckRefreshToken() must move nextTeslaTokenFromRefreshToken forward inside the lock, otherwise two threads claim the refresh at the same time");
            Assert.IsTrue(refresh < claim || refresh > claimEnd,
                "CheckRefreshToken() must not call UpdateTeslaTokenFromRefreshToken() inside the lock, no api call of the car may wait for the network call");

            // a http client lives longer than the token: no member client may cache the token in
            // DefaultRequestHeaders, it is out of date with every refresh
            Assert.IsFalse(source.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                    .Any(line => !line.TrimStart().StartsWith("//")
                        && line.Contains("httpClient") && line.Contains(".DefaultRequestHeaders.Add(\"Authorization\"")),
                "the Authorization header of a long lived http client must be set per request, not as default header");
        }

        private static string GetMethodSource(string source, string signature)
        {
            int start = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.IsTrue(start >= 0, signature + " not found");

            string body = source.Substring(start, FindBlockEnd(source, start) - start + 1);

            // comments explain the issue, they must not be counted as code
            string[] lines = body.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            return string.Join("\n", lines.Where(line => !line.TrimStart().StartsWith("//")));
        }

        // closing brace of the block that starts after 'from', so calls can be checked for being inside or outside
        private static int FindBlockEnd(string code, int from)
        {
            int open = code.IndexOf('{', from);
            Assert.IsTrue(open >= 0, "no block found after position " + from);

            int depth = 0;
            for (int i = open; i < code.Length; i++)
            {
                if (code[i] == '{')
                    depth++;
                else if (code[i] == '}' && --depth == 0)
                    return i;
            }

            Assert.Fail("no closing brace found after position " + from);
            return -1;
        }

        // position of 'variable = ...', reads like 'variable <' or 'variable ==' do not count
        private static int FindAssignment(string code, string variable)
        {
            for (int pos = code.IndexOf(variable, StringComparison.Ordinal); pos >= 0; pos = code.IndexOf(variable, pos + 1, StringComparison.Ordinal))
            {
                int i = pos + variable.Length;
                while (i < code.Length && char.IsWhiteSpace(code[i]))
                    i++;

                if (i < code.Length && code[i] == '=' && (i + 1 >= code.Length || code[i + 1] != '='))
                    return pos;
            }
            return -1;
        }

        [TestMethod]
        public void TestJWT2()
        {
            string token = "eyJhbGciOiJSUzI1NiIsInR5cCI6IkpXVCIsImtpZCI6InFEc3NoM2FTV0cyT05YTTdLMzFWV0VVRW5BNCJ9.eyJpc3MiOiJodHRwczovL2F1dGgudGVzbGEuY29tL29hdXRoMi92My9udHMiLCJhenAiOiI5MWQ0ZGEyYTM0NjgtNGI4MS1hZGJhLWQyYjI3MWJlZGZhMiIsInN1YiI6IjQ0ZjBjYTA5LTk0OGQtNDgxNy1hMWQ4LWMzNjM0YWY3MmNhYiIsImF1ZCI6WyJodHRwczovL2ZsZWV0LWFwaS5wcmQubmEudm4uY2xvdWQudGVzbGEuY29tIiwiaHR0cHM6Ly9mbGVldC1hcGkucHJkLmV1LnZuLmNsb3VkLnRlc2xhLmNvbSIsImh0dHBzOi8vYXV0aC50ZXNsYS5jb20vb2F1dGgyL3YzL3VzZXJpbmZvIl0sInNjcCI6WyJ1c2VyX2RhdGEiLCJ2ZWhpY2xlX2RldmljZV9kYXRhIiwidmVoaWNsZV9sb2NhdGlvbiIsInZlaGljbGVfY21kcyIsInZlaGljbGVfY2hhcmdpbmdfY21kcyIsIm9mZmxpbmVfYWNjZXNzIiwib3BlbmlkIl0sImFtciI6WyJwd2QiXSwiZXhwIjoxNzM4MDgxMzIzLCJpYXQiOjE3MzgwNTI1MjMsIm91X2NvZGUiOiJFVSIsImxvY2FsZSI6ImRlLURFIiwiYWNjb3VudF90eXBlIjoiYnVzaW5lc3MiLCJvcGVuX3NvdXJjZSI6bnVsbCwiYWNjb3VudF9pZCI6IjRmY2UzNzljLTJlNDUtNGNmNC05MGJjLTQ2YTMxOTE2ZGQxNCIsImF1dGhfdGltZSI6MTczODA1MjUyMywibm9uY2UiOm51bGx9.XXXXXXXXXX";
            WebHelper.CheckJWT(token, out bool vehicle_location, out bool offline_access);
            Assert.IsTrue(vehicle_location);
            Assert.IsTrue(offline_access);
        }
    }
}
