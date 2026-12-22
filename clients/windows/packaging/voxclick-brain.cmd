@echo off
rem Start the bundled VoxClick brain on ws://127.0.0.1:8765 (loopback only).
rem Then, in another terminal: voxclick-windows --text "..." [--private APP]
"%~dp0brain\python\python.exe" -B -m voxclick.cli serve %*
