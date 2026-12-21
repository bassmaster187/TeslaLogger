<?php
// The restore upload is limited by php.ini, and the configured value differs between the
// Raspberry Pi image and the Docker image. Both restore pages show it, so the calculation
// lives here.

function return_bytes($value)
{
    $value = trim((string) $value);
    $bytes = (float) $value;
    $unit = strtolower(substr($value, -1));

    if ($unit == "g")
        $bytes *= 1024 * 1024 * 1024;
    else if ($unit == "m")
        $bytes *= 1024 * 1024;
    else if ($unit == "k")
        $bytes *= 1024;

    return $bytes;
}

// PHP throws away the whole POST body as soon as it is larger than post_max_size, so the
// smaller of both limits is the one the user has to keep below.
function max_upload_size()
{
    return min(return_bytes(ini_get("upload_max_filesize")), return_bytes(ini_get("post_max_size")));
}

function format_size($bytes)
{
    if (!is_numeric($bytes))
        return "";

    $units = array("B", "KB", "MB", "GB", "TB");
    $i = 0;
    while ($bytes >= 1024 && $i < count($units) - 1)
    {
        $bytes /= 1024;
        $i++;
    }

    return round($bytes, 1) . " " . $units[$i];
}

?>
