# TeslaLogger internal web server

Ports

Docker: 5010

Raspberry: 5000

## endpoints for admin UI

### /getchargingstate

TODO

### /setcost

TODO

### /getallcars

request: GET /getallcars

response: JSON

Gives main car data, like id, display name, model name, tastker token, VIN...

### /setpassword

TODO

### /export/trip

request: GET /export/trip?from=...&to=...&carID=

response: GPX file

from=... and to=... are pos.id's

### /admin/UpdateElevation

TODO

request: GET /admin/UpdateElevation

response: plain text

Updates elevation data for all empty positions in the database

### /admin/ReloadGeofence

request: GET /admin/ReloadGeofence[?html]

response: JSON or HTML

Reloads geofence.csv and geofence-private.csv

If optional query parameter html is present, the response will be a table containing all POIs.

### /admin/GetPOI?lat=_latitude_&lng=_longitude_

request: GET /admin/GetPOI?lat=_latitude_&lng=_longitude_

response: JSON

Gives geofence.csv and geofence-private.csv info as JSON, eg to find out if a position is tagged with +home.

### /convertdrive/_driveID_

request: GET /convertdrive/_driveID_[?force=1]

response: JSON

Converts the power values of a drive (_driveID_ = drivestate.id) which were converted from kW to PS twice by versions 1.63.12.0 to 1.64.2.0 (issue #1790). The automatic migration can not detect datasets whose wrong value looks like an API value by chance, this endpoint converts all datasets of the drive unconditionally and recalculates the drive statistics. The drive is marked in the kvs table and a second call returns HTTP 409, `?force=1` converts it again (also allows a drive from before the bug).

Only use it for a drive whose values were not converted by the automatic migration, a drive which was already converted correctly would be converted a second time. The same applies to a drive which the migration corrected only in part: the migration corrects the surroundings of the datasets it recognizes as wrong and leaves a value which looks like an API value by chance untouched, so a conversion afterwards divides the datasets which are already correct as well. Check `power_max` / `power_min` of the drive afterwards; a drive with a few untouched datasets is often better left as it is.

Example: /convertdrive/39756

response:
```json
{
  "drive_id": 39756,
  "car_id": 10,
  "start_date": "2026-06-04 22:41:32",
  "end_date": "2026-06-04 23:56:34",
  "rows": 2311,
  "power_max_before": 98,
  "power_max_after": 73,
  "power_min_before": -57,
  "power_min_after": -42,
  "power_avg_before": 11.8713,
  "power_avg_after": 8.7462,
  "export": 0
}
```

Errors return the HTTP status code 400, 404, 409 or 500 and `{"error":"..."}`.

## get car values

### /get/_CarID_/_name_

request: GET /get/_CarID_/_name_[?raw]

response: JSON or plain text

Get the latest value for property _name_ from car _CarID_.

Example: /get/1/car_version?raw --> 2020.32.3 b9bd4364fd17

## send commands to car

### /command/_CarID_/_name_

request: GET /command/_CarID_/_name_

response: JSON (forwarded from Tesla API)

Allowed commands:
* auto_conditioning_start
* auto_conditioning_stop
* auto_conditioning_start_stop
* auto_conditioning_toggle
* sentry_mode_on
* sentry_mode_off
* sentry_mode_on_off
* sentry_mode_toggle
* wake_up
* set_charge_limit
* charge_start
* charge_stop
* charge_start_stop
* set_charging_amps (because this is very expensive, we are blocking set_charging_amps)

### /command/_CarID_/_name_?_parameter_

request: GET /command/_CarID_/_name_?_parameter_

response: JSON (forwarded from Tesla API)

Allowed commands:
* set_charge_limit
* set_charging_amps
* auto_conditioning_start_stop
* sentry_mode_on_off
* charge_start_stop

Example: /command/1/set_charging_amps?16
Example: /command/1/charge_start_stop?true

## debugging TeslaLogger

### /debug/TeslaAPI/_CarID_/_name_

request: GET /debug/TeslaAPI/_CarID_/_name_

response: JSON

Gets the latest Tesla API repsonse for endpoint name for car with CarID

Example: /debug/TeslaAPI/1/drive_state

### /debug/TeslaLogger/states

request: GET /debug/TeslaLogger/states

response: HTML

Outputs lots of TeslaLogger internal state as HTML table.

### /debug/TeslaLogger/messages

request: GET /debug/TeslaLogger/messages

response: HTML

Outputs the last 500 lines of DEBUG log

### /get/map

request: GET /get/map?[urlparams]

response: image/png

mandatory urlparams
* start=*int* pos.id
* end=*int* pos.id

optional urlparams
* width=*int* in pixels; if omitted defaults to defaults to 240
* height=*int* in pixels; if omitted defaults to defaults to width / 1.618033 (golden ratio)
* mode=*string*, possible values: dark; if omitted defaults to regular
* type=*string*, possible values: park, charge; if omitted defaults to trip
