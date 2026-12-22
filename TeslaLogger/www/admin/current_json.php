<?php
  header('Content-Type: application/json');

  require_once("tools.php");

  $current_carid = false;
  if (isset($_REQUEST["carid"])) {
      $current_carid = filter_var($_REQUEST["carid"], FILTER_VALIDATE_INT, [
          "options" => ["min_range" => 1]
      ]);
  }

  if ($current_carid === false) {
      error_log("current_json.php: carid is missing or invalid");
      http_response_code(400); // Bad Request
      echo json_encode(["error" => "carid must be a positive integer"]);
      exit;
  }

  error_log("current_json.php: carid=$current_carid");
  echo file_get_contents(
      GetTeslaloggerURL("currentjson/" . $current_carid),
      false,
      stream_context_create(["http" => ["timeout" => 2]])
  );
?>