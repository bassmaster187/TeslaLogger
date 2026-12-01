<?PHP
require_once("tools.php");

$data = $_REQUEST["data"];
$URL = $_REQUEST["url"];

$fullurl = GetTeslaloggerURL($URL);

echo file_get_contents($fullurl, false, stream_context_create([
    'http' => [
        'method' => 'POST',
        'user_agent' => 'PHP',
        'header'  => "Content-type: application/x-www-form-urlencoded\r\nContent-Length: ".strlen($data)."\r\n",
        'content' => $data
    ]    
]));
?>
