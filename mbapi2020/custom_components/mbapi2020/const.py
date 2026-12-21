"""Constants for the MercedesME 2020 integration."""

from __future__ import annotations

from datetime import timedelta
from enum import Enum, StrEnum
import logging

import voluptuous as vol

from homeassistant.components.binary_sensor import BinarySensorDeviceClass
from homeassistant.components.sensor import SensorDeviceClass, SensorStateClass
from homeassistant.const import (
    PERCENTAGE,
    EntityCategory,
    Platform,
    UnitOfEnergy,
    UnitOfEnergyDistance,
    UnitOfLength,
    UnitOfMass,
    UnitOfPower,
    UnitOfPressure,
    UnitOfSpeed,
    UnitOfTemperature,
    UnitOfVolume,
)
from homeassistant.helpers import config_validation as cv

MERCEDESME_COMPONENTS = [
    Platform.SENSOR,
    Platform.LOCK,
    Platform.BINARY_SENSOR,
    Platform.BUTTON,
    Platform.COVER,
    Platform.DEVICE_TRACKER,
    Platform.NUMBER,
    Platform.SWITCH,
]

REGION_EUROPE = "Europe"
REGION_NORAM = "North America"
REGION_APAC = "Asia-Pacific"
REGION_CHINA = "China"

CONF_ALLOWED_REGIONS = [REGION_EUROPE, REGION_NORAM, REGION_APAC, REGION_CHINA]
CONF_LOCALE = "locale"
CONF_COUNTRY_CODE = "country_code"
CONF_EXCLUDED_CARS = "excluded_cars"
CONF_PIN = "pin"
CONF_REGION = "region"
CONF_VIN = "vin"
CONF_TIME = "time"
CONF_DEBUG_FILE_SAVE = "save_files"
CONF_FT_DISABLE_CAPABILITY_CHECK = "cap_check_disabled"
CONF_DELETE_AUTH_FILE = "delete_auth_file"
CONF_ENABLE_CHINA_GCJ_02 = "enable_china_gcj_02"
CONF_AUTH_METHOD = "auth_method"
CONF_ACCESS_TOKEN = "access_token"
CONF_REFRESH_TOKEN = "refresh_token"
CONF_OVERWRITE_PRECONDNOW = "overwrite_cap_precondnow"
CONF_WS_PAUSE_ENABLED = "ws_pause_enabled"
CONF_WS_PAUSE_START_HOUR = "ws_pause_start_hour"

DOMAIN = "mbapi2020"
LOGGER = logging.getLogger(__package__)

UPDATE_INTERVAL = timedelta(seconds=180)

# The list of finished charging sessions changes a few times a week at most
CHARGING_TRANSACTIONS_UPDATE_INTERVAL = timedelta(hours=1)
# An account or region without that list is asked once a day only
CHARGING_TRANSACTIONS_RETRY_INTERVAL = timedelta(hours=24)
CHARGING_TRANSACTIONS_FAILURES_BEFORE_BACKOFF = 3

# Daily websocket pause. MB answers the websocket handshake with HTTP 429 once a session
# has made handshakes in 18 different UTC hours. A pause of at least 6 h without any
# handshake resets that count; REST calls and token refreshes do not count. 7 h 05 min
# leaves at most 17 hours with handshakes per day, one hour below the limit.
WS_PAUSE_DURATION = timedelta(hours=7, minutes=5)
# Start one minute before the selected hour so no handshake falls into that hour.
WS_PAUSE_LEAD = timedelta(minutes=1)
DEFAULT_WS_PAUSE_START_HOUR = 0

# Duration to wait for state confirmation of interactive entitiess in seconds
STATE_CONFIRMATION_DURATION = 60

DEFAULT_CACHE_PATH = "custom_components/mbapi2020/messages"
DEFAULT_DOWNLOAD_PATH = "custom_components/mbapi2020/resources"
DEFAULT_LOCALE = "en-GB"
DEFAULT_COUNTRY_CODE = "EN"

TOKEN_FILE_PREFIX = ".mercedesme-token-cache"

JSON_EXPORT_IGNORED_KEYS = (
    "pin",
    "access_token",
    "refresh_token",
    "username",
    "unique_id",
    "nonce",
    "_update_listeners",
    "finorvin",
    "licenseplate",
    "fin",
    "licensePlate",
    "vin",
    "dealers",
    "positionLong",
    "positionHeading",
    "id_token",
    "password",
    "title",
    "device_guid",
    "deviceGuid",
)


RIS_APPLICATION_VERSION_NA = "3.71.0"
RIS_APPLICATION_VERSION_CN = "1.67.0"
RIS_APPLICATION_VERSION_PA = "1.71.0"
RIS_APPLICATION_VERSION = "1.73.0"
RIS_SDK_VERSION = "4.20.1"
# China: the BFF evaluates forceUpdate against ris-sdk-version. Values below
# 4.x (e.g. the old 2.132.2) come back as forceUpdate=FORCE, which blocks the
# login endpoints. Verified 2026-11-27: 4.6.7 -> forceUpdate=OK for every
# app-version / iOS-version / User-Agent combination that was tested.
RIS_SDK_VERSION_CN = "4.6.7"
RIS_OS_VERSION = "26.3"
RIS_OS_NAME = "ios"
X_APPLICATIONNAME = "mycar-store-ece"
X_APPLICATIONNAME_ECE = "mycar-store-ece"
X_APPLICATIONNAME_CN = "mycar-store-cn"
X_APPLICATIONNAME_US = "mycar-store-us"
X_APPLICATIONNAME_AP = "mycar-store-ap"

# --- China login: BFF /v1/login is protected by a YiDun slide captcha --------
# Values taken from the China app's WKWebView traffic (2026-11-27):
#   GET https://c.dun.163.com/api/v2/getconf?...&id=<captchaId>
# The captcha has no referrer allow-list, so it can be rendered outside the app.
# The page lives on GitHub Pages (docs/captcha/index.html) so the third-party
# SDK never runs on the Home Assistant origin; see china_captcha.py.
# The captcha id and the SDK URL are hard-coded in that page, not here: passing
# them in the query string would let a crafted link make the page load an
# arbitrary script.
YIDUN_TOKEN_PREFIX = "CN31_"
# BFF error code on POST /v1/login when emailOrPhoneNumber is neither a valid
# e-mail address nor a phone number (fieldName "EmailOrPhoneNumber").
BFF_INVALID_USERNAME_CODE = "3008"
CHINA_CAPTCHA_PROVIDER = "YiDun"
CHINA_COUNTRY_CODE = "CN"
# Where the static captcha page is hosted.  It is a plain file in this
# repository (docs/captcha/index.html) served by GitHub Pages, so the host is
# whatever repository publishes it.  Any host works - the page is self
# contained and gets the Home Assistant address and the flow id as query
# parameters.  To move it, change this constant and keep Pages pointed at the
# branch that contains docs/.
CHINA_CAPTCHA_PAGE_URL = "https://renenulschde.github.io/mbapi2020/captcha/"

USE_PROXY = False
VERIFY_SSL = True
SYSTEM_PROXY: str | None = None if not USE_PROXY else "http://192.168.178.68:9090"

LOGIN_APP_ID_EU = "62778dc4-1de3-44f4-af95-115f06a3a008"
LOGIN_APP_ID_CN = "3f36efb1-f84b-4402-b5a2-68a118fec33e"
LOGIN_BASE_URI = "https://id.mercedes-benz.com"
LOGIN_BASE_URI_CN = "https://ciam-1.mercedes-benz.com.cn"
PSAG_BASE_URI = "https://psag.query.api.dvb.corpinter.net"
PSAG_BASE_URI_CN = "https://psag.query.api.dvb.corpinter.net.cn"
RCP_BASE_URI = "https://rcp-rs.query.api.dvb.corpinter.net"
RCP_BASE_URI_CN = "https://rcp-rs.query.api.dvb.corpinter.net.cn"
REST_API_BASE = "https://bff.emea-prod.mobilesdk.mercedes-benz.com"
REST_API_BASE_CN = "https://bff.cn-prod.mobilesdk.mercedes-benz.com"
REST_API_BASE_NA = "https://bff.amap-prod.mobilesdk.mercedes-benz.com"
REST_API_BASE_PA = "https://bff.amap-prod.mobilesdk.mercedes-benz.com"

WEBSOCKET_API_BASE = "wss://websocket.emea-prod.mobilesdk.mercedes-benz.com/v2/ws"
WEBSOCKET_API_BASE_NA = "wss://websocket.amap-prod.mobilesdk.mercedes-benz.com/v2/ws"
WEBSOCKET_API_BASE_PA = "wss://websocket.amap-prod.mobilesdk.mercedes-benz.com/v2/ws"
WEBSOCKET_API_BASE_CN = "wss://websocket.cn-prod.mobilesdk.mercedes-benz.com/v2/ws"
WEBSOCKET_USER_AGENT = "Mercedes-Benz/3044 CFNetwork/3860.400.22 Darwin/25.3.0"
WEBSOCKET_USER_AGENT_CN = "MyStarCN/1.63.0 (com.daimler.ris.mercedesme.cn.ios; build:1758; iOS 16.3.1) Alamofire/5.4.0"
WEBSOCKET_USER_AGENT_PA = (
    f"mycar-store-ap {RIS_APPLICATION_VERSION}, {RIS_OS_NAME} {RIS_OS_VERSION}, SDK {RIS_SDK_VERSION}"
)
WEBSOCKET_USER_AGENT_US = (
    f"mycar-store-us v{RIS_APPLICATION_VERSION_NA}, {RIS_OS_NAME} {RIS_OS_VERSION}, SDK {RIS_SDK_VERSION}"
)
WIDGET_API_BASE = "https://widget.emea-prod.mobilesdk.mercedes-benz.com"
WIDGET_API_BASE_NA = "https://widget.amap-prod.mobilesdk.mercedes-benz.com"
WIDGET_API_BASE_PA = "https://widget.amap-prod.mobilesdk.mercedes-benz.com"
WIDGET_API_BASE_CN = "https://widget.cn-prod.mobilesdk.mercedes-benz.com"
WIDGET_VEHICLEATTRIBUTES_USECASE = "widget_tank"
# The widget vehicleattributes response depends on ris-os-name; Android gets the lock and charging status,
# iOS gets overall_range. Only the name matters, the version is sent to look like the Android app.
WIDGET_ANDROID_OS_NAME = "android"
WIDGET_ANDROID_OS_VERSION = "14"
DEFAULT_SOCKET_MIN_RETRY = 15

SERVICE_AUXHEAT_CONFIGURE = "auxheat_configure"
SERVICE_AUXHEAT_START = "auxheat_start"
SERVICE_AUXHEAT_STOP = "auxheat_stop"
SERVICE_BATTERY_MAX_SOC_CONFIGURE = "battery_max_soc_configure"
SERVICE_CHARGE_COUPLER_STOP = "charge_coupler_stop"
SERVICE_CHARGE_PROGRAM_CONFIGURE = "charge_program_configure"
SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE = "charging_break_clocktimer_configure"
SERVICE_DOORS_LOCK_URL = "doors_lock"
SERVICE_DOORS_UNLOCK_URL = "doors_unlock"
SERVICE_ENGINE_START = "engine_start"
SERVICE_ENGINE_STOP = "engine_stop"
SERVICE_SEND_ROUTE = "send_route"
SERVICE_SIGPOS_START = "sigpos_start"
SERVICE_SUNROOF_OPEN = "sunroof_open"
SERVICE_SUNROOF_TILT = "sunroof_tilt"
SERVICE_SUNROOF_CLOSE = "sunroof_close"
SERVICE_PREHEAT_START = "preheat_start"
SERVICE_PREHEAT_START_DEPARTURE_TIME = "preheat_start_departure_time"
SERVICE_PREHEAT_STOP_DEPARTURE_TIME = "preheat_stop_departure_time"
SERVICE_PREHEAT_STOP = "preheat_stop"
SERVICE_PRECONDITIONING_CONFIGURE = "preconditioning_configure"
SERVICE_WINDOWS_OPEN = "windows_open"
SERVICE_WINDOWS_CLOSE = "windows_close"
SERVICE_WINDOWS_MOVE = "windows_move"
SERVICE_WINDOWS_VENTILATE = "windows_ventilate"
SERVICE_DOWNLOAD_IMAGES = "download_images"
SERVICE_PRECONDITIONING_CONFIGURE_SEATS = "preconditioning_configure_seats"
SERVICE_TEMPERATURE_CONFIGURE = "temperature_configure"
SERVICE_HV_BATTERY_START_CONDITIONING = "hv_battery_start_conditioning"
SERVICE_HV_BATTERY_STOP_CONDITIONING = "hv_battery_stop_conditioning"
SERVICE_WEEK_PROFILE_CONFIGURE = "week_profile_configure"

# The weekdays of a weekly profile entry, lower case for the service and upper
# case on the wire. Kept in the order of the proto enum.
WEEK_PROFILE_DAYS: list[str] = [
    "monday",
    "tuesday",
    "wednesday",
    "thursday",
    "friday",
    "saturday",
    "sunday",
]

# What a week_profile_configure call does; mirrored in client.py, which checks
# it again for callers that do not come through the service schema.
WEEK_PROFILE_OPERATIONS: list[str] = ["add", "update", "delete"]

# The schedule types the command accepts. Which of them a car allows differs
# per model and is checked against its capabilities when the service is called.
WEEK_PROFILE_SCHEDULE_TYPES: list[str] = [
    "no_selection",
    "recurring",
    "non_recurring",
    "non_recurring_auto_delete",
]

SERVICE_AUXHEAT_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("time_selection"): vol.All(vol.Coerce(int), vol.Range(min=0, max=3)),
        vol.Required("time_1"): vol.All(vol.Coerce(int), vol.Range(min=0, max=1439)),
        vol.Required("time_2"): vol.All(vol.Coerce(int), vol.Range(min=0, max=1439)),
        vol.Required("time_3"): vol.All(vol.Coerce(int), vol.Range(min=0, max=1439)),
    }
)
SERVICE_WEEK_PROFILE_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("operation"): vol.In(WEEK_PROFILE_OPERATIONS),
        # Required for update and delete, rejected for add: the car assigns the
        # identifier of a new entry itself.
        vol.Optional("identifier"): vol.All(vol.Coerce(int), vol.Range(min=0)),
        vol.Optional("time"): cv.time_period,
        vol.Optional("days"): vol.All(cv.ensure_list, [vol.In(WEEK_PROFILE_DAYS)]),
        vol.Optional("active"): cv.boolean,
        vol.Optional("charging"): cv.boolean,
        vol.Optional("precond"): cv.boolean,
        vol.Optional("battery_precond"): cv.boolean,
        vol.Optional("schedule_type"): vol.In(WEEK_PROFILE_SCHEDULE_TYPES),
    }
)
SERVICE_CHARGING_BREAK_CLOCKTIMER_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Optional("status_timer_1"): cv.string,
        vol.Optional("starttime_timer_1"): cv.time_period,
        vol.Optional("stoptime_timer_1"): cv.time_period,
        vol.Optional("status_timer_2"): cv.string,
        vol.Optional("starttime_timer_2"): cv.time_period,
        vol.Optional("stoptime_timer_2"): cv.time_period,
        vol.Optional("status_timer_3"): cv.string,
        vol.Optional("starttime_timer_3"): cv.time_period,
        vol.Optional("stoptime_timer_3"): cv.time_period,
        vol.Optional("status_timer_4"): cv.string,
        vol.Optional("starttime_timer_4"): cv.time_period,
        vol.Optional("stoptime_timer_4"): cv.time_period,
    }
)
SERVICE_PREHEAT_START_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("type", default=0): vol.All(vol.Coerce(int), vol.Range(min=0, max=1)),
    }
)
SERVICE_SEND_ROUTE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("title"): cv.string,
        vol.Required("latitude"): cv.latitude,
        vol.Required("longitude"): cv.longitude,
        vol.Required("city"): cv.string,
        vol.Required("postcode"): cv.string,
        vol.Required("street"): cv.string,
    }
)
SERVICE_BATTERY_MAX_SOC_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("max_soc", default=100): vol.All(vol.Coerce(int), vol.In([30, 40, 50, 60, 70, 80, 90, 100])),
        vol.Optional("charge_program"): vol.All(vol.Coerce(int), vol.In([0, 2, 3])),
    }
)

SIGPOS_HORN_TYPES = ("PANIC_ALARM", "LIGHT_AND_HORN", "HORN_ONLY")

SERVICE_SIGPOS_START_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Optional("sigpos_type", default=0): vol.All(vol.Coerce(int), vol.Range(min=0, max=3)),
        vol.Optional("sigpos_duration", default=8): vol.All(vol.Coerce(int), vol.Range(min=0, max=30)),
        vol.Optional("horn_repeat"): vol.All(vol.Coerce(int), vol.Range(min=0, max=30)),
    }
)
SERVICE_VIN_SCHEMA = vol.Schema({vol.Required(CONF_VIN): cv.string})
SERVICE_VIN_PIN_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Optional(CONF_PIN): cv.string,
    }
)
SERVICE_VIN_TIME_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required(CONF_TIME): vol.All(vol.Coerce(int), vol.Range(min=0, max=1439)),
    }
)
SERVICE_VIN_CHARGE_PROGRAM_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("charge_program", default=0): vol.All(vol.Coerce(int), vol.In([0, 2, 3])),
        vol.Optional("max_soc", default=None): vol.Any(
            None,
            vol.All(vol.Coerce(int), vol.In([50, 60, 70, 80, 90, 100])),
        ),
    }
)
SERVICE_WINDOWS_MOVE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Optional(CONF_PIN): cv.string,
        vol.Optional("front_left", default=None): vol.Any(
            None,
            vol.All(vol.Coerce(int), vol.In([0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100])),
        ),
        vol.Optional("front_right", default=None): vol.Any(
            None,
            vol.All(vol.Coerce(int), vol.In([0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100])),
        ),
        vol.Optional("rear_left", default=None): vol.Any(
            None,
            vol.All(vol.Coerce(int), vol.In([0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100])),
        ),
        vol.Optional("rear_right", default=None): vol.Any(
            None,
            vol.All(vol.Coerce(int), vol.In([0, 10, 20, 30, 40, 50, 60, 70, 80, 90, 100])),
        ),
    }
)
# Target temperatures the service accepts, in Celsius. 0 stands for Low, 30 for High.
_TEMPERATURE_VALUES = [0, *(16 + step / 2 for step in range(25)), 30]
_TEMPERATURE_VALUE = vol.Any(None, vol.All(vol.Coerce(float), vol.In(_TEMPERATURE_VALUES)))
SERVICE_TEMPERATURE_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Optional("front_left", default=None): _TEMPERATURE_VALUE,
        vol.Optional("front_center", default=None): _TEMPERATURE_VALUE,
        vol.Optional("front_right", default=None): _TEMPERATURE_VALUE,
        vol.Optional("rear_left", default=None): _TEMPERATURE_VALUE,
        vol.Optional("rear_right", default=None): _TEMPERATURE_VALUE,
    }
)
SERVICE_PRECONDITIONING_CONFIGURE_SEATS_SCHEMA = vol.All(
    vol.Schema(
        {
            vol.Required(CONF_VIN): cv.string,
            vol.Optional("front_left"): cv.boolean,
            vol.Optional("front_right"): cv.boolean,
            vol.Optional("rear_left"): cv.boolean,
            vol.Optional("rear_right"): cv.boolean,
        }
    ),
    cv.has_at_least_one_key("front_left", "front_right", "rear_left", "rear_right"),
)
SERVICE_PRECONDITIONING_CONFIGURE_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_VIN): cv.string,
        vol.Required("departure_time_mode", default=0): vol.All(vol.Coerce(int), vol.In([0, 1, 2])),
        vol.Optional("departure_time", default=0): vol.All(vol.Coerce(int), vol.Range(min=0, max=1439)),
    }
)

ATTR_MB_MANUFACTURER = "Mercedes Benz"


BinarySensors = {
    "chargingactive": [
        "Charging active",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargingactive",
        "value",
        None,
        None,
        None,
        BinarySensorDeviceClass.BATTERY_CHARGING,
        False,
        None,
        None,
        None,
        None,
    ],
    "liquidRangeCritical": [
        "Liquid Range Critical",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "liquidRangeCritical",
        "value",
        None,
        None,
        "mdi:gas-station",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "warningbrakefluid": [
        "Low Brake Fluid Warning",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "warningbrakefluid",
        "value",
        None,
        None,
        "mdi:car-brake-alert",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "warningwashwater": [
        "Low Wash Water Warning",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "warningwashwater",
        "value",
        None,
        None,
        "mdi:wiper-wash",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "warningcoolantlevellow": [
        "Low Coolant Level Warning",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "warningcoolantlevellow",
        "value",
        None,
        None,
        "mdi:oil-level",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "warningenginelight": [
        "Engine Light Warning",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "warningenginelight",
        "value",
        None,
        {
            "warningbrakefluid",
            "warningwashwater",
            "warningcoolantlevellow",
            "warninglowbattery",
        },
        "mdi:engine",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "parkbrakestatus": [
        "Park Brake Status",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "parkbrakestatus",
        "value",
        None,
        {"preWarningBrakeLiningWear"},
        "mdi:car-brake-parking",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "windowStatusOverall": [
        "Windows Closed",
        None,  # Deprecated: DO NOT USE
        "windows",
        "windowStatusOverall",
        "value",
        None,
        {
            "windowstatusrearleft",
            "windowstatusrearright",
            "windowstatusfrontright",
            "windowstatusfrontleft",
            "windowstatusrearleftblind",
            "windowstatusrearrightblind",
            "windowstatusfrontrightblind",
            "windowstatusfrontleftblind",
        },
        "mdi:car-door",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "tirewarninglamp": [
        "Tire Warning",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirewarninglamp",
        "value",
        None,
        {
            "tireMarkerFrontRight",
            "tireMarkerFrontLeft",
            "tireMarkerRearLeft",
            "tireMarkerRearRight",
            "tirewarningsrdk",
            "tirewarningsprw",
            "tireTemperatureRearLeft",
            "tireTemperatureFrontRight",
            "tireTemperatureRearRight",
            "tireTemperatureFrontLeft",
        },
        "mdi:car-tire-alert",
        BinarySensorDeviceClass.PROBLEM,
        False,
        None,
        None,
        None,
        None,
    ],
    "remoteStartActive": [
        "Remote Start Active",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "remoteStartActive",
        "value",
        None,
        {"remoteStartTemperature"},
        "mdi:engine-outline",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "engineState": [
        "Engine State",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "engineState",
        "value",
        None,
        None,
        "mdi:engine",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "decklidstatus": [
        "Deck lid",
        None,  # Deprecated: DO NOT USE
        "doors",
        "decklidstatus",
        "value",
        None,
        None,
        None,
        BinarySensorDeviceClass.OPENING,
        False,
        None,
        None,
        None,
        None,
    ],
    "doorlockstatusdecklid": [
        "Deck lid lock",
        None,  # Deprecated: DO NOT USE
        "doors",
        "doorlockstatusdecklid",
        "value",
        None,
        None,
        None,
        BinarySensorDeviceClass.LOCK,
        False,
        None,
        None,
        None,
        None,
    ],
    "chargeflapacstatus": [
        "Charge Flap AC Status",
        None,  # Deprecated: DO NOT USE
        "doors",
        "chargeFlapACStatus",
        "value",
        None,
        {},
        None,
        BinarySensorDeviceClass.DOOR,
        True,
        None,
        None,
        None,
        None,
    ],
    "preclimateStatus": [
        "Preclimate Status",
        None,  # Deprecated: DO NOT USE
        "precond",
        "precondStatus",
        "value",
        None,
        {
            "precondOperatingMode",
            "precondState",
            "precondActive",
            "precondError",
            "precondNow",
            "precondNowError",
            "precondDuration",
            "precondatdeparture",
            "precondAtDepartureDisable",
            "precondSeatFrontLeft",
            "precondSeatFrontRight",
            "precondSeatRearLeft",
            "precondSeatRearRight",
            "temperature_points_frontLeft",
            "temperature_points_frontRight",
            "temperature_points_rearLeft",
            "temperature_points_rearRight",
        },
        "mdi:car-seat-heater",
        BinarySensorDeviceClass.RUNNING,
        False,
        None,
        None,
        None,
        None,
    ],
    "theftsystemarmed": [
        "Theft system armed",
        None,  # Deprecated: DO NOT USE
        "caralarm",
        "theftSystemArmed",
        "value",
        None,
        {
            "carAlarmLastTime",
            "carAlarmReason",
            "collisionAlarmTimestamp",
            "interiorSensor",
            "interiorProtectionStatus",
            "interiorMonitoringLastEvent",
            "interiorMonitoringStatus",
            "exteriorMonitoringLastEvent",
            "exteriorMonitoringStatus",
            "lastParkEvent",
            "lastTheftWarning",
            "lastTheftWarningReason",
            "parkEventLevel",
            "parkEventType",
            "parkEventSensorStatus",
            "theftAlarmActive",
            "towProtectionSensorStatus",
            "towSensor",
        },
        "mdi:alarm-light",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
}

BUTTONS = {
    "btn_preheat_start_now": [
        "Preclimate start",
        None,  # Deprecated: DO NOT USE
        None,
        "preheat_start",
        None,
        "ZEV_PRECONDITIONING_START",
        None,
        "mdi:hvac",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "btn_preheat_stop_now": [
        "Preclimate stop",
        None,  # Deprecated: DO NOT USE
        None,
        "preheat_stop",
        None,
        "ZEV_PRECONDITIONING_STOP",
        None,
        "mdi:hvac",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "btn_sigpos_horn_start_now": [
        "Sound horn",
        None,  # Deprecated: DO NOT USE
        None,
        "sigpos_start_horn",
        None,
        "SIGPOS_START_HORN",
        None,
        "mdi:bugle",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "btn_sigpos_start_now": [
        "Signal position",
        None,  # Deprecated: DO NOT USE
        None,
        "sigpos_start",
        None,
        "SIGPOS_START",
        None,
        "mdi:flashlight",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "btn_windows_ventilate": [
        "Ventilate windows",
        None,  # Deprecated: DO NOT USE
        None,
        "windows_ventilate",
        None,
        "WINDOWS_VENTILATE",
        None,
        "mdi:window-open",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
}


DEVICE_TRACKER = {
    "tracker": [
        "Device Tracker",
        None,  # Deprecated: DO NOT USE
        "location",
        "positionLong",
        "value",
        None,
        {"positionHeading"},
        None,
        None,
        False,
        None,
        None,
        None,
        None,
    ]
}

SENSORS = {
    "chargingpowerkw": [
        "Charging Power",
        UnitOfPower.KILO_WATT,  # Deprecated: DO NOT USE
        "electric",
        "chargingPower",
        "value",
        None,
        {},
        None,  # "mdi:ev-station",
        SensorDeviceClass.POWER,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        "Zero",
        1,
    ],
    "chargingpowerecolimit": [
        "Charging Power Limit",
        UnitOfPower.KILO_WATT,  # Deprecated: DO NOT USE
        "electric",
        "chargingPowerEcoLimit",
        "value",
        None,
        {"chargingPowerRestriction"},
        "mdi:ev-station",
        SensorDeviceClass.POWER,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        None,
    ],
    "rcp_features": [
        "RCP Features",
        None,  # Deprecated: DO NOT USE
        "rcp_options",
        "rcp_supported",
        "value",
        None,
        {"rcp_supported_settings"},
        "mdi:car",
        None,
        False,
        EntityCategory.DIAGNOSTIC,
        None,
        None,
        None,
    ],
    "car": [
        "Car",
        None,  # Deprecated: DO NOT USE
        None,
        "full_updatemessages_received",
        "value",
        None,
        {
            "partital_updatemessages_received",
            "last_message_received",
            "last_command_type",
            "last_command_state",
            "last_command_error_code",
            "last_command_error_message",
            "is_owner",
            "electric.chargingBreakClockTimer",
        },
        "mdi:car",
        None,
        False,
        EntityCategory.DIAGNOSTIC,
        None,
        None,
        0,
    ],
    "data_mode": [
        "Data Mode",
        None,  # Deprecated: DO NOT USE
        None,
        "data_collection_mode",
        "value",
        None,
        {"ws_pause_until"},
        "mdi:connection",
        None,
        False,
        EntityCategory.DIAGNOSTIC,
        None,
        None,
        0,
    ],
    "departuretime": [
        "Departure time",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "departuretime",
        "display_value",
        None,
        {"departureTimeWeekday"},
        "mdi:clock-out",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "lock": [
        "Lock",
        None,  # Deprecated: DO NOT USE
        "doors",
        "doorlockstatusvehicle",
        "value",
        None,
        {
            "decklidstatus",
            "doorStatusOverall",
            "doorLockStatusOverall",
            "doorlockstatusgas",
            "doorlockstatusvehicle",
            "doorlockstatusfrontleft",
            "doorlockstatusfrontright",
            "doorlockstatusrearright",
            "doorlockstatusrearleft",
            "doorlockstatusdecklid",
            "doorstatusrearleft",
            "doorstatusfrontright",
            "doorstatusrearright",
            "doorstatusfrontleft",
            "rooftopstatus",
            "sunroofstatus",
            "engineHoodStatus",
            "tankCapOpenLamp",
        },
        "mdi:car-key",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "rangeElectricKm": [
        "Range Electric",
        None,  # Deprecated: DO NOT USE
        "electric",
        "rangeelectric",
        "display_value",
        None,
        {
            "chargingactive",
            "chargingstatus",
            "distanceElectricalReset",
            "distanceElectricalStart",
            "distanceZEReset",
            "distanceZEStart",
            "ecoElectricBatteryTemperature",
            "endofchargetime",
            "endofChargeTimeWeekday",
            "precond.precondActive",  # DEPRECATED
            "precond.precondNow",  # DEPRECATED
            "precond.precondDuration",  # DEPRECATED
            "maxrange",
            "selectedChargeProgram",
            "electricRatioStart",
            "electricRatioOverall",
            "electricRatioReset",
        },
        "mdi:ev-station",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "chargingpredictionmaxsocrange": [
        "Predicted range at max SoC",
        UnitOfLength.KILOMETERS,
        "electric",
        "chargingPredictionMaxSocRange",
        "value",
        None,
        {},
        "mdi:ev-station",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "chargingstatus": [
        "Charging Status",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargingstatus",
        "value",
        None,
        {},
        "mdi:car-electric",
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "electricconsumptionstart": [
        "Electric consumption start",
        None,  # Deprecated: DO NOT USE,
        "electric",
        "electricconsumptionstart",
        "display_value",
        None,
        {},
        "mdi:ev-station",
        None,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        "Zero",
        1,
    ],
    "electricconsumptionreset": [
        "Electric consumption reset",
        None,  # Deprecated: DO NOT USE
        "electric",
        "electricconsumptionreset",
        "display_value",
        None,
        {},
        "mdi:ev-station",
        None,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "soc": [
        "State of Charge",
        None,  # Deprecated: DO NOT USE
        "electric",
        "soc",
        "value",
        None,
        {"maxSocLowerLimit", "maxSoc", "selectedChargeProgram"},
        None,
        SensorDeviceClass.BATTERY,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "max_soc": [
        "Max State of Charge",
        None,  # Deprecated: DO NOT USE
        "electric",
        "max_soc",
        "value",
        None,
        {"selectedChargeProgram"},
        None,
        None,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "auxheatstatus": [
        "Auxheat Status",
        None,  # Deprecated: DO NOT USE
        "auxheat",
        "auxheatstatus",
        "value",
        None,
        {
            "auxheatActive",
            "auxheatwarnings",
            "auxheatruntime",
            "auxheatwarningsPush",
            "auxheattimeselection",
            "auxheattime1",
            "auxheattime2",
            "auxheattime3",
            "temperature_points_frontLeft",
            "temperature_points_frontRight",
        },
        "mdi:radiator",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "tanklevelpercent": [
        "Fuel Level",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "tanklevelpercent",
        "value",
        None,
        {},
        "mdi:gas-station",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "gastanklevelpercent": [
        "Fuel Level",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "gasTankLevelPercent",
        "value",
        None,
        {},
        "mdi:gas-station",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "tankleveladblue": [
        "AdBlue Level",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "tankLevelAdBlue",
        "value",
        None,
        {},
        "mdi:gas-station",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "odometer": [
        "Odometer",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "odo",
        "display_value",
        None,
        {
            "gasconsumptionstart",
            "gasconsumptionreset",
            "gasTankRange",
            "gasTankLevel",
            "liquidRangeSkipIndication",
            "outsideTemperature",
            "serviceintervaldays",
            "serviceintervaldistance",
            "tankReserveLamp",
            "vehicleDataConnectionState",
            "remoteStartTemperature",
        },
        "mdi:car-cruise-control",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.TOTAL_INCREASING,
        None,
        0,
    ],
    "averageSpeedStart": [
        "Average speed start",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "averageSpeedStart",
        "display_value",
        None,
        {},
        None,  # "mdi:car-cruise-control",
        SensorDeviceClass.SPEED,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "averageSpeedReset": [
        "Average speed reset",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "averageSpeedReset",
        "display_value",
        None,
        {},
        None,  # "mdi:car-cruise-control",
        SensorDeviceClass.SPEED,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "distanceReset": [
        "Distance reset",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "distanceReset",
        "display_value",
        None,
        {"drivenTimeReset"},
        "mdi:map-marker-distance",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "distanceStart": [
        "Distance start",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "distanceStart",
        "display_value",
        None,
        {"drivenTimeStart"},
        "mdi:map-marker-distance",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "distanceZEReset": [
        "Distance zero-emission reset",
        None,  # Deprecated: DO NOT USE,
        "electric",
        "distanceZEReset",
        "display_value",
        None,
        {"drivenTimeZEReset"},
        "mdi:map-marker-distance",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "distanceZEStart": [
        "Distance zero-emission start",
        None,  # Deprecated: DO NOT USE,
        "electric",
        "distanceZEStart",
        "display_value",
        None,
        {"drivenTimeZEStart"},
        "mdi:map-marker-distance",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "ecoscoretotal": [
        "Eco score total",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "ecoscoretotal",
        "display_value",
        None,
        {},
        "mdi:leaf",
        None,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        None,
    ],
    "ecoscorefreewhl": [
        "Eco score free wheel",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "ecoscorefreewhl",
        "display_value",
        None,
        {},
        "mdi:leaf",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "ecoscorebonusrange": [
        "Eco score bonus range",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "ecoscorebonusrange",
        "display_value",
        None,
        {},
        "mdi:leaf",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "ecoscoreconst": [
        "Eco score constant",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "ecoscoreconst",
        "display_value",
        None,
        {},
        "mdi:leaf",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "ecoscoreaccel": [
        "Eco score acceleration",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "ecoscoreaccel",
        "display_value",
        None,
        {},
        "mdi:leaf",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "liquidconsumptionstart": [
        "Liquid consumption start",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "liquidconsumptionstart",
        "display_value",
        None,
        {},
        "mdi:fuel",
        None,  # No device class present in HA 2024.2
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "liquidconsumptionreset": [
        "Liquid consumption reset",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "liquidconsumptionreset",
        "display_value",
        None,
        {},
        "mdi:fuel",
        None,  # No device class present in HA 2024.2
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "rangeliquid": [
        "Range liquid",
        None,  # Deprecated: DO NOT USE,
        "odometer",
        "rangeliquid",
        "display_value",
        None,
        {},
        "mdi:gas-station",
        SensorDeviceClass.DISTANCE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "starterBatteryState": [
        "Starter Battery State",
        None,  # Deprecated: DO NOT USE
        "binarysensors",
        "starterBatteryState",
        "value",
        None,
        {},
        "mdi:car-battery",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "ignitionstate": [
        "Ignition State",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "ignitionstate",
        "value",
        None,
        {},
        "mdi:key-wireless",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "oilLevel": [
        "Oil Level",
        None,  # Deprecated: DO NOT USE
        "odometer",
        "oilLevel",
        "value",
        None,
        {},
        "mdi:oil-level",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        0,
    ],
    "tirepressureRearLeft": [
        "Tire pressure rear left",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirepressureRearLeft",
        "display_value",
        None,
        {},
        None,
        SensorDeviceClass.ATMOSPHERIC_PRESSURE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "tirepressureRearRight": [
        "Tire pressure rear right",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirepressureRearRight",
        "display_value",
        None,
        {},
        None,
        SensorDeviceClass.ATMOSPHERIC_PRESSURE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "tirepressureFrontRight": [
        "Tire pressure front right",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirepressureFrontRight",
        "display_value",
        None,
        {},
        None,
        SensorDeviceClass.ATMOSPHERIC_PRESSURE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "tirepressureFrontLeft": [
        "Tire pressure front left",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirepressureFrontLeft",
        "display_value",
        None,
        {},
        None,
        SensorDeviceClass.ATMOSPHERIC_PRESSURE,
        False,
        None,
        SensorStateClass.MEASUREMENT,
        None,
        1,
    ],
    "tirewarningsrdk": [
        "Tires RDK state",
        None,  # Deprecated: DO NOT USE
        "tires",
        "tirewarningsrdk",
        "value",
        None,
        {},
        "mdi:car-tire-alert",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "lastParkEvent": [
        "Last park event",
        None,  # Deprecated: DO NOT USE
        "caralarm",
        "lastParkEvent",
        "value",
        None,
        {
            "parkEventType",
            "parkEventLevel",
        },
        None,
        SensorDeviceClass.DATE,
        False,
        None,
        None,
        None,
        None,
    ],
    "interiorProtectionSensorStatus": [
        "Interior Protection",
        None,  # Deprecated: DO NOT USE
        "caralarm",
        "interiorProtectionSensorStatus",
        "value",
        None,
        {},
        None,
        SensorDeviceClass.DATE,
        False,
        None,
        None,
        None,
        None,
    ],
    "sunroofstatus": [
        "Sunroof Status",
        None,  # Deprecated: DO NOT USE
        "doors",
        "sunroofstatus",
        "value",
        None,
        {},
        None,
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "chargeflapstate": [
        "Charge Flap",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeflap",
        "value",
        None,
        {},
        "mdi:ev-plug-type2",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "chargeinletcoupler": [
        "Charge Inlet Coupler",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeinletcoupler",
        "value",
        None,
        {},
        "mdi:ev-plug-type2",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "chargeinletlock": [
        "Charge Inlet Lock",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeinletlock",
        "value",
        None,
        {},
        "mdi:ev-plug-type2",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "chargeflapdcstatus": [
        "Charge Flap DC Status",
        None,  # Deprecated: DO NOT USE
        "doors",
        "chargeFlapDCStatus",
        "value",
        None,
        {},
        None,
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "departuretimemode": [
        "Departure Time Mode",
        None,  # Deprecated: DO NOT USE
        "electric",
        "departureTimeMode",
        "value",
        None,
        {},
        "mdi:ev-station",
        None,
        False,
        EntityCategory.DIAGNOSTIC,
        None,
        None,
        None,
    ],
    "endofchargetime": [
        "End of charge",
        None,  # Deprecated: DO NOT USE
        "electric",
        "endofchargetime",
        "display_value",
        None,
        {},
        "mdi:ev-station",
        SensorDeviceClass.TIMESTAMP,
        False,
        None,
        None,
        None,
        None,
    ],
    "nextdeparturetime": [
        "Next departure time",
        None,  # Deprecated: DO NOT USE
        "electric",
        "nextDepartureTime",
        "display_value",
        None,
        {"nextDepartureTimeWeekday"},
        "mdi:calendar-clock",
        SensorDeviceClass.TIMESTAMP,
        False,
        None,
        None,
        None,
        None,
    ],
    "wiperHealthPercent": [
        "Wiper Health",
        None,  # Deprecated: DO NOT USE
        "wipers",
        "wiperHealthPercent",
        "value",
        None,
        {
            "wiperLifetimeExceeded",
        },
        "mdi:wiper",
        SensorDeviceClass.POWER_FACTOR,
        False,
        None,
        None,
        None,
        0,
    ],
    "selectedchargeprogram": [
        "Selected Charge Program",
        None,  # Deprecated: DO NOT USE
        "electric",
        "selectedChargeProgram",
        "value",
        None,
        {},
        None,
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "windowstatusrearleft": [
        "Window Status Rear Left",
        None,  # Deprecated: DO NOT USE
        "windows",
        "windowstatusrearleft",
        "value",
        None,
        {},
        "mdi:car-door",
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "windowstatusrearright": [
        "Window Status Rear Right",
        None,  # Deprecated: DO NOT USE
        "windows",
        "windowstatusrearright",
        "value",
        None,
        {},
        "mdi:car-door",
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "windowstatusfrontright": [
        "Window Status Front Right",
        None,  # Deprecated: DO NOT USE
        "windows",
        "windowstatusfrontright",
        "value",
        None,
        {},
        "mdi:car-door",
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "windowstatusfrontleft": [
        "Window Status Front Left",
        None,  # Deprecated: DO NOT USE
        "windows",
        "windowstatusfrontleft",
        "value",
        None,
        {},
        "mdi:car-door",
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "chargecoupleracstatus": [
        "Charge Coupler AC Status",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeCouplerACStatus",
        "value",
        None,
        {},
        None,  # state-based icon, see icons.json
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "chargecouplerdcstatus": [
        "Charge Coupler DC Status",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeCouplerDCStatus",
        "value",
        None,
        {},
        None,  # state-based icon, see icons.json
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "chargecoupleraclockstatus": [
        "Charge Coupler AC Lock Status",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeCouplerACLockStatus",
        "value",
        None,
        {},
        None,  # state-based icon, see icons.json
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "chargecouplerdclockstatus": [
        "Charge Coupler DC Lock Status",
        None,  # Deprecated: DO NOT USE
        "electric",
        "chargeCouplerDCLockStatus",
        "value",
        None,
        {},
        None,  # state-based icon, see icons.json
        None,
        False,
        None,
        None,
        None,
        0,
    ],
    "smartcharginglocation": [
        "Smart Charging Location",
        None,  # Deprecated: DO NOT USE
        "electric",
        "smartChargingLocation",
        "value",
        None,
        {},
        "mdi:map-marker",
        None,
        False,
        # A normal sensor, not a diagnostic one: the recorder keeps the
        # history either way, but a diagnostic entity is kept off the
        # dashboards. state_class stays unset all the same, because the
        # state is text and long-term statistics need a number.
        None,
        None,
        None,
        None,
    ],
    "smartchargingstation": [
        "Smart Charging Station",
        None,  # Deprecated: DO NOT USE
        "electric",
        "smartChargingStation",
        "value",
        None,
        {},
        "mdi:ev-station",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "smartchargingstrategy": [
        "Smart Charging Strategy",
        None,  # Deprecated: DO NOT USE
        "electric",
        "smartChargingStrategy",
        "value",
        None,
        {},
        "mdi:lightning-bolt",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "smartchargingerror": [
        "Smart Charging Error",
        None,  # Deprecated: DO NOT USE
        "electric",
        "smartChargingError",
        "value",
        None,
        # The state names the most severe error; every error the vehicle
        # reports, with its severity, hangs off this sensor. A sensor per error
        # would come and go with the error itself.
        {"electric.smartChargingErrorList"},
        "mdi:alert-circle-outline",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
    "activeweeklyprofile": [
        "Active weekly profile",
        None,  # Deprecated: DO NOT USE
        "electric",
        "weeklyProfileActive",
        # The label, e.g. "Mo-Fr 06:30". The entity adds the entry identifier
        # behind it as "original_value", as it does for every display_value
        # sensor.
        "display_value",
        None,
        # The departure entries and the vehicle's capacity limits are attributes
        # of this sensor, because a single weekly profile is one setting of the
        # car - a sensor per entry would come and go with every change.
        {
            "electric.weeklyProfileTimeProfiles",
            "electric.weeklyProfileLimits",
        },
        "mdi:calendar-clock",
        None,
        False,
        # Vehicle configuration rather than a measurement, so it stays out of
        # the dashboards. The recorder still stores the state; what it does not
        # store is a statistic, because state_class is deliberately left unset.
        EntityCategory.DIAGNOSTIC,
        None,
        None,
        None,
    ],
}

LOCKS = {
    "lock": [
        "Lock",
        None,  # Deprecated: DO NOT USE
        "doors",
        "doorlockstatusvehicle",
        "value",
        "DOORS_LOCK",
        {},
        None,
        None,
        False,
        None,
        None,
        None,
        None,
    ],
}

SENSORS_POLL = {
    "geofencing_violation": [
        "Geofencing Violation",
        None,  # Deprecated: DO NOT USE
        "geofence_events",
        "last_event_type",
        "value",
        None,
        {"last_event_zone"},
        "mdi:map-marker-radius",
        None,
        False,
        None,
        None,
        None,
        None,
    ],
}

UNITS = {
    "BAR": UnitOfPressure.BAR,
    "CELSIUS": UnitOfTemperature.CELSIUS,
    "FAHRENHEIT": UnitOfTemperature.FAHRENHEIT,
    "KG_PER_100KM": UnitOfMass.KILOGRAMS + "/100" + UnitOfLength.KILOMETERS,
    "KILOMETERS": UnitOfLength.KILOMETERS,
    "KM_PER_HOUR": UnitOfSpeed.KILOMETERS_PER_HOUR,
    "KM_PER_KWH": UnitOfEnergyDistance.KM_PER_KILO_WATT_HOUR,
    "KM_PER_LITER": UnitOfLength.KILOMETERS + "/" + UnitOfVolume.LITERS,
    "KPA": UnitOfPressure.KPA,
    "KW": UnitOfPower.KILO_WATT,
    "KWH_PER_100KM": UnitOfEnergyDistance.KILO_WATT_HOUR_PER_100_KM,
    "KWH_PER_100MI": UnitOfEnergy.KILO_WATT_HOUR + "/100" + UnitOfLength.MILES,
    "LITER_PER_100KM": UnitOfVolume.LITERS + "/100" + UnitOfLength.KILOMETERS,
    "M_PER_HOUR": UnitOfSpeed.MILES_PER_HOUR,
    "M_PER_KWH": UnitOfEnergyDistance.MILES_PER_KILO_WATT_HOUR,
    "MILES": UnitOfLength.MILES,
    "MPG_UK": "mpg",
    "MPG_US": "mpg",
    "MPGE": "mpge",
    "PERCENT": PERCENTAGE,
    "PSI": UnitOfPressure.PSI,
    "T24H": "",
    "T12H": "",
    "%": PERCENTAGE,
}


class SensorConfigFields(Enum):
    """Representation of a Sensor."""

    # "internal_name":[ 0 Display_Name
    #                   1 unit_of_measurement,
    #                   2 object in car.py
    #                   3 attribute in car.py
    #                   4 value field
    #                   5 unused --> None (for capabilities check in the future)
    #                   6 [list of extended attributes]
    #                   7 icon
    #                   8 device_class
    #                   9 invert boolean value - Default: False
    #                   10 entity_category - Default: None
    #                   11 state_class - Default: None
    #                   12 default_value_mode - Default: None
    #                   13 suggested_display_precision - Default: None
    # ]
    DISPLAY_NAME = 0
    UNIT_OF_MEASUREMENT = 1
    OBJECT_NAME = 2
    ATTRIBUTE_NAME = 3
    VALUE_FIELD_NAME = 4
    CAPABILITIES_LIST = 5
    EXTENDED_ATTRIBUTE_LIST = 6
    ICON = 7
    DEVICE_CLASS = 8
    FLIP_RESULT = 9
    ENTITY_CATEGORY = 10
    STATE_CLASS = 11
    DEFAULT_VALUE_MODE = 12
    SUGGESTED_DISPLAY_PRECISION = 13


class DefaultValueModeType(StrEnum):
    """Source type for device trackers."""

    NONE = "None"
    ZERO = "Zero"
