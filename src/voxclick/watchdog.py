"""Hang detector for the brain's main loop.

A frozen event loop answers nothing: no voice, no stop, no websocket write.
Worse, on Windows the listening port keeps accepting connections into a queue
while nothing serves them, so a client sees a live socket and no replies.

Every few seconds a daemon thread asks the loop to answer. If it does not
within the deadline, every thread's Python stack is written to
`<data_dir>/hang-<time>.txt` (it names the code that blocked) and the process
exits with a non-zero code so a supervisor (the app's process manager, a
service manager, a shell loop) can start a fresh brain. The turn log already
on disk says what the brain was doing.

The thread never imports asyncio itself, so a wedged GIL is still detectable
by the main loop's silence; the stack dump uses `faulthandler`, which is C and
does not need the loop.
"""

from __future__ import annotations

import asyncio
import os
import sys
import threading
import time
from pathlib import Path

DEFAULT_INTERVAL_S = 15.0
DEFAULT_DEADLINE_S = 30.0
# Let startup (imports, provider warm-up) finish before judging the loop.
STARTUP_GRACE_S = 40.0


class LoopWatchdog:
    """A daemon thread that pings the loop and dumps stacks when it is silent."""

    def __init__(
        self,
        loop: asyncio.AbstractEventLoop,
        data_dir: str | Path,
        *,
        interval_s: float = DEFAULT_INTERVAL_S,
        deadline_s: float = DEFAULT_DEADLINE_S,
        grace_s: float = STARTUP_GRACE_S,
        on_hang=None,
        exit_code: int = 75,  # EX_TEMPFAIL: "try again"; a supervisor restarts
    ) -> None:
        self.loop = loop
        self.data_dir = Path(data_dir)
        self.interval_s = max(1.0, float(interval_s))
        self.deadline_s = max(self.interval_s, float(deadline_s))
        self.grace_s = max(0.0, float(grace_s))
        self.on_hang = on_hang
        self.exit_code = exit_code
        self.thread: threading.Thread | None = None
        self.stopped = threading.Event()
        self.hang_path: Path | None = None
        self.dumped = False

    def start(self) -> LoopWatchdog:
        if self.thread is not None:
            return self
        self.thread = threading.Thread(target=self._run, name="voxclick-loop-watchdog", daemon=True)
        self.thread.start()
        return self

    def stop(self) -> None:
        self.stopped.set()

    def _run(self) -> None:
        if self.grace_s and self.stopped.wait(self.grace_s):
            return
        while not self.stopped.wait(self.interval_s):
            if self.loop.is_closed():
                return
            try:
                fut = asyncio.run_coroutine_threadsafe(asyncio.sleep(0), self.loop)
            except RuntimeError:
                return  # the loop was closed between checks
            try:
                fut.result(timeout=self.deadline_s)
            except Exception:
                fut.cancel()
                self._hang()
                return

    def _hang(self) -> None:
        self.hang_path = self._dump()
        try:
            if self.on_hang is not None:
                self.on_hang(self.hang_path)
        except Exception:
            pass
        for stream in (sys.stdout, sys.stderr):
            try:
                stream.flush()
            except Exception:
                pass
        os._exit(self.exit_code)

    def _dump(self) -> Path:
        import faulthandler

        stamp = time.strftime("%Y%m%d-%H%M%S")
        self.data_dir.mkdir(mode=0o700, parents=True, exist_ok=True)
        path = self.data_dir / f"hang-{stamp}.txt"
        try:
            fd = os.open(path, os.O_CREAT | os.O_WRONLY | os.O_TRUNC, 0o600)
            with os.fdopen(fd, "w", encoding="utf-8") as fh:
                fh.write(
                    f"VoxClick's main loop did not answer for {self.deadline_s:.0f} s. "
                    "Stacks of every thread follow (the last lines name what blocked).\n\n"
                )
                faulthandler.dump_traceback(file=fh, all_threads=True)
        except OSError:
            pass
        self.dumped = True
        return path


def install(loop: asyncio.AbstractEventLoop, data_dir: str | Path, **kwargs) -> LoopWatchdog:
    return LoopWatchdog(loop, data_dir, **kwargs).start()