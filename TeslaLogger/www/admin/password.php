<!DOCTYPE html>
<?php
require("language.php");
require_once("tools.php");

$actual_link = GetRequestProtocol() . "://$_SERVER[HTTP_HOST]$_SERVER[REQUEST_URI]";

?>
<html lang="<?php echo $json_data["Language"]; ?>">
  <head>
    <meta charset="utf-8" />
    <meta name="viewport" content="width=device-width, initial-scale=1.0" />
    <title><?php t("Teslalogger Tesla Credentials"); ?></title>
	<link rel="stylesheet" href="static/jquery/ui/1.12.1/themes/smoothness/jquery-ui.css">
	<link rel="stylesheet" href="static/teslalogger_style.css?v=5">
	<link rel="stylesheet" href="static/teslalogger_ui.css?v=30">
	<script src="static/jquery/jquery-1.12.4.js"></script>
	<script src="static/jquery/ui/1.12.1/jquery-ui.js"></script>
	<script src="static/jquery/jquery-migrate-1.4.1.min.js"></script>
	<script src="static/jquery/datatables/1.13.4/datatables.min.js"></script>
	<link rel='stylesheet' href="static/jquery/datatables/1.13.4/datatables.min.css">
	<link rel='stylesheet' id='genericons-css'  href='static/genericons.css?ver=3.0.3' type='text/css' media='all' />

	<script>
	<?php
	// "id" ist die Fahrzeug-Id, -1 steht fuer "neu anlegen" (Button password.php?id=-1).
	// Fehlend oder leer darf hier NICHT das Standardfahrzeug genommen werden, sonst
	// ueberschreibt ein Speichern die Zugangsdaten des echten Fahrzeugs.
	$dbid = GetRequestInt("id", -1);
	$request_vin = GetRequestJsString("vin");
	echo("var dbid=".$dbid.";\n");
	?>
	$(document).ready(function(){
		$('input[type="checkbox"]').on('click keyup keypress keydown', function (event) {
     		if($(this).is('[readonly]')) { return false; }
		});

		$("#cars").DataTable({
			lengthChange: false,
			bFilter: false,
			paging: false,
			info: false
		});

		if (dbid > 0)
		{
			$("#carid").hide();
			$("#vinlabel").text(<?php echo $request_vin; ?>);
		}
	});

	function tokenAvailable() {
		if ($("#access_token").val() == null || $("#access_token").val().length < 2)
		{
			alert("<?php t('Please enter the access token!'); ?>");
			return false;
		}

		if ($("#refresh_token").val() == null || $("#refresh_token").val().length < 2)
		{
			alert("<?php t('Please enter the refresh token!'); ?>");
			return false;
		}

		return true;
	}

	function save() {
		if (tokenAvailable())
		{
			sendRequest();
		}
		/* email authentification not supported anymore
		else if ($("#email").val() == null || $("#email").val() == "")  {
			alert("Bitte Email eingeben!");
		} else if ($("#password1").val() == null || $("#password1").val() == "") {
			alert("Bitte Passwort eingeben!");
		} else if ($("#password1").val() != $("#password2").val()) {
			alert("Passwörter stimmen nicht überein!");
		} else {
			sendRequest();
		}
		*/
	}

	function sendRequest()
	{
		var teslacarid = $('#carid option:selected').attr('id');

		if (teslacarid == undefined || teslacarid == "")
		{
			alert("<?php t('Please select a vehicle'); ?>");
			return;
		}

		var d = {
					carid: teslacarid,
					id: dbid,
					freesuc: $("#freesuc").is(':checked'),
					access_token: $("#access_token").val(),
					refresh_token: $("#refresh_token").val(),
				};

			var jqxhr = $.post("teslaloggerstream.php", {url: "setpassword", data: JSON.stringify(d)})
			.always(function (data) {
				if (tokenAvailable())
				{
					alert("<?php t('Check Logfile!'); ?>");
					window.location.href='logfile.php';
				}
				else if (data.includes("ID:"))
				{
					window.location.href='password_info.php?id='+data.substr(3);
				}
				else
				{
					window.location.href='password_info.php?id='+dbid;
				}
				});
	}

	function deleteCar()
	{
		if (confirm("<?php t('Do you really want to delete this vehicle?'); ?>"))
		{
			var d = {
					id: dbid,
					deletecar: 1
				};

			var jqxhr = $.post("teslaloggerstream.php", {url: "setpassword", data: JSON.stringify(d)}).always(function () {
					alert("<?php t('Check Logfile in one minute!'); ?>");
					window.location.href='index.php';
				});
		}
	}

	function reconnect()
	{
		var d = {
					id: dbid,
					reconnect: 1
				};

		var jqxhr = $.post("teslaloggerstream.php", {url: "setpassword", data: JSON.stringify(d)}).always(function () {
				window.location.href='password_info.php?id='+dbid;
			});
	}

	function ChangeAccessTokenAndRefreshToken()
	{
		var d = {
					id: dbid,
					carid: <?php echo $request_vin; ?>,
					freesuc: $("#freesuc").is(':checked'),
					access_token: $("#access_token").val(),
					refresh_token: $("#refresh_token").val(),
				};

			var jqxhr = $.post("teslaloggerstream.php", {url: "setpassword", data: JSON.stringify(d)})
			.always(function (data) {
				if (tokenAvailable())
				{
					alert("Check Logfile!");
					window.location.href='logfile.php';
				}
				else if (data.includes("ID:"))
				{
					window.location.href='password_info.php?id='+data.substr(3);
				}
				else
				{
					window.location.href='password_info.php?id='+dbid;
				}
				});

	}

	function CheckAccessToken()
	{
		if (!tokenAvailable())
			return;

		if (dbid > 0)
		{
			ChangeAccessTokenAndRefreshToken()
			return;
		}

		// new car
		var d = {
					access_token: $("#access_token").val()
				};

		var jqxhr = $.post("teslaloggerstream.php", {url: "getcarsfromaccount", data: JSON.stringify(d)}, function(data){
			$("#carid").empty();

			if (data == "Unauthorized")
				alert("<?php t('Unauthorized'); ?>");
			else if (data.startsWith("ERROR:"))
				alert(data);
			else
			{
				var obj = JSON.parse(data);
				for (var i=0; i < obj.length; i++)
				{
					$("#carid").append("<option id='"+obj[i]['Key']+"'>"+obj[i]['Value']+"</option>");
					$("#btnSave").css("visibility","");
				}
			}
		});
	}

	function BrowserAuth()
	{
		var jqxhr = $.post("teslaloggerstream.php", {url: "teslaauthurl", data: "url"}, function(data){
			$("#authlink").attr("href", data);
		});

		$("#access_token").val("");
		$("#refresh_token").val("");
		$("#authresulturl").val("");

		$("#browserauth").show();
	}

	function GetTokensFromURL()
	{
		var url = $("#authresulturl").val();
		var urlLower = url.toLowerCase();

		if (!urlLower.startsWith('tesla://'))
		{
			alert("<?php t('This isn\'t a valid URL!'); ?>");
			return;
		}

		if (!urlLower.startsWith('tesla://auth'))
		{
			alert("<?php t('This isn\'t an auth link by Tesla!'); ?>");
			return;
		}

		if (!urlLower.includes('code='))
		{
			alert("<?php t('The URL doesn\'t contain the expected format!'); ?>");
			return;
		}

		var d = {
			url : url
		};
		var jqxhr = $.post("teslaloggerstream.php", {url: "teslaauthtoken", data: JSON.stringify(d)}, function(data){
			const obj = JSON.parse(data);

			if (obj.error != null)
			{
				alert(obj.error);
				return;
			}

		$("#browserauth").hide();
		$("#cardcredentials").show();
		$("html,body").scrollTop(0);
			$("#access_token").val(obj.AccessToken);
			$("#refresh_token").val(obj.RefreshToken);
			CheckAccessToken();
		});
	}

</script>
</head>
<body>
<?php
include "menu.php";
menu("Credentials");
	$url = GetTeslaloggerURL("getallcars");

	$allcars = @file_get_contents($url);
	if ($allcars === false)
    {
        $error = error_get_last();
        $error = explode(': ', $error['message']);
        $error = trim($error[2]);
		echo("<h1>errortext = 'Error: $error - URL: $url'</h1>");
		return;
	}

	if (strpos($allcars, "not found!") === false)
	{
		$jcars = json_decode($allcars);
	}

// wie bisher, nur ohne PHP-Warnung, wenn der Parameter ganz fehlt
$requested_id = isset($_REQUEST["id"]) ? $_REQUEST["id"] : null;

if ($requested_id !== null)
{
	$email = "";
	$tesla_carid = "0";
	$disablecarid = "";
	$freesuc = "";
	foreach ($jcars as $k => $v) {
		if ($v->{"id"} == $requested_id)
		{
			$email = $v->{"tesla_name"};
			$tesla_carid = $v->{"tesla_carid"};
			$vin = $v->{"vin"};
			if (isset($vin) && strlen($vin)>14)
			{
				// $disablecarid = " disabled ";
			}
			if ( $v->{"freesuc"} == "1")
				$freesuc = "checked";
		}
	}

?>
<div class="tl-page">
<div class="tl-page-head">
	<h2 class="tl-page-title"><?php t("Teslalogger Tesla Credentials"); ?></h2>
</div>

<div id="dialog-TokenHelp" class="tl-cards-wrap" title="Info">
	<?php t("TeslaAuthApps"); ?>

	<div class="tl-card">
		<h2 class="tl-card-title"><?php t("BA_ALLCARS"); ?>:</h2>
		<ul>
		<li><?php t("BA_FLEETAPI"); ?>: <a href="<?php
$TeslaFleetURL = str_replace("password.php", "password_fleet.php", $actual_link);
echo $TeslaFleetURL;
 ?>"><?php t("PF_LINK"); ?></a></li>
		</ul>
	</div>

	<div class="tl-card">
		<h2 class="tl-card-title"><?php t("BA_MODELSXOLD"); ?>:</h2>
		<ul>
		<li><?php
		$t1=get_text("BA_Browser");
		$t1=str_replace("{", '<a href="javascript:BrowserAuth();">', $t1);
		$t1=str_replace("}", '</a>', $t1);
		echo $t1;
	?></li>
		<!-- li>Android: <a href="https://play.google.com/store/apps/details?id=net.leveugle.teslatokens">Tesla Tokens</a></li>
		<li>iOS: <a href="https://apps.apple.com/us/app/auth-app-for-tesla/id1552058613#?platform=iphone">Auth app for Tesla</a></li -->
		</ul>
	</div>

	<div style="display: none" id="browserauth">
		<div class="tl-card">
			<h2 class="tl-card-title"><?php t("BA_Read"); ?></h2>
			<ul>
			<li><?php t("BA_Logon"); ?></li>
			<li><?php t("BA_Auth"); ?></li>
			<li><?php t("BA_NotFound"); ?></li>
			<li><?php t("BA_URL"); ?></li>
			<li><?php t("BA_Invalid"); ?></li>
			<li><?php
			$t1=get_text("BA_Logoff");
			$t1=str_replace("{", '<a href="https://www.tesla.com/teslaaccount/owner-xp/auth/logout?redirect=true&locale=en_US" target="_blank">', $t1);
			$t1=str_replace("}", '</a>', $t1);
			echo $t1;
			?></li>
			<li><?php t("BA_GetToken"); ?></li>
			<li><?php t("BA_SelectCar"); ?></li>
			</ul>
			<h2><?php t("BA_Step1"); ?></h2>
			<?php t("BA_FillOut"); ?> <a href="#" id="authlink" target="_blank">Tesla Logon.</a>
			<h2><?php t("BA_Step2"); ?></h2>
			<?php t("BA_CopyUrl"); ?><br>
			<img src="img/auth_screenshot.png?v=2">
			<h2><?php t("BA_Step3"); ?></h2>
			<?php t("BA_Paste"); ?>
			<input id="authresulturl"></input>
			<br>
			<button onclick="GetTokensFromURL();"><?php t("Get Tokens"); ?></button>
			<br><br>
		</div>
	</div>

	<?php if ($requested_id == -1) { ?>
	<div class="tl-card" id="cardcredentials" style="display:none">
	<?php } else { ?>
	<div class="tl-card">
	<?php } ?>
		<h2 class="tl-card-title"><?php t("Please enter your Tesla account credentials"); ?>:</h2>
		<div class="tl-form tl-small-form">
			<div class="tl-form-item">
				<label for="access_token"><?php t("Access Token"); ?></label>
				<input class="tl-small-input" id="access_token" type="text" autocomplete="new-password"></div>
			<div class="tl-form-item">
				<label for="refresh_token"><?php t("Refresh Token"); ?></label>
				<input class="tl-small-input" id="refresh_token" type="text" autocomplete="new-password"></div>

			<div class="tl-form-item">
				<label><?php t("Car"); ?></label>
				<select id="carid" style="width: 100%;"></select><span id="vinlabel"></span></div>
			<div class="tl-form-item">
				<label for="freesuc"><?php t("Free Supercharging"); ?></label>
				<label class="tl-switch"><input type="checkbox" id="freesuc" value="1" <?= $freesuc ?>><span class="tl-switch-track"></span></label>
			</div>
			<div class="tl-form-actions">
				<?php if ($requested_id != -1) { ?>
				<button id="deletebutton" onclick="deleteCar();" class="redbutton" style="margin-right:auto"><?php t("Delete"); ?></button>
				<?php } ?>
				<button id="btnSave" style="visibility:collapse" onclick="save();"><?php t("Save"); ?></button>
			</div>
		</div>
	</div>
</div>
</div>
<?php
}
else
{
	$tinfo = get_text("INFO_FLEETAPI");
	$tinfo=str_replace("{LINK1}", "<a href='https://developer.tesla.com/docs/fleet-api/announcements#2024-11-27-pay-per-use-pricing' target='_blank'>Tesla Pay per use pricing</a>", $tinfo);
	$tinfo=str_replace("{LINK2}", "<a href='https://digitalassets.tesla.com/tesla-contents/image/upload/Fleet-API-Agreement-EN.pdf' target='_blank'>Fleet API Agreement</a>", $tinfo);
	?>
<div class="tl-page">
<div class="tl-page-head">
	<h2 class="tl-page-title"><?php t("Teslalogger Tesla Credentials"); ?></h2>
</div>

<div class="tl-card">
	<h2 class="tl-card-title"><?php t("INFO_important"); ?></h2>
	<p class="tl-muted" style="margin-top:0;"><?php echo($tinfo); ?></p>
</div>

<div class="tl-card tl-table-card">
	<h2 class="tl-card-title"><?php t("Please choose your vehicle"); ?></h2>
	<table id="cars">
		<thead>
			<tr>
				<th><?php t("ID"); ?></th>
				<th><?php t("Name"); ?></th>
				<th><?php t("Model"); ?></th>
				<th><?php t("VIN"); ?></th>
				<th><?php t("Tasker Token"); ?></th>
				<th><?php t("Aktiv"); ?></th>
				<th style='text-align:center;'><?php t("Free SUC"); ?></th>
				<th style='text-align:center;'>Fleet API</th>
				<th style='text-align:center;'>Virtual Key</th>
				<!-- <th style='text-align:center;'>Access Type</th> -->
				<th style='text-align:center;'>Signal Counter</th>
				<th style='text-align:center;'><?php t("Subscription"); ?></th>
				<th><?php t("Edit"); ?></th>
			</tr>
		</thead>
		<tbody>
<?php
			//var_dump($url);

			foreach ($jcars as $k => $v) {
				$display_name = $v->{"display_name"};
				$tasker_token = $v->{"tasker_hash"};
				$car = $v->{"model_name"};
				$id = $v->{"id"};
				$vin = $v->{"vin"};
				$tesla_carid = $v->{"tesla_carid"};
				$access_type = $v->{"access_type"};
				$inactive = $v->{"inactive"} == 1;

				$cartype = $v->{"car_type"};
				$NeedSubscription = $v->{"SupportedByFleetTelemetry"} == "1";
				$carVIN = $vin;

				$freesuccheckbox = GetCheckbox($v->{"freesuc"});
				$fleetAPICheckBox = "";

				if ($v->{"fleetAPI"} == "0" && $NeedSubscription)
					$fleetAPICheckBox = "<a href='password_fleet.php?id=$id&vin=$carVIN'>".get_text("FleetAPIRequired")." ⚠️</a>";
				else
					$fleetAPICheckBox = GetCheckbox($v->{"fleetAPI"});

				$virtualKeyCheckBox = GetCheckbox($v->{"virtualkey"});
				// Tesla reports cars that can never pair a virtual key (e.g. old Model S/X) as
				// unsupported_hardware — show "not applicable" instead of a missing key
				if (isset($v->{"fleetTelemetryUnsupported"}) && $v->{"fleetTelemetryUnsupported"} == "1")
					$virtualKeyCheckBox = "<span class='tl-muted'>&ndash;</span>";

				$activeCheckBox = GetCheckbox(!$inactive);

				echo("	<tr>\r\n");
				echo("		<td>$id</td>\r\n");
				echo("		<td>$display_name <a href='changecarname.php?carid=$id'>&#9998</a></td>\r\n");
				echo("		<td>$car</td>\r\n");
				echo("		<td>$vin</td>\r\n");
				echo("		<td>$tasker_token</td>\r\n");
				echo("		<td style='text-align:center;'>$activeCheckBox</td>\r\n");
				echo("		<td style='text-align:center;'>$freesuccheckbox</td>\r\n");
				echo("		<td style='text-align:center;'>$fleetAPICheckBox</td>\r\n");
				echo("		<td style='text-align:center;'>$virtualKeyCheckBox</td>\r\n");
				// echo("		<td style='text-align:center;'>$access_type</td>\r\n");

				echo("		<td style='text-align:center;'>");
				if ($v->{"fleetAPI"} == "1")
					echo(file_get_contents("https://teslalogger.de:4501/SignalCounter/$vin"));
				echo("</td>\r\n");

				echo("		<td style='text-align:center;'>");
				if ($NeedSubscription && !$inactive)
				{
					$subscription = file_get_contents("https://teslalogger.de/stripe/subscription-check.php?vin=$vin");

					// The server answers with current_period_end for expired
					// subscriptions too. An expired subscription (5 day grace
					// period like the teslalogger.de whitelist in
					// stripe/subscription-all.php) restricts the functions like
					// no subscription at all: offer a new one instead of
					// "manage subscription".
					$hasActiveSubscription = false;
					if (strpos($subscription, "current_period_end") > 0)
					{
						$j = json_decode($subscription, true);
						$periodEnd = isset($j["current_period_end"]) ? strtotime($j["current_period_end"]) : false;
						$hasActiveSubscription = ($periodEnd !== false && $periodEnd > time() - 5 * 24 * 60 * 60);
					}

					if ($hasActiveSubscription)
					{
						echo(GetCheckbox("1"));
						echo("&nbsp;<a target='_blank' href='https://billing.stripe.com/p/login/8wMaGogxma56fGUdQQ'>". get_text("SubscribeManage") ."</a>");
					}
					else
						echo("<a target='_blank' href='https://buy.stripe.com/9AQaHNdU33k29Vu144?client_reference_id=$vin'>⚠️ ". get_text("Subscribe") ."</a>");
				}
				echo("</td>\r\n");


				$editpage = "password.php";
				if ($cartype == "MERCEDES")
					$editpage = "mercedespassword.php";

				echo("		<td><a href='$editpage?id=$id&vin=$vin'>");
				echo t("Edit");
				echo("</a></td>\r\n");
				echo("	</tr>\r\n");
			}
		?>
		</tbody>
	</table>
	<div class="tl-form-actions" style="display:flex; justify-content:flex-start; gap:12px; margin-top:16px;">
		<button onClick="location.href='password.php?id=-1'"><?php t("New Tesla"); ?></button>
		<?php
		// Lucid and Mercedes need the Docker image: it contains Python and the
		// collectors (/etc/lucidapi and /etc/mbapi2020), the Raspberry Pi image does not.
		if (isDockerNET8())
		{
			?>
			<button onClick="location.href='lucidpassword.php?id=-1'"><?php t("New Lucid"); ?></button>
			<button onClick="location.href='mercedespassword.php?id=-1'"><?php t("New Mercedes"); ?></button>
			<?php
		}
		else
		{
			$dockerOnlyInfo = "infoAction(" . json_encode(get_text("Info"), JSON_HEX_APOS | JSON_HEX_QUOT) . ", "
				. json_encode(get_text("Lucid and Mercedes vehicles are only supported in the Docker version of Teslalogger. They are not supported on the Raspberry Pi."), JSON_HEX_APOS | JSON_HEX_QUOT) . ")";
			?>
			<button onClick='<?= $dockerOnlyInfo ?>'><?php t("New Lucid"); ?></button>
			<button onClick='<?= $dockerOnlyInfo ?>'><?php t("New Mercedes"); ?></button>
			<?php
		}
		?>
	</div>
</div>
</div>
<?php
}
?>

<?php
function GetCheckbox($v)
{
	if ($v == "1")
		return '<input type="checkbox" checked="checked" readonly valign="center" />';

	return '<input type="checkbox" readonly valign="center" />';	
}
?>
</body>
</html>
