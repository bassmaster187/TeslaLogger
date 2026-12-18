using System;
using TeslaLogger;

namespace TeslaLoggerNET8.Mercedes
{
    /// <summary>
    /// Mercedes-Benz vehicle polled through the mbapi2020 standalone daemon
    /// (see MercedesDaemon). Like Lucid there is no Tesla Fleet Telemetry.
    /// </summary>
    internal class MercedesCar : Car
    {
        public MercedesCar(int CarInDB, string TeslaName, string TeslaPasswort, int CarInAccount, string TeslaToken, DateTime TeslaTokenExpire, string ModelName, string cartype, string carspecialtype, string cartrimbadging, string displayname, string vin, string TaskerHash, double? WhTR, bool fleetAPI, TeslaState currentState = TeslaState.Start, string wheel_type = "")
            : base(CarInDB, TeslaName, TeslaPasswort, CarInAccount, TeslaToken, TeslaTokenExpire, ModelName, cartype, carspecialtype, cartrimbadging, displayname, vin, TaskerHash, WhTR, fleetAPI, currentState, wheel_type)
        {
            Program.SuspendAPIMinutes = 0;
            SleepInStateSleep = 30000;
        }

        internal override bool SupportedByFleetTelemetry()
        {
            return false;
        }
    }
}
