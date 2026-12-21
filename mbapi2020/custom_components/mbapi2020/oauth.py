"""Integration of optimized Mercedes Me OAuth2 LoginNew functionality."""

from __future__ import annotations

import asyncio
import base64
from copy import deepcopy
import hashlib
import json
import logging
import secrets
import time
from typing import Any
import urllib.parse
import uuid

import aiohttp
from aiohttp import ClientSession

from custom_components.mbapi2020.app_version import AppVersionManager
from custom_components.mbapi2020.errors import (
    MBAuth2FAError,
    MBAuthError,
    MBAuthTemporaryError,
    MBInvalidUsernameError,
    MBLegalTermsError,
    MBRateLimitedError,
)
from homeassistant.config_entries import ConfigEntry
from homeassistant.core import HomeAssistant
from homeassistant.helpers.aiohttp_client import async_create_clientsession

from .const import (
    BFF_INVALID_USERNAME_CODE,
    CHINA_CAPTCHA_PROVIDER,
    CHINA_COUNTRY_CODE,
    DEFAULT_COUNTRY_CODE,
    DEFAULT_LOCALE,
    LOGIN_APP_ID_CN,
    LOGIN_APP_ID_EU,
    REGION_CHINA,
    RIS_OS_NAME,
    RIS_OS_VERSION,
    RIS_SDK_VERSION,
    SYSTEM_PROXY,
    VERIFY_SSL,
    WEBSOCKET_USER_AGENT,
)
from .helper import LogHelper, UrlHelper as helper

_LOGGER = logging.getLogger(__name__)

AUTH_REJECTED_CODES = (400, 401, 403)
GATEWAY_ERROR_CODES = (502, 503, 504)
LOGIN_MAX_ATTEMPTS = 3
LOGIN_RETRY_BACKOFF_SECONDS = 5
CONFIG_PREFLIGHT_TIMEOUT = 20


class Oauth:
    """OAuth2 class for Mercedes Me integration."""

    # OAuth2 Configuration for new login method
    CLIENT_ID = LOGIN_APP_ID_EU
    REDIRECT_URI = "rismycar://login-callback"
    SCOPE = "email profile ciam-uid phone openid offline_access"

    def __init__(
        self,
        hass: HomeAssistant,
        session: ClientSession,
        region: str,
        config_entry: ConfigEntry,
        app_version: AppVersionManager,
    ) -> None:
        """Initialize the extended OAuth instance."""
        self._session: ClientSession = session
        self._region: str = region
        self._hass = hass
        self._config_entry = config_entry
        self._app_version = app_version
        self.token = None
        self._sessionid = ""
        self._get_token_lock = asyncio.Lock()
        self._device_guid: str = (config_entry.data.get("device_guid") if config_entry else None) or str(uuid.uuid4())

        if region == REGION_CHINA:
            self.CLIENT_ID = LOGIN_APP_ID_CN

        # PKCE parameters for new login method
        self.code_verifier: str | None = None
        self.code_challenge: str | None = None

    def _generate_pkce_parameters(self) -> tuple[str, str]:
        """Generate PKCE (Proof Key for Code Exchange) parameters for OAuth2.

        Returns:
            tuple: (code_verifier, code_challenge)

        """
        # Generate code_verifier (43-128 characters, URL-safe)
        code_verifier = base64.urlsafe_b64encode(secrets.token_bytes(32)).decode("utf-8").rstrip("=")

        # Generate code_challenge (SHA256 hash of code_verifier, base64url encoded)
        code_challenge_bytes = hashlib.sha256(code_verifier.encode("utf-8")).digest()
        code_challenge = base64.urlsafe_b64encode(code_challenge_bytes).decode("utf-8").rstrip("=")

        _LOGGER.debug("Generated PKCE parameters for OAuth2 flow")
        return code_verifier, code_challenge

    def _ensure_pkce_parameters(self) -> None:
        """Ensure PKCE parameters are generated."""
        if not self.code_verifier or not self.code_challenge:
            self.code_verifier, self.code_challenge = self._generate_pkce_parameters()

    async def async_login_new(self, email: str, password: str) -> dict[str, Any]:
        """Perform new OAuth2 login flow with PKCE.

        Args:
            email: Mercedes Me account email
            password: Mercedes Me account password

        Returns:
            dict containing token information

        Raises:
            MBAuthError: If login fails

        """
        _LOGGER.info("Starting OAuth2 login flow")

        # create a fresh session with CIAM.DEVICE cookie
        device_guid = self._device_guid
        cookie_jar = aiohttp.CookieJar()
        cookie_jar.update_cookies({"CIAM.DEVICE": device_guid})
        self._session = async_create_clientsession(self._hass, verify_ssl=VERIFY_SSL, cookie_jar=cookie_jar)

        try:
            # Step 1: Get authorization URL and extract resume parameter
            resume_url = await self._get_authorization_resume()

            # Step 2: Send user agent information
            await self._send_user_agent_info()

            # Step 3: Submit username
            await self._submit_username(email)

            # Step 4: Submit password and get pre-login token
            rid = secrets.token_urlsafe(24)
            pre_login_data = await self._submit_password(email, password, rid)

            # Step 4b: Decline the passkey setup prompt if the account gets offered one
            if pre_login_data and pre_login_data.get("passkeyDemoEnabled"):
                _LOGGER.debug("Passkey setup prompt detected - declining to continue password login")
                pre_login_data = await self._disable_passkey_demo(email, password, rid)

            if pre_login_data and pre_login_data.get("result", "") != "RESUME2OIDCP":
                if pre_login_data.get("result", "") == "GOTO_LOGIN_OTP":
                    raise MBAuth2FAError(  # noqa: TRY301 - inline keeps the login flow readable
                        "Two-factor authentication (2FA) is not supported."
                    )

                if pre_login_data.get("result", "") == "GOTO_LOGIN_LEGAL_TEXTS":
                    home_ountry = pre_login_data.get("homeCountry", "")
                    consent_country = pre_login_data.get("consentCountry", "")
                    pre_login_data = await self._submit_legal_consent(home_ountry, consent_country)
                    if pre_login_data.get("result", "") != "RESUME2OIDCP":
                        raise MBLegalTermsError(  # noqa: TRY301 - inline keeps the login flow readable
                            f"Problem accepting legal terms during login. {pre_login_data}"
                        )
                else:
                    raise MBAuthError(  # noqa: TRY301 - inline keeps the login flow readable
                        f"Unexpected login result: {pre_login_data}"
                    )

            # Step 5: Resume authorization and get code
            auth_code = await self._resume_authorization(resume_url, pre_login_data["token"])

            # Step 6: Exchange code for tokens
            token_info = await self._exchange_code_for_tokens(auth_code)

            # Add custom values and save token
            token_info = self._add_custom_values_to_token_info(token_info)
            self._save_token_info(token_info)
            self.token = token_info

            self.code_verifier = None
            self.code_challenge = None

        except (MBAuth2FAError, MBLegalTermsError):
            raise
        except Exception as e:
            _LOGGER.error("OAuth2 login failed: %s", e)
            raise MBAuthError(f"Login failed: {e}") from e
        else:
            _LOGGER.info("OAuth2 login successful")
            return token_info

    def _get_mobile_safari_headers(
        self,
        accept: str = "application/json, text/plain, */*",
        include_referer: bool = True,
    ) -> dict[str, str]:
        """Build headers with mobile Safari user agent and common fields."""
        base_url = helper.Login_Base_Url(self._region)
        headers = {
            "accept": accept,
            "content-type": "application/json",
            "origin": base_url,
            "accept-language": "de-DE,de;q=0.9",
            "user-agent": "Mozilla/5.0 (iPhone; CPU iPhone OS 15_8_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.6.6 Mobile/15E148 Safari/604.1",
        }

        if include_referer:
            headers["referer"] = f"{base_url}/ciam/auth/login"

        return headers

    async def _login_request(self, method: str, url: str, step: str, **kwargs) -> tuple[int, str, str]:
        """Perform a login step request, retrying transient gateway errors.

        Returns:
            tuple: (status, final_url, body_text)

        """
        kwargs.setdefault("proxy", SYSTEM_PROXY)

        for attempt in range(1, LOGIN_MAX_ATTEMPTS + 1):
            async with self._session.request(method, url, **kwargs) as response:
                if response.status in GATEWAY_ERROR_CODES and attempt < LOGIN_MAX_ATTEMPTS:
                    _LOGGER.warning(
                        "%s failed with %s - retry %s/%s",
                        step,
                        response.status,
                        attempt,
                        LOGIN_MAX_ATTEMPTS - 1,
                    )
                else:
                    return response.status, str(response.url), await response.text()

            await asyncio.sleep(LOGIN_RETRY_BACKOFF_SECONDS * attempt)

        raise MBAuthError(f"{step} failed after {LOGIN_MAX_ATTEMPTS} attempts")

    def _extract_code_from_redirect_url(self, redirect_url: str) -> str:
        """Extract authorization code from redirect URL."""
        parsed_url = urllib.parse.urlparse(redirect_url)
        params = urllib.parse.parse_qs(parsed_url.query)
        code = params.get("code", [None])[0]

        if not code:
            raise MBAuthError("Authorization code not found in redirect URL")

        return code

    async def _get_authorization_resume(self) -> str:
        """Get authorization URL and extract resume parameter."""
        self._ensure_pkce_parameters()

        params = {
            "client_id": self.CLIENT_ID,
            "code_challenge": self.code_challenge,
            "code_challenge_method": "S256",
            "redirect_uri": self.REDIRECT_URI,
            "response_type": "code",
            "scope": self.SCOPE,
        }

        headers = {
            "user-agent": "Mozilla/5.0 (iPhone; CPU iPhone OS 15_8_3 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/15.6.6 Mobile/15E148 Safari/604.1",
            "accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
            "accept-language": "de-DE,de;q=0.9",
        }

        auth_url = f"{helper.Login_Base_Url(self._region)}/as/authorization.oauth2"

        status, final_url, _ = await self._login_request(
            "get", auth_url, "Authorization request", params=params, headers=headers, allow_redirects=True
        )
        if status >= 400:
            raise MBAuthError(f"Authorization request failed: {status}")

        parsed_url = urllib.parse.urlparse(final_url)
        url_params = urllib.parse.parse_qs(parsed_url.query)
        resume = url_params.get("resume", [None])[0]

        if not resume:
            raise MBAuthError("Resume parameter not found in authorization response")

        return resume

    async def _send_user_agent_info(self) -> None:
        """Send user agent information."""
        headers = self._get_mobile_safari_headers(
            accept="*/*",
            include_referer=False,
        )

        data = {
            "browserName": "Mobile Safari",
            "browserVersion": "15.6.6",
            "osName": "iOS",
        }

        url = f"{helper.Login_Base_Url(self._region)}/ciam/auth/ua"

        async with self._session.post(url, json=data, headers=headers, proxy=SYSTEM_PROXY) as response:
            if response.status >= 400:
                _LOGGER.warning("User agent info submission failed: %s", response.status)

    async def _submit_username(self, email: str) -> None:
        """Submit username."""
        headers = self._get_mobile_safari_headers()
        url = f"{helper.Login_Base_Url(self._region)}/ciam/auth/login/user"

        status, _, body = await self._login_request(
            "post", url, "Username submission", json={"username": email}, headers=headers
        )
        if status >= 400:
            raise MBAuthError(f"Username submission failed: {status} - {body}")

    async def _submit_password(self, email: str, password: str, rid: str) -> dict[str, Any]:
        """Submit password and get pre-login data."""
        headers = self._get_mobile_safari_headers()

        data = {
            "username": email,
            "password": password,
            "rememberMe": False,
            "rid": rid,
        }

        url = f"{helper.Login_Base_Url(self._region)}/ciam/auth/login/pass"

        status, _, body = await self._login_request("post", url, "Password submission", json=data, headers=headers)
        if status >= 400:
            raise MBAuthError(f"Password submission failed: {status} - {body}")

        return json.loads(body)

    async def _disable_passkey_demo(self, email: str, password: str, rid: str) -> dict[str, Any]:
        """Decline the passkey setup prompt and continue the login flow."""
        headers = self._get_mobile_safari_headers()

        data = {
            "username": email,
            "password": password,
            "rememberMe": False,
            "rid": rid,
            "disablePasskeyDemo": True,
        }

        url = f"{helper.Login_Base_Url(self._region)}/ciam/auth/disablePasskeyDemo"

        status, _, body = await self._login_request("post", url, "Passkey prompt skip", json=data, headers=headers)
        if status >= 400:
            raise MBAuthError(f"Passkey prompt skip failed: {status} - {body}")

        return json.loads(body)

    async def _submit_legal_consent(self, home_country: str, consent_country: str) -> dict[str, Any]:
        """Submit legal consent and get pre-login data."""
        headers = self._get_mobile_safari_headers()

        data = {
            "texts": {},
            "homeCountry": home_country,
            "consentCountry": consent_country,
        }

        url = f"{helper.Login_Base_Url(self._region)}/ciam/auth/toas/saveLoginConsent"

        async with self._session.post(url, json=data, headers=headers, proxy=SYSTEM_PROXY) as response:
            if response.status >= 400:
                error_text = await response.text()
                raise MBAuthError(f"legal_consent submission failed: {response.status} - {error_text}")

            return await response.json()

    async def _resume_authorization(self, resume_url: str, token: str) -> str:
        """Resume authorization and extract code."""
        headers = self._get_mobile_safari_headers()
        headers["accept"] = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"
        headers["content-type"] = "application/x-www-form-urlencoded"

        data = aiohttp.FormData({"token": token})

        try:
            async with self._session.post(
                f"{helper.Login_Base_Url(self._region)}{resume_url}",
                data=data,
                headers=headers,
                proxy=SYSTEM_PROXY,
                allow_redirects=False,
            ) as response:
                if response.status in (302, 301):
                    redirect_url = response.headers.get("location", "")
                    if redirect_url.startswith("rismycar://"):
                        return self._extract_code_from_redirect_url(redirect_url)

                raise MBAuthError(f"Unexpected response during authorization: {response.status}")

        except aiohttp.InvalidURL as e:
            # Handle custom scheme redirect
            error_str = str(e)
            if "rismycar://" in error_str:
                # Extract URL from error message
                start = error_str.find("'") + 1
                end = error_str.find("'", start)
                redirect_url = error_str[start:end]

                try:
                    return self._extract_code_from_redirect_url(redirect_url)
                except MBAuthError as extract_error:
                    raise MBAuthError("Authorization code not found in redirect URL") from extract_error

            raise MBAuthError(f"Unexpected URL error: {e}") from e

    async def _exchange_code_for_tokens(self, code: str) -> dict[str, Any]:
        """Exchange authorization code for access and refresh tokens."""
        if not self.code_verifier:
            raise MBAuthError("Code verifier not available for token exchange")

        headers = self._get_header()
        headers["Content-Type"] = "application/x-www-form-urlencoded"

        data = {
            "client_id": self.CLIENT_ID,
            "code": code,
            "code_verifier": self.code_verifier,
            "grant_type": "authorization_code",
            "redirect_uri": self.REDIRECT_URI,
        }

        # Convert to form data
        form_data = "&".join([f"{k}={urllib.parse.quote_plus(str(v))}" for k, v in data.items()])

        url = f"{helper.Login_Base_Url(self._region)}/as/token.oauth2"

        async with self._session.post(url, data=form_data, headers=headers, proxy=SYSTEM_PROXY) as response:
            if response.status >= 400:
                error_text = await response.text()
                raise MBAuthError(f"Token exchange failed: {response.status} - {error_text}")

            return await response.json()

    async def request_access_token_with_pin(self, email: str, pin: str, nonce: str):
        """Request the access token using the Pin."""
        url = f"{helper.Login_Base_Url(self._region)}/as/token.oauth2"

        username = email
        if self._region == REGION_CHINA and email.isdigit():
            # The China CIAM expects the E.164 form for phone accounts; without
            # the +86 prefix the password grant is rejected with invalid_grant.
            username = f"+86{email}"
        encoded_email = urllib.parse.quote_plus(username, safe="@")

        data = (
            f"client_id={helper.Login_App_Id(self._region)}&grant_type=password&username={encoded_email}&password={nonce}:{pin}"
            "&scope=openid email phone profile offline_access ciam-uid"
        )

        headers = self._get_header()
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        headers["Stage"] = "prod"
        headers["X-Device-Id"] = self._device_guid
        headers["X-Request-Id"] = str(uuid.uuid4())

        token_info = await self._async_request("post", url, data=data, headers=headers)

        if token_info is not None:
            token_info = self._add_custom_values_to_token_info(token_info)
            self._save_token_info(token_info)
            self.token = token_info
            return token_info

        return None

    async def request_pin(self, email: str, nonce: str, captcha_token: str | None = None):
        """Initiate a PIN request.

        In China ``POST /v1/login`` is guarded by a YiDun slide captcha: the
        request body must carry ``captchaProvider`` and a fresh
        ``captchaToken`` (the ``validate`` value returned by the captcha SDK),
        otherwise the BFF answers 418/400 and no PIN is sent.
        """
        _LOGGER.info("Start request PIN %s", LogHelper.Mask_email(email))
        _LOGGER.debug("PIN preflight request 1")
        await self._app_version.async_refresh(self._session, force=True)
        headers = self._get_header()
        url = f"{helper.Rest_url(self._region)}/v1/config"
        await self._async_request(
            "get", url, headers=headers, timeout=aiohttp.ClientTimeout(total=CONFIG_PREFLIGHT_TIMEOUT)
        )

        _LOGGER.info("PIN request")
        url = f"{helper.Rest_url(self._region)}/v1/login"
        payload: dict[str, Any] = {"emailOrPhoneNumber": email, "nonce": nonce}

        if self._region == REGION_CHINA:
            payload["countryCode"] = CHINA_COUNTRY_CODE
            payload["captchaProvider"] = CHINA_CAPTCHA_PROVIDER
            if captcha_token:
                payload["captchaToken"] = captcha_token
            else:
                _LOGGER.warning("China PIN request without captcha token - the BFF will reject it")
        else:
            payload["countryCode"] = DEFAULT_COUNTRY_CODE

        data = json.dumps(payload)
        headers = self._get_header()
        try:
            return await self._async_request("post", url, data=data, headers=headers)
        except MBAuthError as err:
            if BFF_INVALID_USERNAME_CODE in err.error_codes:
                invalid_username = MBInvalidUsernameError(str(err))
                invalid_username.error_codes = err.error_codes
                raise invalid_username from err
            raise

    async def async_refresh_access_token(self, refresh_token: str, is_retry: bool = False):
        """Refresh the access token."""
        _LOGGER.info("Start async_refresh_access_token() with refresh_token")

        _LOGGER.debug("Auth token refresh preflight request 1")
        await self._app_version.async_refresh(self._session, force=True)
        headers = self._get_header()
        url = f"{helper.Rest_url(self._region)}/v1/config"
        await self._async_request(
            "get", url, headers=headers, timeout=aiohttp.ClientTimeout(total=CONFIG_PREFLIGHT_TIMEOUT)
        )

        url = f"{helper.Login_Base_Url(self._region)}/as/token.oauth2"
        data = f"grant_type=refresh_token&refresh_token={refresh_token}"

        headers = self._get_header()
        headers["Content-Type"] = "application/x-www-form-urlencoded"
        headers["X-Device-Id"] = self._device_guid
        headers["X-Request-Id"] = str(uuid.uuid4())

        token_info = None
        try:
            token_info = await self._async_request(method="post", url=url, data=data, headers=headers)

        except MBAuthError:
            if is_retry:
                if self._config_entry and self._config_entry.data:
                    new_config_entry_data = deepcopy(dict(self._config_entry.data))
                    new_config_entry_data.pop("token", None)
                    self._hass.config_entries.async_update_entry(self._config_entry, data=new_config_entry_data)
                raise

        if token_info is not None:
            if "refresh_token" not in token_info:
                token_info["refresh_token"] = refresh_token
            token_info = self._add_custom_values_to_token_info(token_info)
            self._save_token_info(token_info)
            self.token = token_info

        return token_info

    async def async_get_cached_token(self):
        """Get a cached auth token."""
        # _LOGGER.debug("Start async_get_cached_token()")
        token_info: dict[str, any]

        if self.token:
            token_info = self.token
        elif self._config_entry and self._config_entry.data and "token" in self._config_entry.data:
            token_info = self._config_entry.data["token"]
        else:
            _LOGGER.warning("No token information - reauth required")
            return None

        if self.is_token_expired(token_info):
            async with self._get_token_lock:
                if not self.is_token_expired(self.token or token_info):
                    token_info = self.token
                else:
                    _LOGGER.debug("%s token expired -> start refresh", __name__)
                    if not token_info or "refresh_token" not in token_info:
                        _LOGGER.warning("Refresh token is missing - reauth required")
                        return None

                    token_info = await self.async_refresh_access_token(token_info["refresh_token"], is_retry=False)

        self.token = token_info
        return token_info

    @classmethod
    def is_token_expired(cls, token_info) -> bool:
        """Check if the token is expired."""
        if token_info is not None:
            now = int(time.time())
            return token_info["expires_at"] - now < 60
        return True

    def _save_token_info(self, token_info):
        """Save token info."""
        if self._config_entry:
            _LOGGER.debug(
                "Start _save_token_info() to config_entry %s",
                self._config_entry.entry_id,
            )

            new_config_entry_data = deepcopy(dict(self._config_entry.data))
            new_config_entry_data["token"] = token_info

            # Ensure device_guid is preserved
            if self._device_guid:
                new_config_entry_data["device_guid"] = self._device_guid

            self._hass.config_entries.async_update_entry(self._config_entry, data=new_config_entry_data)

    @classmethod
    def _add_custom_values_to_token_info(cls, token_info):
        """Add custom values to token info."""
        token_info["expires_at"] = int(time.time()) + token_info["expires_in"]
        return token_info

    def _get_header(self):
        """Get headers with Session-ID."""
        if not self._sessionid:
            self._sessionid = str(uuid.uuid4())

        header = {
            "Ris-Os-Name": RIS_OS_NAME,
            "Ris-Os-Version": RIS_OS_VERSION,
            "Ris-Sdk-Version": RIS_SDK_VERSION,
            "X-Locale": DEFAULT_LOCALE,
            "X-Trackingid": str(uuid.uuid4()),
            "X-Sessionid": self._sessionid,
            "User-Agent": WEBSOCKET_USER_AGENT,
            "Content-Type": "application/json",
            "Accept-Language": "en-GB",
        }

        return self._get_region_header(header)

    def _get_region_header(self, header):
        """Get region-specific headers."""
        return self._app_version.apply_oauth_headers(header)

    async def _async_request(self, method: str, url: str, data: str = "", **kwargs):
        """Make a request against the API."""
        kwargs.setdefault("headers", {})
        kwargs.setdefault("proxy", SYSTEM_PROXY)

        if not self._session or self._session.closed:
            device_guid = self._device_guid
            cookie_jar = aiohttp.CookieJar()
            cookie_jar.update_cookies({"CIAM.DEVICE": device_guid})
            self._session = async_create_clientsession(self._hass, verify_ssl=VERIFY_SSL, cookie_jar=cookie_jar)

        async with self._session.request(method, url, data=data, **kwargs) as resp:
            if resp.status >= 400:
                error_codes: tuple[str, ...] = ()
                try:
                    error = await resp.text()
                    error_json = json.loads(error)
                    if error_json:
                        error_message = f"Error requesting: {url} - {error_json['code']} - {error_json['errors']}"
                        raw_codes = error_json["code"]
                        error_codes = tuple(
                            str(code) for code in (raw_codes if isinstance(raw_codes, list) else [raw_codes])
                        )
                    else:
                        error_message = f"Error requesting: {url} - 0 - {error}"
                except (json.JSONDecodeError, KeyError):
                    error_message = f"Error requesting: {url} - 0 - {error}"

                if resp.status == 429:
                    # Throttled: neither the credentials nor the token are wrong,
                    # so surface a dedicated error the config flow can translate
                    # into a "wait hours, not minutes" message.  Logged at debug
                    # level: vehicle polling can hit this regularly.
                    raw_retry_after = resp.headers.get("Retry-After")
                    try:
                        retry_after = int(raw_retry_after) if raw_retry_after else None
                    except (TypeError, ValueError):
                        retry_after = None
                    hint = f" (retry after {retry_after}s)" if retry_after else ""
                    _LOGGER.debug("Rate limited by %s%s", url, hint)
                    raise MBRateLimitedError(f"Rate limited requesting: {url}{hint}")

                if resp.status not in AUTH_REJECTED_CODES:
                    # Keep the stored token: a 404 or 5xx does not mean it was rejected, and the
                    # response can be a whole HTML error page.
                    _LOGGER.debug(error_message)
                    raise MBAuthTemporaryError(f"Temporary error requesting: {url} - HTTP {resp.status}")

                _LOGGER.error(error_message)
                auth_error = MBAuthError(error_message)
                auth_error.error_codes = error_codes
                raise auth_error

            return await resp.json(content_type=None)
