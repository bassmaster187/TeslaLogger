"""Config flow for mbapi2020 integration."""

from __future__ import annotations

from copy import deepcopy
from urllib.parse import urlencode
import uuid

from awesomeversion import AwesomeVersion
import voluptuous as vol

from homeassistant import config_entries
from homeassistant.components.http import current_request
from homeassistant.const import CONF_PASSWORD, CONF_USERNAME, __version__ as HAVERSION
from homeassistant.core import callback
from homeassistant.helpers.aiohttp_client import async_get_clientsession
from homeassistant.helpers.issue_registry import IssueSeverity, async_create_issue
from homeassistant.helpers.network import NoURLAvailableError, get_url
from homeassistant.helpers.selector import SelectOptionDict, SelectSelector, SelectSelectorConfig, SelectSelectorMode
from homeassistant.helpers.storage import STORAGE_DIR

from .china_captcha import consume_captcha_token, ensure_captcha_view
from .client import Client
from .const import (
    CHINA_CAPTCHA_PAGE_URL,
    CONF_ALLOWED_REGIONS,
    CONF_DEBUG_FILE_SAVE,
    CONF_DELETE_AUTH_FILE,
    CONF_ENABLE_CHINA_GCJ_02,
    CONF_EXCLUDED_CARS,
    CONF_FT_DISABLE_CAPABILITY_CHECK,
    CONF_OVERWRITE_PRECONDNOW,
    CONF_PIN,
    CONF_REGION,
    CONF_WS_PAUSE_ENABLED,
    CONF_WS_PAUSE_START_HOUR,
    DOMAIN,
    LOGGER,
    REGION_CHINA,
    TOKEN_FILE_PREFIX,
    VERIFY_SSL,
)
from .errors import (
    MbapiError,
    MBAuth2FAError,
    MBAuthError,
    MBInvalidUsernameError,
    MBLegalTermsError,
    MBRateLimitedError,
)
from .ws_pause import pause_enabled, pause_start_hour

AUTH_METHOD_TOKEN = "token"
AUTH_METHOD_USERPASS = "userpass"

REGION_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_REGION): vol.In(CONF_ALLOWED_REGIONS),
    }
)

USER_SCHEMA = vol.Schema(
    {
        vol.Required(CONF_USERNAME): str,
        vol.Required(CONF_PASSWORD): str,
    }
)

USER_SCHEMA_CHINA = vol.Schema(
    {
        vol.Required(CONF_USERNAME): str,
    }
)

USER_STEP_PIN = vol.Schema({vol.Required(CONF_PASSWORD): str})


# Version threshold for config_entry setting in options flow
# See: https://github.com/home-assistant/core/pull/129562
HA_OPTIONS_FLOW_VERSION_THRESHOLD = "2024.11.99"


class ConfigFlow(config_entries.ConfigFlow, domain=DOMAIN):
    """Handle a config flow for mbapi2020."""

    VERSION = 1

    def __init__(self):
        """Initialize the ConfigFlow state."""
        self._reauth_entry = None
        self._data = None
        # Error to show on the credentials form when the flow comes back to it
        # from the external captcha step, which cannot carry form errors itself.
        self._credentials_error: str | None = None
        self._reauth_mode = False
        self._auth_method = AUTH_METHOD_TOKEN
        self._region = None

    async def async_step_user(self, user_input=None):
        """Region selection step."""

        if user_input is not None:
            self._region = user_input[CONF_REGION]
            return await self.async_step_credentials()

        return self.async_show_form(step_id="user", data_schema=REGION_SCHEMA)

    async def async_step_credentials(self, user_input=None):
        """Credentials step - username/password or username only for China."""

        is_china = self._region == REGION_CHINA
        schema = USER_SCHEMA_CHINA if is_china else USER_SCHEMA

        if user_input is not None:
            user_input[CONF_REGION] = self._region
            await self.async_set_unique_id(f"{user_input[CONF_USERNAME]}-{user_input[CONF_REGION]}")

            if not self._reauth_mode:
                self._abort_if_unique_id_configured()

            user_input[CONF_USERNAME] = user_input[CONF_USERNAME].strip()

            if is_china:
                # The BFF only sends the PIN when the request carries a YiDun
                # slider token, so collect that first (next step) before
                # touching /v1/login. Keep everything else for the PIN exchange.
                self._data = {
                    CONF_USERNAME: user_input[CONF_USERNAME],
                    CONF_REGION: user_input[CONF_REGION],
                    "nonce": str(uuid.uuid4()),
                    # The PIN is bound to the device that requests it, so every
                    # request of this flow reuses this GUID.
                    "device_guid": str(uuid.uuid4()),
                }
                return await self.async_step_china_captcha()

            session = async_get_clientsession(self.hass, VERIFY_SSL)
            client = Client(self.hass, session, None, region=user_input[CONF_REGION])
            try:
                token_info = await client.oauth.async_login_new(user_input[CONF_USERNAME], user_input[CONF_PASSWORD])
            except (MBAuthError, MbapiError) as error:
                LOGGER.error("Login error: %s", error)
                return self.async_show_form(step_id="credentials", data_schema=schema, errors={"base": "invalid_auth"})
            except MBAuth2FAError as error:
                LOGGER.error("Login error - 2FA accounts are not supported: %s", error)
                return self.async_show_form(step_id="credentials", data_schema=schema, errors={"base": "2fa_required"})
            except MBLegalTermsError as error:
                LOGGER.error("Login error - Legal terms not accepted: %s", error)
                return self.async_show_form(step_id="credentials", data_schema=schema, errors={"base": "legal_terms"})
            self._data = {
                CONF_USERNAME: user_input[CONF_USERNAME],
                CONF_REGION: user_input[CONF_REGION],
                CONF_PASSWORD: user_input[CONF_PASSWORD],
                "token": token_info,
                "device_guid": client.oauth._device_guid,  # noqa: SLF001
            }

            if self._reauth_mode:
                self.hass.config_entries.async_update_entry(self._reauth_entry, data=self._data)
                self.hass.config_entries.async_schedule_reload(self._reauth_entry.entry_id)
                return self.async_abort(reason="reauth_successful")

            return self.async_create_entry(
                title=f"{self._data[CONF_USERNAME]} (Region: {self._data[CONF_REGION]})",
                data=self._data,
            )

        errors = {}
        if self._credentials_error:
            errors["base"] = self._credentials_error
            self._credentials_error = None
            if self._data and self._data.get(CONF_USERNAME):
                schema = self.add_suggested_values_to_schema(schema, {CONF_USERNAME: self._data[CONF_USERNAME]})
        return self.async_show_form(step_id="credentials", data_schema=schema, errors=errors)

    def _ha_base_url(self) -> str | None:
        """Return the base URL the browser uses to reach this instance.

        ``get_url`` is not good enough here: without a configured
        ``internal_url``/``external_url`` it falls back to the detected local
        address (e.g. ``http://192.168.1.10:8123``), which the captcha page
        cannot navigate back to when it is opened on a phone or from outside
        the LAN.  The page is opened by the very browser that is talking to us
        right now - the flow runs inside that HTTP request - so the request
        origin is the only address that is guaranteed to be reachable.  Keep
        ``get_url`` as the fallback for flows started without a request (e.g.
        reauth triggered from an automation).
        """
        if (request := current_request.get()) is not None:
            return str(request.url.origin())
        try:
            return get_url(self.hass, allow_internal=True, prefer_external=True)
        except NoURLAvailableError:
            LOGGER.error("No URL available to open the China captcha page")
            return None

    def _captcha_step_url(self, error: str | None = None) -> str | None:
        """Return the absolute URL of the static captcha page for this flow.

        The frontend only opens absolute ``http(s)`` URLs (it runs
        ``new URL(url)``), so the page cannot be a root-relative path.  The
        page is hosted outside Home Assistant so the third-party SDK never
        runs on the HA origin; it navigates back to this instance with the
        token.

        Only the target instance, the flow id and an optional error code are
        passed in the query string.  The captcha id and the SDK URL are
        hard-coded in the page itself: accepting them from the URL would let
        anyone make this page load an arbitrary third-party script.
        """
        base = self._ha_base_url()
        if base is None:
            return None
        params = {
            "ha": base,
            "flow": self.flow_id,
        }
        if error:
            # Also changes the URL, so the frontend re-opens the tab when the
            # step is shown again after a failed attempt.
            params["e"] = error
        return f"{CHINA_CAPTCHA_PAGE_URL}?{urlencode(params)}"

    async def async_step_china_captcha(self, user_input=None):
        """Collect the YiDun slide token through an external step.

        Home Assistant calls this step twice.  The first time ``user_input`` is
        ``None`` and the returned external step makes the frontend open the
        static captcha page in a new tab.  The callback view then configures
        this flow again with :data:`CAPTCHA_RESUME_PAYLOAD`, and the second
        call picks the stored token up.

        HA only imports ``config_flow`` during "Add Integration", so the
        integration's ``async_setup`` has not registered the captcha view yet -
        :func:`ensure_captcha_view` does it here (idempotent).
        """
        ensure_captcha_view(self.hass)

        if user_input is None:
            url = self._captcha_step_url()
            if url is None:
                return self.async_abort(reason="captcha_url_unavailable")
            return self.async_external_step(
                step_id="china_captcha",
                url=url,
                description_placeholders={"url": url},
            )

        captcha_token = consume_captcha_token(self.hass, self.flow_id)
        if not captcha_token:
            LOGGER.warning("China captcha token missing for flow %s", self.flow_id)
            return self._retry_captcha("captcha_not_done")

        LOGGER.debug("China captcha token received (len=%d)", len(captcha_token))
        session = async_get_clientsession(self.hass, VERIFY_SSL)
        client = Client(self.hass, session, None, region=REGION_CHINA)
        if self._data.get("device_guid"):
            # The PIN is bound to the device that requested it, so this request
            # and the later token request have to send the same GUID.
            client.oauth._device_guid = self._data["device_guid"]  # noqa: SLF001
        try:
            await client.oauth.request_pin(self._data[CONF_USERNAME], self._data["nonce"], captcha_token)
        except MBRateLimitedError as err:
            # The token has already been counted server-side; retrying with it
            # only extends the block, so tell the user to wait for the reset.
            LOGGER.error("China PIN request rate limited: %s", err)
            return self._retry_captcha("rate_limited")
        except MBInvalidUsernameError as err:
            # Another slide would send the same account name again, so go back
            # to the form where it can be corrected.
            LOGGER.warning("China PIN request rejected the account name: %s", err)
            self._credentials_error = "invalid_username"
            return self.async_external_step_done(next_step_id="credentials")
        except (MBAuthError, MbapiError) as err:
            LOGGER.error("China PIN request failed: %s", err)
            return self._retry_captcha("pinrequest_failed")

        LOGGER.debug("PIN requested, waiting for the user's code")
        return self.async_external_step_done(next_step_id="pin")

    def _retry_captcha(self, error: str):
        """Re-open the captcha page with an error hint (external step only)."""
        url = self._captcha_step_url(error)
        if url is None:
            # The flow cannot leave the external state with an abort, so fall
            # back to the first form instead of raising inside the flow.
            return self.async_external_step_done(next_step_id="credentials")
        return self.async_external_step(
            step_id="china_captcha",
            url=url,
            description_placeholders={"url": url},
        )

    async def async_step_pin(self, user_input=None):
        """Handle the step where the user inputs his/her station."""

        errors = {}

        if user_input is not None:
            pin = user_input[CONF_PASSWORD]
            nonce = self._data["nonce"]
            new_config_entry: config_entries.ConfigEntry = await self.async_set_unique_id(
                f"{self._data[CONF_USERNAME]}-{self._data[CONF_REGION]}"
            )
            session = async_get_clientsession(self.hass, VERIFY_SSL)

            client = Client(self.hass, session, new_config_entry, self._data[CONF_REGION])
            if self._data.get("device_guid"):
                # The CIAM password grant is bound to the device that requested
                # the PIN; a fresh random GUID here would fail with invalid_grant.
                client.oauth._device_guid = self._data["device_guid"]  # noqa: SLF001
            try:
                result = await client.oauth.request_access_token_with_pin(self._data[CONF_USERNAME], pin, nonce)
            except MBRateLimitedError as error:
                LOGGER.error("Request token error - rate limited: %s", error)
                errors = {"base": "rate_limited"}
            except (MBAuthError, MbapiError) as error:
                # MBAuthError (invalid_grant) is not an MbapiError subclass, so
                # a wrong or expired code used to escape the flow and leave the
                # dialog with a bare "unknown error".
                LOGGER.error("Request token error: %s", error)
                errors = {"base": "token_with_pin_request_failed"}

            if not errors:
                LOGGER.debug("Token received")
                self._data["token"] = result

                if self._reauth_mode:
                    self.hass.config_entries.async_update_entry(self._reauth_entry, data=self._data)
                    self.hass.async_create_task(self.hass.config_entries.async_reload(self._reauth_entry.entry_id))
                    return self.async_abort(reason="reauth_successful")

                return self.async_create_entry(
                    title=f"{self._data[CONF_USERNAME]} (Region: {self._data[CONF_REGION]})",
                    data=self._data,
                )

        return self.async_show_form(step_id="pin", data_schema=USER_STEP_PIN, errors=errors)

    async def async_step_reauth(self, user_input=None):
        """Get new tokens for a config entry that can't authenticate."""

        self._reauth_mode = True
        self._reauth_entry = self.hass.config_entries.async_get_entry(self.context["entry_id"])
        self._region = self._reauth_entry.data.get(CONF_REGION)

        return await self.async_step_credentials()

    # async def async_step_reconfigure(self, user_input=None):
    #     """Get new tokens for a config entry that can't authenticate."""
    #     self._reauth_mode = True
    #     self._reauth_entry = self.hass.config_entries.async_get_entry(self.context["entry_id"])
    #     return self.async_show_form(step_id="user", data_schema=SCHEMA_STEP_AUTH_SELECT)

    @staticmethod
    @callback
    def async_get_options_flow(config_entry):
        """Get options flow."""
        return OptionsFlowHandler(config_entry)


class OptionsFlowHandler(config_entries.OptionsFlow):
    """Options flow handler."""

    def __init__(self, config_entry: config_entries.ConfigEntry) -> None:
        """Initialize MBAI2020 options flow."""
        self.options = dict(config_entry.options)
        # See: https://github.com/home-assistant/core/pull/129562
        if AwesomeVersion(HAVERSION) < HA_OPTIONS_FLOW_VERSION_THRESHOLD:
            self.config_entry = config_entry

    async def async_step_init(self, user_input=None):
        """Manage the options."""

        if user_input is not None:
            LOGGER.debug(
                "user_input: %s",
                {k: ("xxxx" if v else v) if k == CONF_PIN else v for k, v in user_input.items()},
            )
            if user_input[CONF_DELETE_AUTH_FILE] is True:
                auth_file = self.hass.config.path(STORAGE_DIR, f"{TOKEN_FILE_PREFIX}-{self.config_entry.entry_id}")
                LOGGER.warning("DELETE Auth Information requested %s", auth_file)
                new_config_entry_data = deepcopy(dict(self.config_entry.data))
                new_config_entry_data["token"] = None
                changed = self.hass.config_entries.async_update_entry(self.config_entry, data=new_config_entry_data)

                LOGGER.debug("%s Creating restart_required issue", DOMAIN)
                async_create_issue(
                    hass=self.hass,
                    domain=DOMAIN,
                    issue_id="restart_required_auth_deleted",
                    is_fixable=True,
                    issue_domain=DOMAIN,
                    severity=IssueSeverity.WARNING,
                    translation_key="restart_required",
                    translation_placeholders={
                        "name": DOMAIN,
                    },
                )

            self.options.update(user_input)
            changed = self.hass.config_entries.async_update_entry(
                self.config_entry,
                options=user_input,
            )
            if changed:
                await self.hass.config_entries.async_reload(self.config_entry.entry_id)
            return self.async_create_entry(title=DOMAIN, data=self.options)

        excluded_cars = self.options.get(CONF_EXCLUDED_CARS, "")
        pin = self.options.get(CONF_PIN, "")
        cap_check_disabled = self.options.get(CONF_FT_DISABLE_CAPABILITY_CHECK, False)
        save_debug_files = self.options.get(CONF_DEBUG_FILE_SAVE, False)
        enable_china_gcj_02 = self.options.get(CONF_ENABLE_CHINA_GCJ_02, False)
        overwrite_cap_precondnow = self.options.get(CONF_OVERWRITE_PRECONDNOW, False)
        ws_pause_enabled = pause_enabled(self.config_entry)
        ws_pause_start = str(pause_start_hour(self.config_entry))
        ws_pause_hours = SelectSelector(
            SelectSelectorConfig(
                options=[SelectOptionDict(value=str(hour), label=f"{hour:02d}:00") for hour in range(24)],
                mode=SelectSelectorMode.DROPDOWN,
            )
        )

        return self.async_show_form(
            step_id="init",
            data_schema=vol.Schema(
                {
                    vol.Optional(CONF_EXCLUDED_CARS, default="", description={"suggested_value": excluded_cars}): str,
                    vol.Optional(CONF_PIN, default="", description={"suggested_value": pin}): str,
                    vol.Optional(CONF_FT_DISABLE_CAPABILITY_CHECK, default=cap_check_disabled): bool,
                    vol.Optional(CONF_DEBUG_FILE_SAVE, default=save_debug_files): bool,
                    vol.Optional(CONF_DELETE_AUTH_FILE, default=False): bool,
                    vol.Optional(CONF_ENABLE_CHINA_GCJ_02, default=enable_china_gcj_02): bool,
                    vol.Optional(CONF_OVERWRITE_PRECONDNOW, default=overwrite_cap_precondnow): bool,
                    vol.Optional(CONF_WS_PAUSE_ENABLED, default=ws_pause_enabled): bool,
                    vol.Optional(CONF_WS_PAUSE_START_HOUR, default=ws_pause_start): ws_pause_hours,
                }
            ),
        )
