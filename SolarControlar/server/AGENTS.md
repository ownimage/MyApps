# SolarControlar: architecture and working notes

## Purpose and runtime
Python application managing overnight charging and peak discharge of a GivEnergy
battery using Solcast forecasts and historical household usage. Development is on
Windows; deployment uses Docker on Linux, /app as the working directory, cron,
and Europe/London time. See README.md, Dockerfile, crontab_file and
forecast_pipeline.md. The Python package uses a src layout; scripts run directly
from src so sibling imports work. Dependencies are pinned in requirements.txt.

## Main components and flow
- src/solarcontrolar/givenergymodbus.py: async local Modbus transport, register
  decoding, snapshot and legacy PlantWrapper; serialises inverter access using
  an OS file lock. Direct polling reads IR0-59, HR0-59 and HR96 at address 0x11,
  port 8899 by default. Only single-phase DC-hybrid 2xxx decoding is supported;
  other layouts must be implemented and tested before enabling them.
- src/minute_poller.py: cron every minute; reads the inverter, records cumulative
  energy in minute_totals.json and instantaneous power in minute_power.json;
  produces solar_actuals.json and usage_actuals.json half-hour energy estimates.
  minute_poller_state.json persists versioned previous sample/boundary state.
- src/forecast_pipeline.py: daily 20:30 orchestration of
  solar_forecast_generator.py -> calc_error.py -> config_generator.py.
  Solcast forecasts are retained in solar_forecast_history.json; recent actuals
  calibrate the forecast multiplier in settings.json. Historical usage and
  forecasts determine charge_to_percentage in config.json.
- Battery flag setters use direct holding-register reads/writes: HR96 charge,
  HR59 discharge. They return False when already correct, True only after a
  changed value is confirmed by a fresh read, and raise on readback mismatch
  so the public setter retry policy can retry. Client and device lock are
  cleaned up on failures. ../../tests/test_battery_flags.py uses mocked transport;
  never exercise these writes on live hardware as a test.
- src/config_apply.py: every minute, applies overnight charge flags and evening
  discharge power budgets (HR314). This writes to real hardware; never run it
  as a development test.
- src/flask_app.py serves the monorepo SolarControlar/index.html and allowlisted
  public assets, plus JSON /api/dashboard; supports /solar and forwarded prefixes.
  The obsolete Flask template/static chart copies and root flask_app.py are removed.
- src/common/json_store.py: JSON persistence; relative paths resolve from the
  process working directory. src/filenames.py centralises script filenames.
  settings.py and common/dateHelper.py handle settings and dates.

## Energy and power contracts
- Power values are watts; cumulative totals and half-hour actuals are kWh.
  Solcast pv_estimate is kW, so a 30-minute forecast becomes kWh by dividing by 2.
- minute_totals.json is a series of cumulative readings, NOT energy used each
  minute. Differences are interval estimates. Do not sum cumulative readings.
- Solar total: unsigned 32-bit IR11/12 (library e_pv_total), high word first,
  divided by 10. Do NOT use IR45/46 for solar: the supplied history shows this
  counter increasing during battery discharge at zero PV power. Keep IR45/46
  separate for the existing usage balance below, regardless of the library's
  confusing e_pv_generation_total name.
- New minute_totals entries additionally record grid_import_total (IR32/33),
  grid_export_total (IR21/22), and ac_charge_total (IR27/28): unsigned 32-bit
  high word first, divided by 10, lifetime kWh. They are exposed on both
  InverterSnapshot and PlantWrapper. A missing counter is None/null, not zero.
  Old entries are preserved without invented backfill. No poller state version
  change is needed because solar/usage calculations have not changed.
- Usage estimate follows GivTCP's single-phase DC-hybrid load calculation:
  IR45/46 + grid import IR32/33 - grid export IR21/22 - AC charge IR27/28,
  each pair scaled by 0.1 kWh. Do not insert nominal battery capacity times SoC.
  See metering_review.md for evidence and important accuracy limits.
- Positive home power is consumption (IR42); positive grid power is import;
  positive battery power is discharge, negative is charging. Library grid-out
  has the opposite sign to the application's grid power.
- New minute entries carry usage_method=givtcp_dc_hybrid_v2 and
  solar_method=pv_ir11_12_v1. Existing entries
  have older/inconsistent semantics and are preserved for audit. Do not compute
  deltas across that transition. State version 3 automatically drops old anchors, including version 2
  anchors that used the old solar counter. Both counters need a new complete
  half-hour before publishing deltas after an upgrade.
- Half-hour keys identify interval START in inverter local wall time. Counters
  are interpolated at boundaries between polls at most 180 seconds apart. Only
  complete observed periods are published, rounded to 0.001 kWh (precision does
  not improve the counters' 0.1 kWh accuracy). Gaps/resets drop partial periods;
  invalid samples drop the anchor; duplicate/backwards timestamps are ignored.
- Local keys cannot distinguish the repeated autumn DST hour. Changing this
  requires a coordinated forecast/actual/UI schema migration.

## Development and verification
Server tests are owned by the main MyApps repository, not this server directory.
The single copies are ../../tests/test_battery_flags.py ../../tests/test_metering.py and ../../tests/test_kwh.py.
See ../AGENTS.md for the integration contract. From the MyApps repository root:

    .\node_modules\.bin\playwright.cmd test tests/solarcontrolar-server.spec.js --workers=2 --retries=0

The normal Playwright run includes all three Python unittest modules. The wrapper
prefers this server's venv, supports SOLARCONTROLAR_PYTHON, and attaches verbose
Python output to the Playwright report. Install requirements.txt in that Python
environment. To run unittest directly from the MyApps root, use the same Python:

    SolarControlar/server/venv/Scripts/python.exe -B -m unittest discover -s tests -p "test_*.py" -v

Tests use synthetic registers and isolated JSON stores; no network/hardware calls.
Do not start cron, the forecast pipeline, config_apply, or the Modbus module's
__main__ section during tests. The latter contacts hardware even for reads.

## Data and operational care
- envfile, .secret_key and API credentials are secrets; never print or commit
  them. envfile_template documents configuration names.
- Runtime JSON and log files can contain uncommitted user changes. Preserve them;
  do not reset, regenerate or bulk-format them as part of source changes.
- Old energy history cannot be reconstructed exactly from minute_totals.json:
  individual grid/AC charge counters and true PV IR11/12 were not retained
  in the older history (new samples now retain the grid/AC counters).
  The old solar series cannot be converted exactly to the true PV series. Negative historical
  home-power readings also prevent a trustworthy automatic power-based rebuild.
- JsonStore replaces whole documents atomically after successful serialization.
  Callers must explicitly use JsonStore.locked() for shared read/modify/write
  transactions; config_apply and minute_poller do this for their shared state.
  Operate one poller writer for the other history files. The Modbus lock protects
  device access only; acquire the state lock before the device lock.
- Source changes require deployment/rebuild of the running container before
  scheduled jobs use them. A local test pass is not live inverter validation.

## KWh API (2026-11-11)
- src/energy_data.py filters valid local date/time rows to those with nonempty usage_method and solar_method. GET /api/energy_values?period=day|month|year returns distinct available values, newest first. GET /api/energy_data?period=...&value=... returns only period, value, labels and five series (grid_import, grid_export, ac_charge, solar, usage). PrefixMiddleware supports both /api and /solar/api forms. Invalid period/value queries are 400 before reading history; missing history is empty and read/JSON errors produce a generic 500.
- Data comes exclusively from server/minute_totals.json. Day uses five-minute bins (maximum 288) relative to the first eligible observed sample. Month uses first-to-last observed daily differences; year uses first-to-last observed monthly differences. Calendar buckets without enough valid readings are null. Never sum lifetime totals. Counter jumps/drops greater than 1000 kWh and method transitions become gaps; do not bridge method changes or manufacture missing midnight readings.
- tests/test_kwh.py is invoked by the normal Playwright Python wrapper. Flask test_client exercises read-only endpoints; importing Flask in tests supplies an isolated dummy secret and never reads/writes the real .secret_key. Aggregation tests use inline synthetic history; do not contact the inverter.
- The user replaced the earlier synthetic minute_totals.json fixture with real server history on 2026-11-11. Preserve it; do not regenerate synthetic history or rewrite measured values as part of source changes.

- 2026-11-11: User authorized a server anomaly threshold. energy_data.py MAX_COUNTER_CHANGE_KWH=1000; only absolute adjacent valid counter changes strictly greater than 1000 kWh invalidate a series in Day/Month/Year. Exactly +/-1000 and small dips remain numeric; method compatibility and missing-value guards remain. Tests cover both directions and the exact boundary, plus Usage recovery after a 0.1 kWh dip. Tab display title is kWh (internal kwh ID unchanged). Deploy the updated server/src/energy_data.py to activate the threshold; Flask routes and metering/poller logic are unchanged.


### 2026-11-23 - Forecast validation, refresh and JSON writes
- Python source lives only in server/src; duplicate server-root Python files were removed after checking launch scripts and IDE configurations. The Flask Run Forecast action passes --refresh, while cron keeps a complete validated cached forecast to conserve Solcast quota. Empty, partial and non-finite cached days are fetched again. Solcast calls have connect/read timeouts and normal Exception failures.
- common/forecast_validation.py preserves the date -> HH:MM -> pv_estimate/pv_estimate10/pv_estimate90 schema. Convert aware period_end to UTC, subtract 30 minutes, then convert to settings timezone. Require a complete local day before writing. Local keys still cannot distinguish the repeated autumn hour; no schema migration was made.
- Stage 2 checks matching per-day slots and DST-adjusted expected counts (legacy lists retain count checks); incomplete history keeps the existing multiplier. forecast_error_window=3 retains the existing four-day comparison. Settings are constructed per instance; stage 3 reloads the multiplier after calibration. Missing usage history is warned about explicitly, preserving the existing zero fallback.
- common/json_store.py writes a same-directory temporary file, rejects NaN/Infinity, flushes then replaces the destination; failed serialization preserves the previous document. JSON remains indent=4 with unchanged keys/shape. Parse errors include filename, line and column. This prevents partial reads but does not lock whole read/modify/write cycles; simultaneous writers can still lose updates.
- Flask /api/run_forecast returns HTTP 500 for failed jobs and 504 for timeouts with text diagnostics, so the existing UI error branch enables retry instead of reporting success. No inverter writes are part of this pipeline.
- tests/test_forecast_pipeline.py (20 cases) is included in tests/solarcontrolar-server.spec.js. It covers cache recovery, timestamps, invalid input, calibration/DST, failed JSON writes, and the real three-stage flow in a temporary directory. Existing test_solar_web.py adds two mocked subprocess status/refresh checks. Normal backend wrapper and all 14 solarcontrolar-regression checks passed with retries=0; dedicated Superhero light/dark forecast-error screenshots passed and were visually checked.
- Windows mapped-drive sirv streams stalled both forecast browser tests before DOMContentLoaded. Start `node work/solar-tile-server.cjs` explicitly from the repository root, then use `--config=work/solar-tiles.config.cjs`; its managed command resolves from the config directory and cannot start itself. The buffered server on 8096/8097 passed. Do not mask this infrastructure issue with longer navigation timeouts.
- Live verification used envfile credentials in an isolated workspace: Solcast returned 97 rows, tomorrow had 48 half-hours and 1.27 kWh, target 100%. This checkout has no solar_actuals.json or usage_actuals.json, so calibration warnings and the unchanged multiplier are expected. No operational JSON was overwritten, no hardware/apply job was run, no frontend build bump was needed, and the full repository suite was not run.

### 2026-11-23 - Single backend source tree
- Removed the ten identical server-root Python files, including the empty __init__.py. Keep Python source only in SolarControlar/server/src. Cron, install.sh, Flask forecast launch, pyproject.toml, tests, and existing PyCharm launch entries already target src. Checked repository launch scripts and ignored IDE settings; corrected obsolete README/pipeline commands. Runtime data remains in server.
- All five integrated Python backend modules passed after deletion (Playwright chromium, workers=2, retries=0); git diff --check passed. No JSON/data files changed and no hardware jobs ran.

### 2026-12-12 - Evening discharge rate budgeting
- ConfigApply budgets energy above last_30mins_discharge_target until 18:30,
  also respecting the start_discharge_target -> 18:30 lower-bound trajectory.
  At 18:30 it budgets remaining energy above battery_min_kWh until 19:00.
  HR314 uses integer 1-100 percent; zero is unsupported. No protective HR59
  disable is added. The first successful in-window run sets the rate BEFORE
  enabling HR59, recording discharge_enabled_date once per local day.
- minute_poller_state.json discharge_control holds last_confirmed_rate_percent,
  last_confirmed_at and discharge_enabled_date. Both jobs lock the stable
  sibling .lock file for the complete transaction and preserve other fields;
  meter invalidation clears only meter fields. Never lock the device before
  state. Failed device commands do not advance confirmation state.
- Outside 16:00 <= time < 19:00, restore 100 before reading settings or charging.
  Cached confirmations suppress repeats; external/manual changes are not detected
  by this cache. A stopped server cannot restore the inverter.
- Optional settings.json discharge_rate_base_watts=5000 and
  max_discharge_watts=3600 default to the GIV-HY5.0 ratings. HR314 scaling still
  needs on-device verification; do not substitute measured peak watts as the
  percentage base without calibration. Existing inverter cutoff is untouched;
  1 percent can still discharge slowly below application targets.
- tests/test_config_apply.py covers budgeting, daily enable/restart, failure
  retries, restoration, meter preservation, a simulated full window and a
  two-process state transaction. It runs in solarcontrolar-server.spec.js with
  the other backend modules; all hardware is mocked and stores are temporary.

### 2026-12-12 - HR314 detection and Python 2.13.0 compatibility
- connect() and direct register reads do not populate Client.plant.capabilities.
  Changed HR314 writes must detect() on the SAME client before one_shot_command.
  Leave unchanged values and the universal HR59/HR96 flag path lightweight.
- givenergy-modbus 2.13.0 also excludes detected HYBRID_GEN3 from its AC-config
  write manifest. _DischargeRateClient locally adds ONLY HR314 for detected
  HYBRID_GEN3 / ARM 318 after a valid 1-100 register read. Do not spoof the
  model, edit site-packages, or expand other write permissions. Readback and
  failure cleanup/retries remain required. Revisit this adapter when upgrading
  the dependency; other firmware requires explicit support validation.
- tests/test_battery_flags.py runs the real library one_shot_command validation
  with mocked detection/execute. Plain AsyncMock(one_shot_command) missed both
  gate failures. Red reproduced the exact undetected error, then the detected
  Gen3 rejection; green covers restoration, restricted scope, invalid reads,
  detection failure, unchanged values and existing flag behavior. No hardware
  I/O is part of these tests.
