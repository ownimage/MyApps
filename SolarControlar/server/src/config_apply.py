import asyncio
import datetime
import json
import logging
import math
import os
import sys

import pytz

from common.json_store import JsonStore
from common.logging_setup import setup_logging
from filenames import Filenames
from solarcontrolar.givenergymodbus import GivenergyModbus, InverterSnapshot

logger = logging.getLogger(__name__)


class ConfigApply:
    def __init__(self, config=JsonStore("config.json"), os=os, json=json, pytz=pytz, datetime=datetime, logger=logger, state=None):
        self.__config = config
        self.__os = os
        self.__json = json
        self.__pytz = pytz
        self.__datetime = datetime
        self.__logger = logger
        self.__state = state if state is not None else JsonStore(Filenames.MINUTE_POLLER_STATE_FILE.value)

    def get_settings(self):
        with open("settings.json", "r") as file:
            return self.__json.load(file)

    def get_current_time(self, timezone_str="Europe/London"):
        local_tz = self.__pytz.timezone(timezone_str)
        now = self.__datetime.datetime.now(local_tz)
        return now, now.strftime("%Y-%m-%d %H:%M:%S")

    async def charge_to_percentage(self, tolerance, formatted_date):
        target_percentage = self.__config.read()["charge_to_percentage"]
        data : InverterSnapshot = await GivenergyModbus().read_data_direct()
        battery_level = data.battery_soc
        enabled = battery_level <= target_percentage

        if abs(battery_level - target_percentage) > tolerance:
            changed = await GivenergyModbus().set_enable_charge(enabled)
            if changed:
                msg = f"{formatted_date} battery_level={battery_level} target_percentage={target_percentage} CHANGE set_timed_charge({enabled})"
            else:
                msg = f"{formatted_date} battery_level={battery_level} target_percentage={target_percentage} set_timed_charge({enabled})"
        else:
            msg = f"{formatted_date} battery_level={battery_level} is within tolerance={tolerance} of target_percentage={target_percentage} NO CHANGE"

        self.__logger.info(msg)
        return msg  # Allows assertion in unit tests

    @staticmethod
    def _number(value, name, minimum, maximum):
        if (isinstance(value, bool) or not isinstance(value, (int, float))
                or not math.isfinite(value) or not minimum <= value <= maximum):
            raise ValueError(f'{name} must be finite and in [{minimum}, {maximum}]')
        return float(value)

    async def _apply_rate(self, rate, state, formatted_date):
        control = state.get('discharge_control', {})
        if control.get('last_confirmed_rate_percent') == rate:
            return False
        changed = await GivenergyModbus().set_discharge_rate(rate)
        # False also confirms the hardware was already at the requested value.
        state['discharge_control'] = {**control, 'last_confirmed_rate_percent': rate,
                                      'last_confirmed_at': formatted_date}
        self.__state.write(state)
        self.__logger.info('%s discharge_rate=%s changed=%s', formatted_date, rate, changed)
        return changed

    async def limit_timed_export(self, settings, now, formatted_date, state):
        """Budget separately to 18:30 and 19:00, never spend the later reserve early.

        HR314 is percent of inverter rated power, not battery capacity/C-rate.
        Defaults describe the GIV-HY5.0; both watt settings can be calibrated.
        """
        capacity = self._number(settings['battery_capacity_kWh'], 'battery_capacity_kWh', 0.001, 1000)
        minimum = self._number(settings['battery_min_kWh'], 'battery_min_kWh', 0, capacity)
        floor = 100 * minimum / capacity
        start = self._number(settings['start_discharge_target'], 'start_discharge_target', floor, 100)
        reserve = self._number(settings['last_30mins_discharge_target'], 'last_30mins_discharge_target', floor, start)
        rated = self._number(settings.get('discharge_rate_base_watts', 5000), 'discharge_rate_base_watts', 1, 100000)
        maximum = self._number(settings.get('max_discharge_watts', 3600), 'max_discharge_watts', 1, rated)
        data = await GivenergyModbus().read_data_direct()
        soc = self._number(data.battery_soc, 'battery_soc', 0, 100)
        halfway = now.replace(hour=18, minute=30, second=0, microsecond=0)
        if now < halfway:
            deadline, target = halfway, reserve
        else:
            deadline, target = now.replace(hour=19, minute=0, second=0, microsecond=0), floor
        hours = (deadline - now).total_seconds() / 3600
        watts = min(maximum, max(0, (soc - target) * capacity * 10 / hours))
        if now < halfway:
            # Preserve the start -> 18:30 lower-bound trajectory too. Only
            # spend energy above its next poll target, even after a low-SoC
            # start or an unexpected household load.
            seconds_to_start = (halfway - now).total_seconds()
            next_seconds = max(0, seconds_to_start - 60)
            next_target = reserve + (start - reserve) * next_seconds / (150 * 60)
            one_minute_budget = max(0, (soc - next_target) * capacity * 10 * 60)
            watts = min(watts, one_minute_budget)
        # Round down so quantisation cannot intentionally overspend the budget.
        rate = max(1, min(100, math.floor(watts * 100 / rated + 1e-9)))
        await self._apply_rate(rate, state, formatted_date)
        control = state['discharge_control']
        today = now.date().isoformat()
        if control.get('discharge_enabled_date') != today:
            await GivenergyModbus().set_enable_discharge(True)
            control['discharge_enabled_date'] = today
            self.__state.write(state)
        msg = (f'{formatted_date} battery_level={soc} target_percentage={target} '
               f'deadline={deadline.isoformat()} budget_watts={watts:.1f} discharge_rate={rate}')
        self.__logger.info(msg)
        return msg


    @staticmethod
    def calc_limited_discharge_target(start_discharge_target, last_30mins_discharge_target, hour, minute):
        # for between 4 and 6:30
        if ((16 <= hour < 18) and (0 <= minute <= 59)) or (hour == 18 and 0 <= minute <= 30):
            f = ((hour - 16) * 60 + minute) / 150
            target = start_discharge_target + f * (last_30mins_discharge_target - start_discharge_target)
            return int(target)
        else:
            raise BaseException(f"Invalid hour={hour} or minute={minute}, or not in discharge window.")

    async def run(self):
        # A shared transaction lock prevents poller overwrites and overlapping
        # config jobs issuing the same daily enable. Always lock state first.
        with self.__state.locked():
            return await self._run_locked()

    async def _run_locked(self):
        now, formatted_date = self.get_current_time()
        hour = now.hour
        state = self.__state.read()
        if 16 <= hour < 19:
            return await self.limit_timed_export(self.get_settings(), now, formatted_date, state)
        # Restore even if settings.json is unavailable or overnight charging
        # returns early. Missing state requires one confirmed hardware check.
        await self._apply_rate(100, state, formatted_date)
        if 2 <= hour < 5:
            return await self.charge_to_percentage(self.get_settings()['tolerance_percent'], formatted_date)
        msg = f'{formatted_date} discharge rate restored/confirmed at 100%'
        self.__logger.info(msg)
        return msg


if __name__ == "__main__":
    setup_logging(stream=sys.stdout)

    class _ConfigApplyOnly(logging.Filter):
        def filter(self, record):
            return record.name == __name__

    for handler in logging.getLogger().handlers:
        handler.addFilter(_ConfigApplyOnly())

    asyncio.run(ConfigApply().run())
