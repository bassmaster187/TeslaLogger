"""Helper functions for MBAPI2020 integration."""

from __future__ import annotations

import asyncio
import base64
from collections.abc import Awaitable, Callable
import datetime
from enum import Enum
import inspect
import json
import logging
import math

from .const import (
    JSON_EXPORT_IGNORED_KEYS,
    LOGIN_APP_ID_CN,
    LOGIN_APP_ID_EU,
    LOGIN_BASE_URI,
    LOGIN_BASE_URI_CN,
    PSAG_BASE_URI,
    PSAG_BASE_URI_CN,
    RCP_BASE_URI,
    RCP_BASE_URI_CN,
    REGION_APAC,
    REGION_CHINA,
    REGION_EUROPE,
    REGION_NORAM,
    REST_API_BASE,
    REST_API_BASE_CN,
    REST_API_BASE_NA,
    REST_API_BASE_PA,
    WEBSOCKET_API_BASE,
    WEBSOCKET_API_BASE_CN,
    WEBSOCKET_API_BASE_NA,
)

LOGGER = logging.getLogger(__name__)


VIN_LENGTH = 17
VIN_SERIAL_LENGTH = 6


class LogHelper:
    """Helper functions for MBAPI2020 logging."""

    @staticmethod
    def Mask_VIN(vin: str) -> str:
        """Return the VIN with its serial number masked for logging.

        A 17-character VIN keeps positions 1-11 (manufacturer, model series, variant, model year, plant) and
        masks the serial number (positions 12-17), the same format the diagnostics report uses, so a log line
        can be matched to a report. Other identifiers are masked completely.
        """
        if len(vin) == VIN_LENGTH:
            return vin[:-VIN_SERIAL_LENGTH] + "X" * VIN_SERIAL_LENGTH
        return "X" * len(vin)

    @staticmethod
    def Mask_email(email: str) -> str:
        """Return the email address with its middle characters masked for logging."""
        if len(email) > 7:
            return email[:2] + "X" * (6 - 2 + 1) + email[7:]
        return "x" * len(email)


class UrlHelper:
    """Helper functions for MBAPI2020 url handling."""

    @staticmethod
    def Rest_url(region: str) -> str:
        """Return the base REST API url for the given region."""
        match region:
            case current if current == REGION_APAC:
                return REST_API_BASE_PA
            case current if current == REGION_CHINA:
                return REST_API_BASE_CN
            case current if current == REGION_NORAM:
                return REST_API_BASE_NA
            case current if current == REGION_EUROPE:
                return REST_API_BASE

    @staticmethod
    def Websocket_url(region: str) -> str:
        """Return the base websocket url for the given region."""
        match region:
            case current if current == REGION_APAC:
                return WEBSOCKET_API_BASE_NA
            case current if current == REGION_CHINA:
                return WEBSOCKET_API_BASE_CN
            case current if current == REGION_NORAM:
                return WEBSOCKET_API_BASE_NA
            case current if current == REGION_EUROPE:
                return WEBSOCKET_API_BASE

    @staticmethod
    def Widget_url(region: str) -> str:
        """Return the mobile widget url for the given region."""
        env: str = "emea"

        match region:
            case current if current in (REGION_APAC, REGION_NORAM):
                env = "amap"
            case current if current == REGION_CHINA:
                env = "cn"
            case current if current == REGION_EUROPE:
                env = "emea"

        return f"https://widget.{env}-prod.mobilesdk.mercedes-benz.com"

    @staticmethod
    def Device_code_confirm_url(region: str, device_code: str) -> str:
        """Return a formatted url to confirm a device code auth."""
        base64_code = base64.b64encode(device_code).decode("ascii")
        env = "emea"
        match region:
            case current if current == REGION_APAC:
                env = "amap"
            case current if current == REGION_CHINA:
                env = "cn"
            case current if current == REGION_NORAM:
                env = "amap"

        return (
            f"https://link.{env}-prod.mobilesdk.mercedes-benz.com/device-login?userCode={base64_code}&deviceType=watch"
        )

    @staticmethod
    def RCP_url(region: str) -> str:
        """Return the remote control protocol url for the given region."""
        match region:
            case current if current == REGION_CHINA:
                return RCP_BASE_URI_CN
            case _:
                return RCP_BASE_URI

    @staticmethod
    def PSAG_url(region: str) -> str:
        """Return the PSAG (vehicle data) url for the given region."""
        match region:
            case current if current == REGION_CHINA:
                return PSAG_BASE_URI_CN
            case _:
                return PSAG_BASE_URI

    @staticmethod
    def Login_Base_Url(region: str) -> str:
        """Return the base login url for the given region."""
        match region:
            case current if current == REGION_CHINA:
                return LOGIN_BASE_URI_CN
            case _:
                return LOGIN_BASE_URI

    @staticmethod
    def Login_App_Id(region: str) -> str:
        """Return the login app id for the given region."""
        match region:
            case current if current == REGION_CHINA:
                return LOGIN_APP_ID_CN
            case _:
                return LOGIN_APP_ID_EU


class CoordinatesHelper:
    """Helper functions for converting coordinates between coordinate systems."""

    @staticmethod
    def _transform_lat(lon, lat):
        """Transform latitude for GCJ-02 offset calculation.

        :param lon: Longitude offset
        :param lat: Latitude offset
        :return: Transformed latitude
        """
        ret = -100.0 + 2.0 * lon + 3.0 * lat + 0.2 * lat * lat + 0.1 * lon * lat + 0.2 * math.sqrt(abs(lon))
        ret += (20.0 * math.sin(6.0 * lon * math.pi) + 20.0 * math.sin(2.0 * lon * math.pi)) * 2.0 / 3.0
        ret += (20.0 * math.sin(lat * math.pi) + 40.0 * math.sin(lat / 3.0 * math.pi)) * 2.0 / 3.0
        ret += (160.0 * math.sin(lat / 12.0 * math.pi) + 320 * math.sin(lat * math.pi / 30.0)) * 2.0 / 3.0
        return ret

    @staticmethod
    def _transform_lon(lon, lat):
        """Transform longitude for GCJ-02 offset calculation.

        :param lon: Longitude offset
        :param lat: Latitude offset
        :return: Transformed longitude
        """
        ret = 300.0 + lon + 2.0 * lat + 0.1 * lon * lon + 0.1 * lon * lat + 0.1 * math.sqrt(abs(lon))
        ret += (20.0 * math.sin(6.0 * lon * math.pi) + 20.0 * math.sin(2.0 * lon * math.pi)) * 2.0 / 3.0
        ret += (20.0 * math.sin(lon * math.pi) + 40.0 * math.sin(lon / 3.0 * math.pi)) * 2.0 / 3.0
        ret += (150.0 * math.sin(lon / 12.0 * math.pi) + 300.0 * math.sin(lon / 30.0 * math.pi)) * 2.0 / 3.0
        return ret

    @staticmethod
    def wgs84_to_gcj02(lon, lat):
        """Convert WGS-84 coordinates to GCJ-02 coordinates.

        :param lon: WGS-84 longitude
        :param lat: WGS-84 latitude
        :return: GCJ-02 longitude and latitude
        """
        a = 6378245.0  # Major axis
        ee = 0.00669342162296594323  # Flattening

        dlat = CoordinatesHelper._transform_lat(lon - 105.0, lat - 35.0)
        dlon = CoordinatesHelper._transform_lon(lon - 105.0, lat - 35.0)
        radlat = lat / 180.0 * math.pi
        magic = math.sin(radlat)
        magic = 1 - ee * magic * magic
        sqrtmagic = math.sqrt(magic)
        dlat = (dlat * 180.0) / ((a * (1 - ee)) / (magic * sqrtmagic) * math.pi)
        dlon = (dlon * 180.0) / (a / sqrtmagic * math.cos(radlat) * math.pi)
        mglat = lat + dlat
        mglon = lon + dlon
        return mglon, mglat

    @staticmethod
    def gcj02_to_wgs84(gcj_lon, gcj_lat):
        """Convert GCJ-02 coordinates to WGS-84 coordinates.

        :param gcj_lon: GCJ-02 longitude
        :param gcj_lat: GCJ-02 latitude
        :return: WGS-84 longitude and latitude
        """
        EARTH_RADIUS = 6378245.0
        EE = 0.00669342162296594323

        dlat = CoordinatesHelper._transform_lat(gcj_lon - 105.0, gcj_lat - 35.0)
        dlon = CoordinatesHelper._transform_lon(gcj_lon - 105.0, gcj_lat - 35.0)
        rad_lat = gcj_lat / 180.0 * math.pi
        magic = math.sin(rad_lat)
        magic = 1 - EE * magic * magic
        sqrt_magic = math.sqrt(magic)
        dlat = (dlat * 180.0) / ((EARTH_RADIUS * (1 - EE)) / (magic * sqrt_magic) * math.pi)
        dlon = (dlon * 180.0) / (EARTH_RADIUS / sqrt_magic * math.cos(rad_lat) * math.pi)
        wgs_lat = gcj_lat - dlat
        wgs_lon = gcj_lon - dlon
        return wgs_lon, wgs_lat


def get_class_property_names(obj: object):
    """Return the names of all properties of a class."""
    return [p[0] for p in inspect.getmembers(type(obj), inspect.isdatadescriptor) if not p[0].startswith("_")]


class MBJSONEncoder(json.JSONEncoder):
    """JSON Encoder that handles data classes, properties and additional data types."""

    def default(self, o) -> str | dict | list:  # noqa: D102
        if isinstance(o, (datetime.datetime, datetime.date, datetime.time)):
            return o.isoformat()
        if isinstance(o, set):
            return sorted(o, key=str)
        if not isinstance(o, Enum) and hasattr(o, "__dict__") and isinstance(o.__dict__, dict):
            retval: dict = dict(o.__dict__)
            retval.update({p: getattr(o, p) for p in get_class_property_names(o)})
            return {k: v for k, v in retval.items() if k not in JSON_EXPORT_IGNORED_KEYS}
        return str(o)


class Watchdog:
    """Define a watchdog to run actions at intervals."""

    def __init__(self, action: Callable[..., Awaitable], timeout_seconds: int, topic: str, log_events: bool = False):
        """Initialize."""
        self._action: Callable[..., Awaitable] = action
        self._loop = asyncio.get_running_loop()
        self._timer_task: asyncio.TimerHandle | None = None
        self._expire_task: asyncio.Task | None = None
        self._topic: str = topic
        self._log_events: bool = log_events
        self.timeout: int = timeout_seconds

    def cancel(self, *, graceful: bool = True):
        """Cancel the watchdog.

        graceful=True: stoppe nur den Timer; lasse einen laufenden expire-Task fertiglaufen.
        graceful=False: cancelt auch einen laufenden expire-Task (vorsichtig verwenden).
        """

        if self._timer_task:
            self._timer_task.cancel()
            self._timer_task = None

        if self._expire_task and not self._expire_task.done():
            if graceful:
                # Falls wir UNS SELBST sind: auf keinen Fall sofort canceln
                if asyncio.current_task() is self._expire_task:
                    # optional: gar nichts tun; der Task beendet sich gleich selbst
                    pass
                else:
                    # Laufenden expire-Task laufen lassen (kein Cancel)
                    pass
            else:
                # Hartes Cancel nur, wenn explizit gewünscht
                self._expire_task.cancel()
                self._expire_task = None

    async def on_expire(self):
        """Log and act when the watchdog expires."""
        try:
            if self._log_events:
                LOGGER.debug("%s Watchdog expired – calling %s", self._topic, self._action.__name__)
            await self._action()
        except asyncio.CancelledError:  # noqa: TRY203
            # Don't log here - will be logged in _on_expire_task_done callback
            raise

    async def trigger(self):
        """Trigger the watchdog."""
        # if self._log_events:
        #     LOGGER.debug("%s Watchdog trigger", self._topic)
        if self._timer_task:
            self._timer_task.cancel()

        # Cancel any existing expire task
        if self._expire_task and not self._expire_task.done():
            self._expire_task.cancel()
            self._expire_task = None

        self._timer_task = self._loop.call_later(self.timeout, self._on_timer_expire)

    def _on_timer_expire(self):
        """Handle timer expiration - create and manage the expire task."""
        # Create and store the expire task for proper management
        self._expire_task = asyncio.create_task(self.on_expire())

        # Add done callback to clean up the task reference
        self._expire_task.add_done_callback(self._on_expire_task_done)

    def _on_expire_task_done(self, task: asyncio.Task):
        """Cleanup when expire task is done."""
        self._expire_task = None

        if task.cancelled():
            # Task was cancelled - this is normal during shutdown
            if self._log_events:
                LOGGER.debug("%s Watchdog expire task cancelled.", self._topic)
        else:
            # Safe exception handling - only check for exceptions if not cancelled
            try:
                exc = task.exception()
                if exc and self._log_events:
                    LOGGER.error("%s Watchdog expire task failed: %s", self._topic, exc)
            except asyncio.CancelledError:
                # This shouldn't happen, but just in case
                pass
