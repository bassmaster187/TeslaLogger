<?PHP
require("tools.php");

$SleepTimeSpanStart = $_POST["SleepTimeSpanStart"];
echo($SleepTimeSpanStart);

$SleepTimeSpanEnd = $_POST["SleepTimeSpanEnd"];
echo($SleepTimeSpanEnd);

$SleepTimeSpanEnable = $_POST["SleepTimeSpanEnable"];
echo($SleepTimeSpanEnable);

$Display100pctEnable = $_POST["Display100pctEnable"];
echo($Display100pctEnable);

$ScanMyTesla = $_POST["ScanMyTesla"];
echo($ScanMyTesla);

$Language = $_POST["Language"];
$Power = $_POST["Power"];
$Temperature = $_POST["Temperature"];
$Length = $_POST["Length"];
$Pressure = $_POST["Pressure"];
$environmentAdminUrl = getenv("TESLALOGGER_URL_ADMIN");
$environmentGrafanaUrl = getenv("TESLALOGGER_URL_GRAFANA");
$URL_Admin = ($environmentAdminUrl !== false && trim($environmentAdminUrl) !== "") ? "" : $_POST["URL_Admin"];
$URL_Grafana = ($environmentGrafanaUrl !== false && trim($environmentGrafanaUrl) !== "") ? "" : $_POST["URL_Grafana"];
$HTTPPort = $_POST["HTTPPort"];
$ZoomLevel = $_POST["ZoomLevel"];
$update = $_POST["update"];
$Range = $_POST["Range"];
$defaultcar = $_POST["defaultcar"];
$defaultcarid = $_POST["defaultcarid"];


$j = array('SleepTimeSpanStart' => $SleepTimeSpanStart,
'SleepTimeSpanEnd' => $SleepTimeSpanEnd,
'SleepTimeSpanEnable' => $SleepTimeSpanEnable,
'Display100pctEnable' => $Display100pctEnable,
'Power' => $Power,
'Temperature' => $Temperature,
'Length' => $Length,
'Pressure' => $Pressure,
'Language' => $Language,
'URL_Admin' =>$URL_Admin,
'URL_Grafana' =>$URL_Grafana,
'HTTPPort' =>$HTTPPort,
'ZoomLevel' =>$ZoomLevel,
'ScanMyTesla' => $ScanMyTesla,
'update' => $update,
'Range' => $Range,
'defaultcar' => $defaultcar,
'defaultcarid' => $defaultcarid,
'StreamingPos' => $_POST["StreamingPos"]
);

// file_put_contents('/etc/teslalogger/settings.json', json_encode($j));

$url = GetTeslaloggerURL("writefile/settings.json");
$JSON = json_encode($j);

echo file_get_contents($url, false, stream_context_create([
    'http' => [
        'method' => 'POST',
        'user_agent' => 'PHP',
        'header'  => "Content-type: application/x-www-form-urlencoded\r\nContent-Length: ".strlen($JSON)."\r\n",
        'content' => $JSON
    ]    
]));


if ($_POST["ShareData"] == "true")
    setShareData(true);
else
    setShareData(false);

file_get_contents(GetTeslaloggerURL("admin/updategrafana"),0, stream_context_create(["http"=>["timeout"=>2]]));

// chmod('/etc/teslalogger/settings.json', 666);

?>
