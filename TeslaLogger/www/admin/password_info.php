<!DOCTYPE html>
<?php
require_once("language.php");
require_once("tools.php");
?>
<html lang="<?php echo $json_data["Language"]; ?>">
  <head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title>Teslalogger <?php t("Tesla Credentials"); ?></title>
	<link rel="stylesheet" href="static/jquery/ui/1.12.1/themes/smoothness/jquery-ui.css">
	<link rel="stylesheet" href="static/teslalogger_style.css?v=5">
	<link rel="stylesheet" href="static/teslalogger_ui.css?v=30">
	<script src="static/jquery/jquery-1.12.4.js"></script>
	<script src="static/jquery/ui/1.12.1/jquery-ui.js"></script>
	<script src="static/jquery/jquery-migrate-1.4.1.min.js"></script>
	<link rel='stylesheet' id='genericons-css'  href='static/genericons.css?ver=3.0.3' type='text/css' media='all' />

	<script>
	<?php
	// "id" ist hier die Fahrzeug-Id (die Seite verlinkt index.php?carid=). Fehlend oder
	// leer nimmt das Standardfahrzeug, ein leeres Token im JavaScript waere ein
	// SyntaxError und wuerde die Seite deaktivieren.
	$dbid = GetRequestInt("id", 0);
	if ($dbid < 1)
		$dbid = GetDefaultCarId();
	echo("var dbid=".$dbid.";\n");
	?>
	$(document).ready(function(){
        setTimeout(updateInfo, 1000);

        $("#MFA").on("keydown keyup change", function(){
            var value = $(this).val();
            if (value.length == 6)
            {
                $("#MFA" ).prop( "disabled", true );
                console.log("MFA entered");
                var url = "mfa/"+dbid+"/"+value;
                console.log("url: " + url);
                var jqxhr = $.post("teslaloggerstream.php", {url: url, data: ''}).always(function () {
                    setTimeout(updateInfo, 500);
				});
            }
        });

	});

    function updateInfo()
    {
        var d = {
					id: dbid	
				};

        var jqxhr = $.post("teslaloggerstream.php", {url: "passwortinfo", data: JSON.stringify(d)})
        .done(function(data) {
            $("#info").html(data);
            if (data.includes("Wait for MFA code"))
            {
                $("#mfacard").show();           
            }
            
            setTimeout(updateInfo, 1000);
        })
        .fail(function(data) {
            $("#info").html("Error");
        });
		
    }

    function btn_ok_click()
    {
        // Back to the main page with this car
        window.location.href = 'index.php?carid=' + dbid;
    }

</script>
</head>
<body>
<?php 
include "menu.php";
menu("Credentials");
?>
<div class="tl-page">
	<div class="tl-page-head">
		<h2 class="tl-page-title"><?php t("Credentials Info"); ?></h2>
	</div>

	<div class="tl-card" id="mfacard" style="display: none;">
		<div id="mfapanel">
			<h2 class="tl-card-title">MFA</h2>
			<input id="MFA" type="text" autocomplete="new-password" />
		</div>
	</div>

		<div class="tl-card">
		<h2 class="tl-card-title">Info</h2>
		<div id="info" style="overflow: auto; height: 400px;">
		</div>
		<div class="tl-actions" style="display:flex; justify-content:flex-end; margin-top:16px;">
			<button onclick="btn_ok_click();"><?php t("OK"); ?></button>
		</div>
	</div>
</div>
</body>
</html>

