import sys
import tempfile
import subprocess
import unittest
from datetime import datetime, timedelta
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock, patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'SolarControlar/server/src'))
from config_apply import ConfigApply
from common.json_store import JsonStore
from minute_poller import MinutePoller


class DischargeControlTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.state = JsonStore(str(Path(self.temp.name) / 'state.json'))
        self.state.write({'version': 3, 'last_sample': {'keep': True}})
        self.modbus = SimpleNamespace(read_data_direct=AsyncMock(return_value=SimpleNamespace(battery_soc=14)),
                                      set_discharge_rate=AsyncMock(return_value=True),
                                      set_enable_discharge=AsyncMock(return_value=True),
                                      set_enable_charge=AsyncMock(return_value=True))
        patcher = patch('config_apply.GivenergyModbus', return_value=self.modbus)
        patcher.start()
        self.addCleanup(patcher.stop)
        self.app = ConfigApply(state=self.state)
        self.settings = dict(tolerance_percent=1, start_discharge_target=80,
                             last_30mins_discharge_target=30, battery_min_kWh=1,
                             battery_capacity_kWh=10)
        self.app.get_settings = lambda: self.settings
        self.day = datetime.now().replace(hour=16, minute=0, second=0, microsecond=0)

    async def run_at(self, hour, minute=0, day=None):
        now = (day or self.day).replace(hour=hour, minute=minute)
        self.app.get_current_time = lambda: (now, now.isoformat())
        return await self.app.run()

    async def test_late_start_enables_once_per_day_after_setting_rate(self):
        events = []
        self.modbus.set_discharge_rate.side_effect = lambda rate: events.append(('rate', rate))
        self.modbus.set_enable_discharge.side_effect = lambda enabled: events.append(('enable', enabled))
        await self.run_at(18, 30)
        await self.run_at(18, 30)
        self.assertEqual(events, [('rate', 16), ('enable', True)])
        self.assertEqual(self.state.read()['last_sample'], {'keep': True})
        await self.run_at(18, 30, self.day + timedelta(days=1))
        self.assertEqual(self.modbus.set_enable_discharge.await_count, 2)

    async def test_final_half_hour_spreads_remaining_energy(self):
        self.modbus.read_data_direct.return_value.battery_soc = 20
        await self.run_at(18, 30)
        self.modbus.set_discharge_rate.assert_awaited_once_with(40)

    async def test_floor_uses_minimum_rate_without_disabling(self):
        self.modbus.read_data_direct.return_value.battery_soc = 5
        await self.run_at(18, 59)
        self.modbus.set_discharge_rate.assert_awaited_once_with(1)
        self.modbus.set_enable_discharge.assert_awaited_once_with(True)

    async def test_restore_once_at_1900_without_reading_soc_or_settings(self):
        self.app.get_settings = lambda: (_ for _ in ()).throw(ValueError('bad settings'))
        await self.run_at(19)
        await self.run_at(20)
        self.modbus.set_discharge_rate.assert_awaited_once_with(100)
        self.modbus.read_data_direct.assert_not_awaited()
        self.modbus.set_enable_discharge.assert_not_awaited()

    async def test_failed_restore_is_retried_and_not_cached(self):
        self.modbus.set_discharge_rate.side_effect = [OSError('offline'), True]
        with self.assertRaises(OSError):
            await self.run_at(19)
        self.assertNotIn('discharge_control', self.state.read())
        await self.run_at(19, 1)
        self.assertEqual(self.modbus.set_discharge_rate.await_count, 2)

    async def test_failed_enable_is_retried_without_resending_rate(self):
        self.modbus.set_enable_discharge.side_effect = [OSError('offline'), True]
        with self.assertRaises(OSError):
            await self.run_at(18, 30)
        await self.run_at(18, 30)
        self.assertEqual(self.modbus.set_discharge_rate.await_count, 1)
        self.assertEqual(self.modbus.set_enable_discharge.await_count, 2)

    async def test_early_trajectory_and_maximum_power(self):
        self.modbus.read_data_direct.return_value.battery_soc = 80
        await self.run_at(16)
        self.modbus.set_discharge_rate.assert_awaited_once_with(40)
        self.modbus.read_data_direct.return_value.battery_soc = 100
        await self.run_at(18, 10)
        self.assertEqual(self.modbus.set_discharge_rate.await_args.args, (72,))

    async def test_1830_reserve_is_excluded_from_earlier_budget(self):
        self.modbus.read_data_direct.return_value.battery_soc = 70
        await self.run_at(17)
        # 4 kWh above the 30% reserve over 1.5 hours = 2.667 kW, not
        # the larger budget obtained by targeting the 10% final floor.
        self.modbus.set_discharge_rate.assert_awaited_once_with(53)
        self.settings['last_30mins_discharge_target'] = 45
        await self.run_at(17)
        self.assertEqual(self.modbus.set_discharge_rate.await_args.args, (33,))

    async def test_below_start_target_waits_for_trajectory(self):
        self.modbus.read_data_direct.return_value.battery_soc = 60
        await self.run_at(16)
        self.modbus.set_discharge_rate.assert_awaited_once_with(1)

    async def test_invalid_soc_does_not_enable_or_write(self):
        self.modbus.read_data_direct.return_value.battery_soc = None
        with self.assertRaises(ValueError):
            await self.run_at(16)
        self.modbus.set_discharge_rate.assert_not_awaited()
        self.modbus.set_enable_discharge.assert_not_awaited()

    async def test_restore_precedes_overnight_charge(self):
        events = []
        self.modbus.set_discharge_rate.side_effect = lambda rate: events.append(('rate', rate))
        self.app.charge_to_percentage = AsyncMock(side_effect=lambda *args: events.append(('charge', True)))
        await self.run_at(2)
        self.assertEqual(events, [('rate', 100), ('charge', True)])

    async def test_restart_reuses_confirmed_state(self):
        await self.run_at(18, 30)
        self.app = ConfigApply(state=JsonStore(self.state._filepath))
        self.app.get_settings = lambda: self.settings
        await self.run_at(18, 30)
        self.assertEqual(self.modbus.set_discharge_rate.await_count, 1)
        self.assertEqual(self.modbus.set_enable_discharge.await_count, 1)

    async def test_full_window_retains_1830_reserve_then_spends_final_budget(self):
        self.settings['last_30mins_discharge_target'] = 25
        soc, rate = 80.0, 100
        for minute in range(180):
            if minute == 150:
                self.assertGreaterEqual(soc, 25)
                self.assertLess(soc, 25.5)
            self.modbus.read_data_direct.return_value.battery_soc = soc
            now = self.day + timedelta(minutes=minute)
            self.app.get_current_time = lambda now=now: (now, now.isoformat())
            await self.app.run()
            rate = self.state.read()['discharge_control']['last_confirmed_rate_percent']
            soc -= rate / 100 * 5000 / 1000 / 60 / 10 * 100
        self.assertGreaterEqual(soc, 10)
        self.assertLess(soc, 10.5)
        self.modbus.set_enable_discharge.assert_awaited_once_with(True)

    async def test_poller_preserves_control_on_valid_and_invalid_samples(self):
        self.state.write({'discharge_control': {'last_confirmed_rate_percent': 25}})
        poller = MinutePoller()
        poller._MinutePoller__state = self.state
        sample = SimpleNamespace(date_str=self.day.date().isoformat(), time_str='16:00:00',
                                 generation_total=100, consumption_total=200,
                                 grid_import_total=None, grid_export_total=None, ac_charge_total=None)
        with patch.object(poller, '_store_minute_value'):
            poller._save_meter_data_latest(sample)
        self.assertEqual(self.state.read()['discharge_control']['last_confirmed_rate_percent'], 25)
        sample.generation_total = None
        poller._save_meter_data_latest(sample)
        self.assertEqual(self.state.read(), {'discharge_control': {'last_confirmed_rate_percent': 25}})


class StateLockTests(unittest.TestCase):
    def test_separate_processes_do_not_lose_updates(self):
        with tempfile.TemporaryDirectory() as directory:
            filename = str(Path(directory) / 'state.json')
            store = JsonStore(filename)
            store.write({'count': 0, 'discharge_control': {'last_confirmed_rate_percent': 25}})
            code = '''
import sys, time
sys.path.insert(0, sys.argv[1])
from common.json_store import JsonStore
store = JsonStore(sys.argv[2])
for i in range(10):
    with store.locked():
        state = store.read()
        time.sleep(0.01)
        state['count'] += 1
        store.write(state)
'''
            source = str(Path(__file__).resolve().parents[1] / 'SolarControlar/server/src')
            processes = [subprocess.Popen([sys.executable, '-B', '-c', code, source, filename],
                                          stdout=subprocess.PIPE, stderr=subprocess.PIPE) for _ in range(2)]
            try:
                for process in processes:
                    output, error = process.communicate(timeout=30)
                    self.assertEqual(process.returncode, 0, (output, error))
            finally:
                for process in processes:
                    if process.poll() is None:
                        process.kill()
                        process.communicate()
            self.assertEqual(store.read(), {'count': 20, 'discharge_control': {'last_confirmed_rate_percent': 25}})


if __name__ == '__main__':
    unittest.main()
