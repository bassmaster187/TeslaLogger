"""Minimal Home Assistant stand-in for running mbapi2020 without Home Assistant.

This package is NOT part of the upstream integration. It exists only so the
upstream modules (client.py, oauth.py, websocket.py, ...) can be imported and
driven from ``standalone/main.py`` without a real Home Assistant install.
Upstream never touches this tree, so merging upstream stays conflict-free.
"""

__version__ = "2026.1.0"
