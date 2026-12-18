"""Config validation stand-in.

Any ``cv.something`` resolves to a permissive callable so module-level schema
definitions keep importing; validation is irrelevant without a config flow.
"""

from __future__ import annotations


def _passthrough(value):
    """Accept any value."""
    return value


def _factory(*args, **kwargs):
    """Act like a validator factory (cv.has_at_least_one_key(...)) -> callable."""
    return _passthrough


def __getattr__(name: str):
    """Return a permissive validator for every requested name (PEP 562).

    Works both ways upstream uses cv: directly as a validator (cv.string) and
    as a factory whose result is composed into vol.All (cv.has_at_least_one_key).
    """
    if name.startswith("__"):
        raise AttributeError(name)
    return _factory
