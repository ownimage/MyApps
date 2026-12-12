import json
import logging
import os
from pathlib import Path
import tempfile
import time
from contextlib import contextmanager

try:
    import fcntl
except ImportError:
    fcntl = None
try:
    import msvcrt
except ImportError:
    msvcrt = None

logger = logging.getLogger(__name__)

class JsonStore:
    def __init__(self, filepath: str):
        self._filepath = filepath
        logger.debug(f"Opening file {filepath}")

    @contextmanager
    def locked(self):
        """Serialize cooperating read/modify/write transactions across cron jobs.

        Lock a stable sibling file: the JSON inode changes on atomic replacement.
        Keep this lock outside the Modbus lock in every caller.
        """
        with open(str(self._filepath) + '.lock', 'a+b') as lock:
            if fcntl is not None:
                fcntl.flock(lock, fcntl.LOCK_EX)
            elif msvcrt is not None:
                lock.seek(0, os.SEEK_END)
                if lock.tell() == 0:
                    lock.write(b'\0')
                    lock.flush()
                deadline = time.monotonic() + 60
                while True:
                    lock.seek(0)
                    try:
                        msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
                        break
                    except OSError:
                        if time.monotonic() >= deadline:
                            raise TimeoutError(f'Timed out locking {self._filepath}')
                        time.sleep(0.05)
            else:
                raise RuntimeError('No supported file locking implementation')
            try:
                yield
            finally:
                if fcntl is not None:
                    fcntl.flock(lock, fcntl.LOCK_UN)
                else:
                    lock.seek(0)
                    msvcrt.locking(lock.fileno(), msvcrt.LK_UNLCK, 1)

    def read(self) -> dict:
        try:
            with open(self._filepath, 'r', encoding='utf-8') as f:
                return json.load(f)
        except FileNotFoundError:
            logger.info(f"File {self._filepath} not found.")
            return {}
        except json.JSONDecodeError as e:
            raise ValueError(f"Invalid JSON in {self._filepath}: {e.msg} at line {e.lineno}, column {e.colno}") from e

    def write(self, data: dict) -> None:
        destination = Path(self._filepath)
        temporary = None
        try:
            with tempfile.NamedTemporaryFile(mode='w', encoding='utf-8',
                                             dir=destination.parent, prefix=destination.name + '.',
                                             suffix='.tmp', delete=False) as f:
                temporary = Path(f.name)
                json.dump(data, f, indent=4, allow_nan=False)
                f.flush()
                os.fsync(f.fileno())
            os.replace(temporary, destination)
        finally:
            if temporary is not None:
                temporary.unlink(missing_ok=True)
