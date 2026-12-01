<?PHP
header('Content-type: image/svg+xml');
require_once("tools.php");

$URL = $_REQUEST["url"];

$fullurl = GetTeslaloggerURL($URL);

echo file_get_contents($fullurl, false, stream_context_create([
    'http' => [
        'method' => 'GET',
        'user_agent' => 'PHP',
        'header'  => "Content-type: application/x-www-form-urlencoded\r\n"
    ]    
]));
?>
