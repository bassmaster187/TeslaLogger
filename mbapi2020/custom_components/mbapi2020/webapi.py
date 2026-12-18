"""Define an object to interact with the REST API."""

from __future__ import annotations

import json
import logging
import traceback
import uuid

from aiohttp import ClientSession
from aiohttp.client_exceptions import ClientError
import google.protobuf.message

from custom_components.mbapi2020.app_version import AppVersionManager
from homeassistant.core import HomeAssistant
from homeassistant.helpers.aiohttp_client import async_get_clientsession

from .const import (
    REGION_CHINA,
    RIS_OS_VERSION,
    SYSTEM_PROXY,
    VERIFY_SSL,
    WEBSOCKET_USER_AGENT,
    WEBSOCKET_USER_AGENT_CN,
    WIDGET_ANDROID_OS_NAME,
    WIDGET_ANDROID_OS_VERSION,
    WIDGET_VEHICLEATTRIBUTES_USECASE,
)
from .errors import MBAuthError
from .helper import LogHelper as loghelper, UrlHelper as helper
from .oauth import Oauth
from .proto import vehicle_events_pb2

LOGGER = logging.getLogger(__name__)


class WebApi:
    """Define the API object."""

    def __init__(
        self,
        hass: HomeAssistant,
        oauth: Oauth,
        session: ClientSession,
        region: str,
        app_version: AppVersionManager,
    ) -> None:
        """Initialize."""
        self._session: ClientSession = session
        self._oauth: Oauth = oauth
        self._region = region
        self._app_version = app_version
        self.hass = hass
        self.session_id = str(uuid.uuid4()).upper()
        # Widget vehicleattributes: the OS profile for the next request per VIN, and the VINs whose last
        # request failed (to log the failure once instead of on every poll).
        self._widget_next_android: dict[str, bool] = {}
        self._widget_android_supported = True
        self._widget_failing: set[str] = set()

    async def _request(
        self,
        method: str,
        endpoint: str,
        rcp_headers: bool = False,
        ignore_errors: bool = False,
        return_as_json: bool = True,
        os_profile: tuple[str, str] | None = None,
        **kwargs,
    ):
        """Make a request against the API.

        os_profile overrides ris-os-name and ris-os-version, as (name, version).
        """

        url = f"{helper.Rest_url(self._region)}{endpoint}"
        kwargs.setdefault("headers", {})
        kwargs.setdefault("proxy", SYSTEM_PROXY)

        token = await self._oauth.async_get_cached_token()
        if token is None:
            raise MBAuthError("No valid token available - reauth required")

        if not self._session or self._session.closed:
            self._session = async_get_clientsession(self.hass, VERIFY_SSL)

        if not rcp_headers:
            await self._app_version.async_refresh(self._session)
            kwargs["headers"] = {
                "Authorization": f"Bearer {token['access_token']}",
                "X-SessionId": self.session_id,
                "X-TrackingId": str(uuid.uuid4()).upper(),
                "ris-os-name": "ios",
                "ris-os-version": RIS_OS_VERSION,
                "X-Locale": "de-DE",
                "Content-Type": "application/json; charset=UTF-8",
            }
            self._app_version.apply_webapi_headers(kwargs["headers"])
            if os_profile:
                kwargs["headers"]["ris-os-name"], kwargs["headers"]["ris-os-version"] = os_profile
        else:
            kwargs["headers"] = {
                "Authorization": f"Bearer {token['access_token']}",
                "User-Agent": WEBSOCKET_USER_AGENT,
                "Accept-Language": "de-DE;q=1.0, en-DE;q=0.9",
            }

        try:
            if "url" in kwargs:
                async with self._session.request(method, **kwargs) as resp:
                    # A full URL (widget, RCP) used to return the body whatever the status was, so an
                    # error response reached the parser as data and failed there without a trace.
                    if resp.status >= 400:
                        await self._log_error_response(kwargs["url"], resp, ignore_errors)
                        return None

                    if return_as_json:
                        return await resp.json(content_type=None)

                    return await resp.read()
            else:
                async with self._session.request(method, url, **kwargs) as resp:
                    if 400 <= resp.status < 500:
                        await self._log_error_response(url, resp, ignore_errors)
                    else:
                        resp.raise_for_status()

                    if return_as_json:
                        return await resp.json(content_type=None)

                    return await resp.read()

        except ClientError as err:
            LOGGER.debug(traceback.format_exc())
            if not ignore_errors:
                raise ClientError from err

            return []
        except Exception:  # noqa: BLE001 - deliberate catch-all: this parses arbitrary
            # API responses, so an unexpected TypeError/KeyError from a
            # malformed payload degrades to a None return rather than tearing
            # down setup. Kept broad for that reason.
            LOGGER.debug(traceback.format_exc())

    @staticmethod
    async def _log_error_response(url: str, resp, ignore_errors: bool) -> None:
        """Log an error response with its status and, when the body is JSON, its error code."""
        error = await resp.text()
        try:
            error_json = json.loads(error)
            if error_json:
                error_message = (
                    f"Error requesting: {url} - {resp.status} -  {error_json['code']} - {error_json['errors']}"
                )
            else:
                error_message = f"Error requesting: {url} - {resp.status} - 0 - {error}"
        except (json.JSONDecodeError, KeyError, TypeError):
            error_message = f"Error requesting: {url} - {resp.status} - 0 - {error}"

        LOGGER.error(error_message) if not ignore_errors else LOGGER.info(error_message)

    async def get_config(self):
        """Get standard user information."""
        return await self._request("get", "/v1/config")

    async def get_user(self):
        """Get standard user information."""
        return await self._request("get", "/v1/user")

    async def get_user_info(self):
        """Get all devices associated with an API key."""
        return await self._request("get", "/v2/vehicles")

    async def get_car_capabilities(self, vin: str):
        """Get all car capabilities associated with an vin."""
        return await self._request("get", f"/v1/vehicle/{vin}/capabilities")

    async def get_car_capabilities_commands(self, vin: str):
        """Get all car capabilities associated with an vin."""
        return await self._request("get", f"/v1/vehicle/{vin}/capabilities/commands")

    async def get_car_rcp_supported_settings(self, vin: str):
        """Get all supported car rcp options associated."""
        url = f"{helper.RCP_url(self._region)}/api/v1/vehicles/{vin}/settings"

        LOGGER.debug("get_car_rcp_supported_settings: %s", url)
        return await self._request("get", "", url=url, rcp_headers=True)

    async def get_car_rcp_settings(self, vin: str, setting: str):
        """Get all rcp setting for a car."""
        url = f"{helper.RCP_url(self._region)}/api/v1/vehicles/{vin}/settings/{setting}"

        LOGGER.debug("get_car_rcp_settings: %s", url)
        return await self._request("get", "", url=url, rcp_headers=True)

    async def send_route_to_car(
        self,
        vin: str,
        title: str,
        latitude: float,
        longitude: float,
        city: str,
        postcode: str,
        street: str,
    ):
        """Send route to car associated by vin."""
        data = {
            "routeTitle": title,
            "routeType": "singlePOI",
            "waypoints": [
                {
                    "city": city,
                    "latitude": latitude,
                    "longitude": longitude,
                    "postalCode": postcode,
                    "street": street,
                    "title": title,
                }
            ],
        }

        return await self._request("post", f"/v1/vehicle/{vin}/route", data=json.dumps(data))

    async def get_car_geofencing_violations(self, vin: str):
        """Get all geofencing violations for a car."""
        url = f"/v1/geofencing/vehicles/{vin}/fences/violations"
        return await self._request("get", url, rcp_headers=False, ignore_errors=True)

    async def get_charging_transactions(self, year: int, month: int):
        """Get the finished charging sessions of the account for one month."""
        url = f"/v2/transactions/charging?year={year}&month={month}"
        return await self._request("get", url, rcp_headers=False, ignore_errors=True)

    async def get_user_transactions(self):
        """Get the recent transactions of the account, each with the VIN it belongs to."""
        return await self._request("get", "/v1/user/transactions", rcp_headers=False, ignore_errors=True)

    async def get_fleet_info(self, company: str, fleet: str):
        """Get fleet information."""
        url = f"/v1/company/{company}/fleet/{fleet}?size=100&filter="
        return await self._request("get", url, rcp_headers=False, ignore_errors=True)

    async def is_car_rcp_supported(self, vin: str, **kwargs):
        """Return if is car rcp supported."""
        token = await self._oauth.async_get_cached_token()
        if token is None:
            raise MBAuthError("No valid token available - reauth required")

        headers = {
            "Authorization": f"Bearer {token['access_token']}",
            "User-Agent": WEBSOCKET_USER_AGENT if self._region != REGION_CHINA else WEBSOCKET_USER_AGENT_CN,
        }

        kwargs.setdefault("headers", headers)
        kwargs.setdefault("proxy", SYSTEM_PROXY)

        url = f"{helper.PSAG_url(self._region)}/api/app/v2/vehicles/{vin}/profileInformation"

        if not self._session or self._session.closed:
            self._session = async_get_clientsession(self.hass, VERIFY_SSL)

        async with self._session.request("get", url, **kwargs) as resp:
            resp_status = resp.status
            await resp.text()
            return bool(resp_status == 200)

    async def download_images(self, vin: str):
        """Download the car images and store it to the components ressource folder."""
        url = f"/v1/vehicle/{vin}/topviewimage"
        return await self._request("get", url, rcp_headers=False, ignore_errors=False, return_as_json=False)

    async def get_car_p2b_data_via_rest(self, vin: str):
        """Get vehicleattributes via rest.

        The widget endpoint answers with a VehicleStatusUpdate - one car, the
        typed VSU attribute shape - not the legacy VEPUpdate. Parsing it as
        VEPUpdate still succeeds, because protobuf tolerates fields it does not
        know, but every single attribute ends up in unknown-field storage and
        MessageToJson() then returns "{}".

        The attribute set depends on ris-os-name. iOS gets overall_range (and
        in NA range_electric_wltp, tank_level_ad_blue), Android gets
        chargingstatus, doorlockstatusvehicle, decklidstatus, sunroofstatus,
        parkbrakestatus (and in NA engine_hood_status). The requests alternate
        between both per car, so every attribute gets refreshed on every second
        poll. When the Android profile fails and iOS works, Android is not tried
        again.
        """
        use_android = self._widget_android_supported and self._widget_next_android.get(vin, False)
        self._widget_next_android[vin] = not use_android

        data = await self._request_vehicleattributes(vin, android=use_android)
        if data is None and use_android:
            data = await self._request_vehicleattributes(vin, android=False)
            if data is not None:
                # iOS works where Android did not: the endpoint rejects the Android profile here.
                LOGGER.debug("vehicleattributes request with the Android profile failed, staying with iOS")
                self._widget_android_supported = False

        if data is None:
            if vin not in self._widget_failing:
                self._widget_failing.add(vin)
                LOGGER.warning(
                    "REST vehicleattributes request failed for %s, pull data is not updated", loghelper.Mask_VIN(vin)
                )
            return None
        if vin in self._widget_failing:
            self._widget_failing.discard(vin)
            LOGGER.info("REST vehicleattributes request works again for %s", loghelper.Mask_VIN(vin))

        message = vehicle_events_pb2.VehicleStatusUpdate()
        try:
            message.ParseFromString(data)
        except (TypeError, google.protobuf.message.DecodeError) as err:
            LOGGER.error("could not decode the vehicleattributes response: %s", err)
            return None
        return message

    async def _request_vehicleattributes(self, vin: str, android: bool) -> bytes | None:
        """Request the widget vehicleattributes once; None when the request failed."""
        url = f"{helper.Widget_url(self._region)}/v1/vehicle/{vin}/vehicleattributes"
        params = {"usecase": WIDGET_VEHICLEATTRIBUTES_USECASE}
        os_profile = (WIDGET_ANDROID_OS_NAME, WIDGET_ANDROID_OS_VERSION) if android else None

        data = await self._request(
            "get", "", url=url, params=params, return_as_json=False, ignore_errors=True, os_profile=os_profile
        )
        # ignore_errors turns a connection error into [] - treat it like an error response
        return data if isinstance(data, bytes | bytearray) else None
