"""System information stand-in for client.set_rlock_mode.

client.py only inspects ``installation_type`` and ``os_version`` (WSL check).
Reporting a non-WSL install keeps the rlock mode that HA normally uses.
"""

from __future__ import annotations

import platform


async def async_get_system_info(hass) -> dict:
    """Return a minimal system info dict."""
    return {
        "installation_type": "standalone",
        "version": "2026.1.0",
        "python_version": platform.python_version(),
        "os_name": platform.system(),
        "arch": platform.machine(),
    }
