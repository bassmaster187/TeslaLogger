"""Detect gaps in the local .proto definitions against incoming wire payloads."""

from __future__ import annotations

from collections.abc import Iterator
import logging
import os

from google.protobuf import descriptor_pb2

LOGGER = logging.getLogger(__name__)

_WIRE_TYPES = {0: "varint", 1: "fixed64", 2: "length-delimited", 5: "fixed32"}

# A server-side field we do not know yet usually arrives on every message of
# its kind - field 28 of PushMessage showed up once per pending-command cycle,
# roughly every 35 seconds. Report each distinct finding once at WARNING and
# keep the repeats at DEBUG, so the log stays readable without losing the
# frequency information for anyone running the integration in debug mode.
_SEEN_UNKNOWN_FIELDS: set[tuple[str, str, int, str]] = set()


def _probe_unknown_fields_api() -> bool:
    """Verify that UnknownFields() is actually callable on a real message.

    The C++/upb backend protobuf >= 4 ships by default removed UnknownFields().
    Setting PROTOCOL_BUFFERS_PYTHON_IMPLEMENTATION=python before HA starts is
    *meant* to restore it but doesn't always — newer protobuf releases ship
    without the pure-Python module at all. So we probe the actual API instead
    of trusting the env var.
    """
    probe = descriptor_pb2.FileDescriptorProto()
    try:
        probe.UnknownFields()  # raises on upb, returns empty set on pure-python
    except (AttributeError, NotImplementedError):
        return False
    except Exception as err:  # noqa: BLE001 - diagnostic must not crash the pipeline
        LOGGER.debug("UnknownFields() probe raised %s; assuming unavailable", err)
        return False
    return True


_DEEP_SCAN_ENABLED = _probe_unknown_fields_api()

LOGGER.debug(
    "proto_diag startup: PROTOCOL_BUFFERS_PYTHON_IMPLEMENTATION=%s, UnknownFields() callable=%s",
    os.environ.get("PROTOCOL_BUFFERS_PYTHON_IMPLEMENTATION", "<unset>"),
    _DEEP_SCAN_ENABLED,
)


def deep_scan_enabled() -> bool:
    """Return True if the per-field unknown-field walker can run."""
    return _DEEP_SCAN_ENABLED


def warn_on_roundtrip_mismatch(message, raw_bytes: bytes, label: str) -> None:
    """Compare reserialized size against the raw wire bytes.

    A mismatch implies the parser dropped information — typically because a
    field is missing from the local .proto, or its type does not match the
    wire type the server uses. Always runs; no backend requirement.
    """
    try:
        rebuilt_len = len(message.SerializeToString())
    except Exception as err:  # noqa: BLE001 - diagnostic must not crash the pipeline
        LOGGER.debug("Roundtrip serialize failed for %s: %s", label, err)
        return

    raw_len = len(raw_bytes)
    if rebuilt_len != raw_len:
        LOGGER.warning(
            "Proto roundtrip size mismatch for %s: raw=%d reserialized=%d delta=%d — "
            "local .proto definition likely incomplete",
            label,
            raw_len,
            rebuilt_len,
            rebuilt_len - raw_len,
        )


def _iter_unknown_fields(message, path: str) -> Iterator[tuple[str, int, str]]:
    """Walk message recursively, yielding (path, field_number, wire_type)."""
    here = path or message.DESCRIPTOR.full_name

    try:
        unknown = message.UnknownFields()
    except (AttributeError, NotImplementedError):
        # upb / C++ backend — silently skip; warn_on_unknown_fields() already
        # gates on deep_scan_enabled() so we won't get here in practice.
        return

    for field in unknown:
        yield (
            here,
            field.field_number,
            _WIRE_TYPES.get(field.wire_type, str(field.wire_type)),
        )

    for descriptor, value in message.ListFields():
        if descriptor.type != descriptor.TYPE_MESSAGE:
            continue
        sub = f"{here}.{descriptor.name}"
        if descriptor.label == descriptor.LABEL_REPEATED:
            mt = descriptor.message_type
            if mt and mt.GetOptions().map_entry:
                for key, val in value.items():
                    yield from _iter_unknown_fields(val, f"{sub}[{key!r}]")
            else:
                for i, item in enumerate(value):
                    yield from _iter_unknown_fields(item, f"{sub}[{i}]")
        else:
            yield from _iter_unknown_fields(value, sub)


def warn_on_unknown_fields(message, *, label: str) -> None:
    """Log one warning per unknown field. No-op unless deep scan is enabled."""
    if not _DEEP_SCAN_ENABLED:
        return
    for path, num, wire in _iter_unknown_fields(message, ""):
        LOGGER.warning(
            "Unknown proto field in %s: %s field=%d wire=%s — .proto definition incomplete",
            label,
            path,
            num,
            wire,
        )


# --- Wire-format scanner -------------------------------------------------
#
# Backend-independent fallback that walks the raw wire bytes and reports any
# tag whose field number is not in the local descriptor. Works on upb, pure
# Python, and C++ backends because it never calls a protobuf API beyond
# DESCRIPTOR introspection.


def _decode_varint(buf: bytes, pos: int) -> tuple[int, int]:
    """Decode a protobuf varint starting at ``pos``; return (value, new_pos)."""
    result = 0
    shift = 0
    while pos < len(buf):
        byte = buf[pos]
        pos += 1
        result |= (byte & 0x7F) << shift
        if not (byte & 0x80):
            return result, pos
        shift += 7
        if shift >= 64:
            raise ValueError("varint too long")
    raise ValueError("varint truncated")


def _iter_unknown_fields_wire(raw: bytes, descriptor, path: str) -> Iterator[tuple[str, int, str, bytes | int | None]]:
    """Walk ``raw`` bytes against ``descriptor``; yield (path, field_number, wire_type, sample)."""
    pos = 0
    end = len(raw)
    fields_by_number = {f.number: f for f in descriptor.fields} if descriptor else {}

    while pos < end:
        try:
            tag, pos = _decode_varint(raw, pos)
        except ValueError:
            return
        field_number = tag >> 3
        wire_type = tag & 0x7

        payload: bytes | None = None
        scalar_sample: int | None = None
        if wire_type == 0:  # varint
            try:
                scalar_sample, pos = _decode_varint(raw, pos)
            except ValueError:
                return
        elif wire_type == 1:  # fixed64
            pos += 8
        elif wire_type == 2:  # length-delimited
            try:
                length, pos = _decode_varint(raw, pos)
            except ValueError:
                return
            payload = raw[pos : pos + length]
            pos += length
        elif wire_type == 5:  # fixed32
            pos += 4
        else:
            # groups (3/4) are obsolete in proto3 — bail out instead of guessing
            return

        field = fields_by_number.get(field_number)
        if field is None:
            sample = payload if payload is not None else scalar_sample
            yield (
                path or descriptor.full_name,
                field_number,
                _WIRE_TYPES.get(wire_type, str(wire_type)),
                sample,
            )
            continue

        if (
            wire_type == 2
            and payload is not None
            and field.type == field.TYPE_MESSAGE
            and field.message_type is not None
        ):
            sub_path = f"{path}.{field.name}" if path else f"{descriptor.full_name}.{field.name}"
            yield from _iter_unknown_fields_wire(payload, field.message_type, sub_path)


def _describe_nested(payload: bytes) -> str:
    """Best-effort: read an unknown length-delimited payload as a submessage.

    Returns a compact tag listing, or "" when the bytes do not parse cleanly as
    protobuf. Strings and opaque bytes normally fail that check, which is the
    point — only a real nested message gets annotated. Saves decoding the hex
    by hand to find out what a new field actually carries.
    """
    if not payload:
        return ""

    parts: list[str] = []
    pos = 0
    end = len(payload)
    while pos < end:
        try:
            tag, pos = _decode_varint(payload, pos)
        except ValueError:
            return ""
        field_number = tag >> 3
        wire_type = tag & 0x7
        if field_number == 0:
            return ""

        if wire_type == 0:
            try:
                value, pos = _decode_varint(payload, pos)
            except ValueError:
                return ""
            parts.append(f"{field_number}:varint={value}")
        elif wire_type == 1:
            pos += 8
            parts.append(f"{field_number}:fixed64")
        elif wire_type == 2:
            try:
                length, pos = _decode_varint(payload, pos)
            except ValueError:
                return ""
            pos += length
            parts.append(f"{field_number}:bytes[{length}]")
        elif wire_type == 5:
            pos += 4
            parts.append(f"{field_number}:fixed32")
        else:
            # groups (3/4) are obsolete in proto3 — do not guess
            return ""

        if pos > end:
            # truncated: the payload is not a self-contained message
            return ""

    if not parts:
        return ""
    return " nested={" + ", ".join(parts) + "}"


def _format_sample(sample: bytes | int | None) -> str:
    if sample is None:
        return ""
    if isinstance(sample, int):
        return f" value={sample}"
    # length-delimited — show hex (limited to a reasonable length so logs stay readable)
    truncated = sample[:64]
    suffix = "…" if len(sample) > 64 else ""
    return f" payload[{len(sample)}]={truncated.hex()}{suffix}{_describe_nested(sample)}"


# Unknown fields that are known and deliberately left undefined, by path. They
# are reported at DEBUG only, so they do not raise a warning on every start.
# VehicleStatusUpdate 278-281: new attributes the backend sends for every car,
# so far without a value (status VALUE_NOT_RECEIVED / VALUE_NOT_AVAILABLE).
# 278 and 279 carry a distance unit, 281 an electricity consumption unit, 280
# none. Their names are not known yet; define them once they are.
KNOWN_UNDEFINED_FIELDS: dict[str, frozenset[int]] = {
    "proto.PushMessage.vehicle_status_updates.vehicle_status_updates.value": frozenset({278, 279, 280, 281}),
}


def reset_seen_unknown_fields() -> None:
    """Forget which unknown fields were already reported (for tests)."""
    _SEEN_UNKNOWN_FIELDS.clear()


def warn_on_unknown_fields_from_bytes(raw: bytes, descriptor, *, label: str) -> int:
    """Backend-independent unknown-field scanner; returns number of unknowns found."""
    found = 0
    try:
        for path, num, wire, sample in _iter_unknown_fields_wire(raw, descriptor, ""):
            found += 1
            if num in KNOWN_UNDEFINED_FIELDS.get(path, ()):
                LOGGER.debug(
                    "Known undefined proto field in %s: %s field=%d wire=%s%s",
                    label,
                    path,
                    num,
                    wire,
                    _format_sample(sample),
                )
                continue
            key = (label, path, num, wire)
            first_sighting = key not in _SEEN_UNKNOWN_FIELDS
            _SEEN_UNKNOWN_FIELDS.add(key)
            LOGGER.log(
                logging.WARNING if first_sighting else logging.DEBUG,
                "Unknown proto field in %s: %s field=%d wire=%s%s — .proto definition incomplete",
                label,
                path,
                num,
                wire,
                _format_sample(sample),
            )
    except Exception as err:  # noqa: BLE001 - diagnostic must not crash the pipeline
        LOGGER.debug("Wire-format scan failed for %s: %s", label, err)
    return found


def diagnose_proto_message(message, raw_bytes: bytes, descriptor, *, label: str) -> None:
    """Run the unknown-field scanner, then log a roundtrip size mismatch at DEBUG.

    The size mismatch says nothing about unknown fields: the parser keeps them
    and writes them back on reserialize. What it measures is proto3
    default-omission - the server sends ``value: 0`` explicitly and
    reserialization drops it. That is cosmetic, and blaming it on the unknown
    fields found in the same message sent people looking for a cause that was
    not there. Unknown fields are reported by the scanner on their own.
    """
    warn_on_unknown_fields_from_bytes(raw_bytes, descriptor, label=label)

    try:
        rebuilt_len = len(message.SerializeToString())
    except Exception as err:  # noqa: BLE001 - diagnostic must not crash the pipeline
        LOGGER.debug("Roundtrip serialize failed for %s: %s", label, err)
        return

    raw_len = len(raw_bytes)
    if rebuilt_len == raw_len:
        return

    LOGGER.debug(
        "Proto roundtrip size mismatch for %s: raw=%d reserialized=%d delta=%d — explicitly sent default values",
        label,
        raw_len,
        rebuilt_len,
        rebuilt_len - raw_len,
    )


def log_diagnostic_status() -> None:
    """Log once at integration startup so the user knows which mode is active."""
    if _DEEP_SCAN_ENABLED:
        LOGGER.info("Proto diagnostic deep scan enabled (pure-Python protobuf backend)")
    else:
        LOGGER.debug(
            "Proto diagnostic deep scan disabled — set "
            "PROTOCOL_BUFFERS_PYTHON_IMPLEMENTATION=python before HA start to enable "
            "per-field unknown-field detection"
        )
