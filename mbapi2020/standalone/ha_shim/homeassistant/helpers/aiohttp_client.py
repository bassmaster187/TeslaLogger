"""aiohttp session factory matching the two HA helpers upstream imports."""

from __future__ import annotations

import aiohttp


def _new_session(verify_ssl: bool, cookie_jar: aiohttp.CookieJar | None) -> aiohttp.ClientSession:
    """Create a client session honoring the verify_ssl flag."""
    kwargs = {"connector": aiohttp.TCPConnector(ssl=bool(verify_ssl))}
    if cookie_jar is not None:
        kwargs["cookie_jar"] = cookie_jar
    return aiohttp.ClientSession(**kwargs)


def async_get_clientsession(hass, verify_ssl: bool = True) -> aiohttp.ClientSession:
    """Return one shared session per hass object, recreated when closed."""
    cache: dict = hass.data.setdefault("shim_http_sessions", {})
    key = bool(verify_ssl)
    session = cache.get(key)
    if session is None or session.closed:
        session = _new_session(key, None)
        cache[key] = session
    return session


def async_create_clientsession(
    hass,
    verify_ssl: bool = True,
    cookie_jar: aiohttp.CookieJar | None = None,
    timeout=None,
) -> aiohttp.ClientSession:
    """Create a fresh session, as oauth.py expects for its login flow."""
    return _new_session(verify_ssl, cookie_jar)
