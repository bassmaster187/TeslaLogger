<?PHP 

checkHTaccess();

function checkHTaccess()
{
    $htaccessPath = "/var/www/html/admin/.htaccess";
    $htpasswdPath = "/tmp/.htpasswd";

    if ((!file_exists($htaccessPath) || filesize($htaccessPath) == 0) && file_exists($htpasswdPath))
    {
        error_log("TeslaLogger: .htaccess file is empty but .htpasswd exists - recreating .htaccess");
        createHTAccess();
    }
}

function createHTAccess()
{

    // Create .htaccess content
    $htaccessContent = "AuthType Basic\n";
    $htaccessContent .= "AuthName \"TeslaLogger Admin Panel\"\n";
    $htaccessContent .= "AuthUserFile /tmp/.htpasswd\n";
    $htaccessContent .= "Require valid-user\n";

    // Try to write .htaccess file to admin directory
    $htaccessPath = "/var/www/html/admin/.htaccess";
    if (file_put_contents($htaccessPath, $htaccessContent) === false) {
        error_log("TeslaLogger: Failed to write .htaccess file to " . $htaccessPath);
        
        // If that fails, write to tmp and try to copy
        $tempHtaccessPath = "/tmp/.htaccess";
        file_put_contents($tempHtaccessPath, $htaccessContent);
        if (!copy($tempHtaccessPath, $htaccessPath)) {
            error_log("TeslaLogger: Failed to copy .htaccess file from " . $tempHtaccessPath . " to " . $htaccessPath . ". Check permissions on /var/www/html/admin/");
            throw new Exception("Could not write .htaccess file. Please check permissions on /var/www/html/admin/");
        } else {
            error_log("TeslaLogger: Successfully copied .htaccess file from temp location");
        }
    } else {
        error_log("TeslaLogger: Successfully created .htaccess file");
    }
}

function isRedirectDockerToHost()
{
    return file_exists("REDIRECTDOCKERTOHOST");
}

function isDocker()
{
    $dockerfile = "/tmp/teslalogger-DOCKER";
    return file_exists($dockerfile);
}

function isDockerNET8()
{
    $dockerfile = "/var/tmp/dockernet8";
    return file_exists($dockerfile);
}

function isRaspberryNET8()
{
    exec('ps aux | grep "dotnet TeslaLoggerNET8.dll" | grep -v grep', $out);
	if (strpos($out[0], 'dotnet TeslaLoggerNET8.dll') !== false)
        return true;
        
    return false;
}

function GetFileFromTeslaloggerAndWriteToTMP($filename)
{
    $url = GetTeslaloggerURL("getfile/$filename");
    $contenturl = @file_get_contents($url);
    if ($contenturl)
        file_put_contents("/tmp/$filename", $contenturl);
}

function GetFromTeslalogger($path)
{
    $url = GetTeslaloggerURL($path);
    $contenturl = @file_get_contents($url);
    return $contenturl;
}

function GetTeslaloggerHTTPPort()
{
    $port = 5000;

    if (file_exists("/tmp/settings.json"))
	{
		$content = file_get_contents("/tmp/settings.json");
		$j = json_decode($content);
		if (!empty($j->{"HTTPPort"})) 
            $port = $j->{"HTTPPort"};	
    }
    
    return $port;
}

function GetTeslaloggerURL($path)
{
    // This setting is consumed by PHP on the webserver, including its API proxy
    // endpoints. Browser-side code should continue to call the webserver itself.
    $configuredUrl = getenv("TESLALOGGER_API_URL");
    if ($configuredUrl !== false && trim($configuredUrl) !== "")
        return rtrim(trim($configuredUrl), "/") . "/" . ltrim($path, "/");

    $port = GetTeslaloggerHTTPPort();

    $url = "http://localhost:$port/";
    
    if (isRedirectDockerToHost())
        $url = "http://host.docker.internal:$port/";
    else if (isDocker())
        $url = "http://teslalogger:$port/";

    return $url.$path;
}

function isShareData()
{
    $prefix = "/etc/teslalogger/";
    if (isDocker())
        $prefix = "/tmp/";

    return file_exists($prefix."sharedata.txt");
}

function setShareData($share)
{
    $prefix = "/etc/teslalogger/";
    if (isDocker())
        $prefix = "/tmp/";

    if ($share)
    {
        file_put_contents($prefix."sharedata.txt","");
        if (file_exists($prefix."nosharedata.txt")) 
            unlink($prefix."nosharedata.txt");
    }
    else
    {
        file_put_contents($prefix."nosharedata.txt","");
        if (file_exists($prefix."sharedata.txt"))
            unlink($prefix."sharedata.txt");
    }
}

function JSONDatetoString($jsondate)
{
    if (empty($jsondate))
        return "";
        
    $ts = preg_replace( '/[^0-9]/', '', $jsondate);
    if (empty($ts))
        return "";
        
    $ts = intval($ts);
    $date = date("Y-m-d H:i:s", $ts / 1000);
    return $date;
}

function GrafanaVersion()
{
    // @ + short timeout: a not (yet) started Grafana must not block the page or
    // emit warnings (info.php is included inside a <script> tag - warnings would
    // break the whole admin page). Returns "?" when Grafana did not answer.
    $context = stream_context_create(["http" => ["timeout" => 5]]);
    $content = @file_get_contents("http://grafana:3000/api/health", false, $context);
    if ($content === false)
        return "?";
    $j = json_decode($content);
    if (!empty($j->{"version"})) 
        return $j->{"version"};	

    return "?";
}

// True only when Grafana actually answered with a version that is not current.
// "?" means Grafana is not (yet) reachable (e.g. still starting) - that alone
// must NOT trigger the "update docker-compose.yml" message: the message is only
// valid when an outdated compose file is really in use.
function GrafanaVersionIsOutdated()
{
    $version = GrafanaVersion();
    if ($version == "?" || $version == "10.0.1" || startsWith($version, "13."))
        return false;

    return true;
}

function DatasourceUpdated()
{
    $content = file_get_contents("/tmp/datasource-DOCKER");
    if (strpos($content, "secureJsonData:") > 0)
        return true;

    return false;
}

function DockerComposeIsLatest()
{
    if (!isDocker())
        return null;

    $result = GetFromTeslalogger("admin/dockercompose");
    if ($result == "latest")
        return true;
    if ($result == "old")
        return false;

    // unknown (not in docker / socket unreachable)
    return null;
}

function startsWith( $haystack, $needle ) {
    $length = strlen( $needle );
    return substr( $haystack, 0, $length ) === $needle;
}

function files_are_equal($a, $b)
{
    // Check if filesize is different
    if (filesize($a) !== filesize($b))
        return false;

    // Check if content is different
    $ah = fopen($a, 'rb');
    $bh = fopen($b, 'rb');

    if ($ah && $bh) {
        $result = true;
        while (feof($ah) !== false) {
            if (fread($ah, 8192) != fread($bh, 8192)) {
                $result = false;
                break;
            }
        }

        fclose($ah);
        fclose($bh);

        return $result;
    }
    return false;
}

function GetRequestProtocol()
{
    if (isset($_SERVER["HTTP_X_FORWARDED_PROTO"]))
    {
        $proto = strtolower(trim(explode(",", $_SERVER["HTTP_X_FORWARDED_PROTO"])[0]));
        if ($proto == "http" || $proto == "https")
            return $proto;
    }

    if (!empty($_SERVER["HTTPS"]) && $_SERVER["HTTPS"] != "off")
        return "https";

    return "http";
}

function GetDefaultCarId()
{
    if (file_exists("/tmp/settings.json"))
    {
        $json = file_get_contents("/tmp/settings.json");
        $json_data = json_decode($json,true);

        if (!empty($carid = $json_data["defaultcarid"]))
            return $json_data["defaultcarid"];
    }

    return 1;
}

// Die Seiten fuellen aus diesen Parametern ihr Inline-JavaScript. Ein leerer Wert
// (wallbox.php?carid=) darf nicht als leeres Token im JavaScript stehen: der Browser
// verwirft das komplette <script>-Statement, dann ist die Seite tot, ohne dass der
// User etwas davon mitbekommt.
function GetRequestInt($name, $default)
{
    if (!isset($_REQUEST[$name]) || trim($_REQUEST[$name]) === "")
        return $default;

    return intval($_REQUEST[$name]);
}

// Fahrzeug-Id aus der URL: fehlend, leer oder 0 heisst "das Standardfahrzeug", genau wie
// menu.php verlinkt und WebServer.GetStaticMap() mit carid vorbelegt.
function GetRequestCarId()
{
    $carid = GetRequestInt("carid", 0);

    if ($carid < 1)
        return GetDefaultCarId();

    return $carid;
}

// Wert direkt fuer JavaScript: json_encode liefert ein gueltiges JS-Stringliteral,
// auch wenn der Parameter Anfuehrungszeichen oder Zeilenumbrueche enthaelt. Ohne das
// zerschneidet ein VIN mit Anfuehrungszeichen das JavaScript der Seite.
function GetRequestJsString($name, $default = "")
{
    if (!isset($_REQUEST[$name]) || $_REQUEST[$name] === "")
        return json_encode($default);

    return json_encode(strval($_REQUEST[$name]));
}

?>