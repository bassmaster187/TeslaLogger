"""Home Assistant util stand-ins."""

from __future__ import annotations

import re
import unicodedata


def slugify(text: str, entities: dict | None = None) -> str:
    """Convert a string to a slug (same spirit as the HA helper)."""
    if not text:
        return ""
    value = unicodedata.normalize("NFKD", str(text)).encode("ascii", "ignore").decode("ascii")
    value = re.sub(r"[^\w\s-]", "", value.lower())
    return re.sub(r"[-\s]+", "-", value).strip("-_")
