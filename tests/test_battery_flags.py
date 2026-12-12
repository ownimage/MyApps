import sys
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import AsyncMock, Mock, patch

from tenacity import stop_after_attempt, wait_none
from givenergy_modbus.client.client import Client as RealClient
from givenergy_modbus.model.inverter import Model
from givenergy_modbus.exceptions import InvalidPduState
from givenergy_modbus.pdu import WriteHoldingRegisterRequest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'SolarControlar' / 'server' / 'src'))
from solarcontrolar.givenergymodbus import GivenergyModbus, _DischargeRateClient

MODULE = 'solarcontrolar.givenergymodbus'


class BatteryFlagTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.client = SimpleNamespace(connect=AsyncMock(), close=AsyncMock(), detect=AsyncMock(),
                                     one_shot_command=AsyncMock())
        for name, value in [('Client', Mock(return_value=self.client)),
                            ('acquire_lock', Mock(return_value='test-lock')),
                            ('release_lock', Mock())]:
            patcher = patch(f'{MODULE}.{name}', value)
            setattr(self, name, patcher.start())
            self.addCleanup(patcher.stop)
        rate_patcher = patch(f'{MODULE}._DischargeRateClient', self.Client)
        rate_patcher.start()
        self.addCleanup(rate_patcher.stop)
        self.modbus = GivenergyModbus.__new__(GivenergyModbus)
        self.modbus.inverter_ip = 'test-inverter'
        self.modbus.inverter_port = 8899
        self.modbus._read_holding_register = AsyncMock()

    def assert_cleaned_up(self):
        self.client.close.assert_awaited_once()
        self.release_lock.assert_called_once_with('test-lock')

    async def test_unchanged_flag_returns_false_without_writing(self):
        self.modbus._read_holding_register.return_value = 1
        self.assertFalse(await self.modbus._set_battery_flag(96, True))
        self.client.one_shot_command.assert_not_awaited()
        self.modbus._read_holding_register.assert_awaited_once_with(self.client, 96)
        self.assert_cleaned_up()

    async def test_confirmed_charge_enable_returns_true(self):
        self.modbus._read_holding_register.side_effect = [0, 1]
        self.assertTrue(await self.modbus.set_enable_charge(True))
        request = self.client.one_shot_command.await_args.args[0][0]
        self.assertEqual((request.register, request.value), (96, 1))
        self.assertEqual(self.modbus._read_holding_register.await_count, 2)
        self.client.detect.assert_not_awaited()
        self.assert_cleaned_up()

    async def test_confirmed_discharge_disable_returns_true(self):
        self.modbus._read_holding_register.side_effect = [1, 0]
        self.assertTrue(await self.modbus.set_enable_discharge(False))
        request = self.client.one_shot_command.await_args.args[0][0]
        self.assertEqual((request.register, request.value), (59, 0))
        self.assert_cleaned_up()

    async def test_confirmed_discharge_rate_uses_hr314(self):
        self.modbus._read_holding_register.side_effect = [100, 40]
        self.assertTrue(await self.modbus.set_discharge_rate(40))
        request = self.client.one_shot_command.await_args.args[0][0]
        self.assertEqual((request.register, request.value), (314, 40))
        self.client.detect.assert_awaited_once()
        self.assert_cleaned_up()

    async def test_rate_detects_same_client_before_real_library_validation(self):
        # Keep the actual library model gate; only hardware I/O is mocked.
        client = _DischargeRateClient(host='test-inverter', port=8899)
        client.connect = AsyncMock()
        client.close = AsyncMock()
        client.execute = AsyncMock()

        async def detect():
            client.plant.capabilities = SimpleNamespace(
                device_type=Model.HYBRID_GEN3, arm_firmware_version=318)

        client.detect = AsyncMock(side_effect=detect)
        self.Client.return_value = client
        self.modbus._read_holding_register.side_effect = [40, 100]
        self.assertTrue(await self.modbus._set_battery_register(314, 100))
        client.detect.assert_awaited_once()
        requests = client.execute.await_args.args[0]
        self.assertEqual((requests[0].register, requests[0].value), (314, 100))
        client.close.assert_awaited_once()
        self.release_lock.assert_called_once_with('test-lock')

    async def test_rate_detection_failure_does_not_write_and_cleans_up(self):
        self.modbus._read_holding_register.return_value = 40
        self.client.detect.side_effect = OSError('detection failed')
        with self.assertRaisesRegex(OSError, 'detection failed'):
            await self.modbus._set_battery_register(314, 100)
        self.client.one_shot_command.assert_not_awaited()
        self.assert_cleaned_up()

    async def test_hr314_compatibility_does_not_expand_other_model_or_register_permissions(self):
        for model, firmware, readable in (
                (None, 318, True), (Model.HYBRID_GEN1, 318, True),
                (Model.HYBRID_GEN2, 920, True), (Model.HYBRID_GEN3, 319, True),
                (Model.HYBRID_GEN3, 318, False), (Model.HYBRID_GEN3, 318, True)):
            with self.subTest(model=model, firmware=firmware, readable=readable):
                client = _DischargeRateClient(host='test-inverter', port=8899)
                client.plant.capabilities = (SimpleNamespace(device_type=model, arm_firmware_version=firmware)
                                             if model is not None else None)
                client._hr314_read_confirmed = readable
                client.execute = AsyncMock()
                base = RealClient._resolve_write_safe(client)
                allowed = model == Model.HYBRID_GEN3 and firmware == 318 and readable
                self.assertEqual(client._resolve_write_safe(), base | ({314} if allowed else set()))
                if allowed:
                    await client.one_shot_command([WriteHoldingRegisterRequest(314, 100)])
                    client.execute.assert_awaited_once()
                else:
                    with self.assertRaises(InvalidPduState):
                        await client.one_shot_command([WriteHoldingRegisterRequest(314, 100)])
                    client.execute.assert_not_awaited()

    async def test_invalid_hr314_read_prevents_detection_and_write(self):
        for value in (None, 0, 101, True):
            self.modbus._read_holding_register.return_value = value
            with self.assertRaisesRegex(ValueError, 'Invalid HR314'):
                await self.modbus._set_battery_register(314, 100)
        self.client.detect.assert_not_awaited()
        self.client.one_shot_command.assert_not_awaited()
        self.assertEqual(self.client.close.await_count, 4)
        self.assertEqual(self.release_lock.call_count, 4)

    async def test_unchanged_discharge_rate_does_not_write(self):
        self.modbus._read_holding_register.return_value = 40
        self.assertFalse(await self.modbus.set_discharge_rate(40))
        self.client.one_shot_command.assert_not_awaited()
        self.client.detect.assert_not_awaited()
        self.assert_cleaned_up()

    async def test_rate_readback_mismatch_retries_without_caching_success(self):
        self.modbus._read_holding_register.side_effect = [100, 100, 100, 40]
        setter = GivenergyModbus._set_discharge_rate.retry_with(
            stop=stop_after_attempt(2), wait=wait_none())
        self.assertTrue(await setter(self.modbus, 40))
        self.assertEqual(self.client.one_shot_command.await_count, 2)
        self.assertEqual(self.client.close.await_count, 2)
        self.assertEqual(self.release_lock.call_count, 2)

    async def test_invalid_discharge_rates_do_not_connect(self):
        for value in (0, 101, -1, 1.5, True, None):
            with self.assertRaises(ValueError):
                await self.modbus.set_discharge_rate(value)
        self.client.connect.assert_not_awaited()

    async def test_readback_mismatch_raises(self):
        self.modbus._read_holding_register.side_effect = [0, 0]
        with self.assertRaisesRegex(RuntimeError, r'HR\(96\).*wanted=1 actual=0'):
            await self.modbus._set_battery_flag(96, True)
        self.assert_cleaned_up()

    async def test_public_setter_retries_unconfirmed_write(self):
        self.modbus._read_holding_register.side_effect = [0, 0, 0, 1]
        setter = GivenergyModbus.set_enable_charge.retry_with(
            stop=stop_after_attempt(2), wait=wait_none())
        self.assertTrue(await setter(self.modbus, True))
        self.assertEqual(self.client.one_shot_command.await_count, 2)
        self.assertEqual(self.client.close.await_count, 2)
        self.assertEqual(self.release_lock.call_count, 2)

    async def test_connection_failure_closes_client_and_releases_lock(self):
        self.client.connect.side_effect = OSError('unavailable')
        with self.assertRaises(OSError):
            await self.modbus._set_battery_flag(96, True)
        self.client.one_shot_command.assert_not_awaited()
        self.assert_cleaned_up()

    async def test_write_failure_closes_client_and_releases_lock(self):
        self.modbus._read_holding_register.return_value = 0
        self.client.one_shot_command.side_effect = OSError('write failed')
        with self.assertRaises(OSError):
            await self.modbus._set_battery_flag(96, True)
        self.assert_cleaned_up()

    async def test_readback_failure_closes_client_and_releases_lock(self):
        self.modbus._read_holding_register.side_effect = [0, OSError('read failed')]
        with self.assertRaises(OSError):
            await self.modbus._set_battery_flag(96, True)
        self.assert_cleaned_up()


if __name__ == '__main__':
    unittest.main()
