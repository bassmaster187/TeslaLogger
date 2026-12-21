# mbapi2020 (vendored fork snapshot)

Python backend for the Mercedes integration (`TeslaLogger/Mercedes/`).
`MercedesDaemon` starts `standalone/main.py` from `/etc/mbapi2020/standalone`
in the Docker image (see the `COPY mbapi2020 /etc/mbapi2020` line in `Dockerfile`).

- Upstream: https://github.com/ReneNulschDE/mbapi2020 (Home Assistant integration,
  do not modify `custom_components/` beyond fork commits made upstream)
- Fork: https://github.com/bassmaster187/mbapi2020 — the fork layer lives in
  `standalone/` (daemon, HomeAssistant shim, JSON writer, `listcars.py` for the
  admin wizard)
- This snapshot: fork commit `c0502aa` plus the standalone logging tweaks
  (webapi 403 noise suppression, Teslalogger-side timestamps)

This directory is a plain vendored copy (like `lucidapi/`), not a submodule.
To update: commit the change in the fork repo, then refresh the runtime parts
here (`custom_components/`, `standalone/` without `__pycache__`, `mbapi_data/`,
`mbapi_out/`, `config.yaml`) and rebuild the Docker image.

Requirements are installed in the base image (see `Dockerfile-Base`:
aiohttp, awesomeversion, voluptuous, PyYAML; protobuf was already present).
