@echo off
reg add "HKCU\Software\FreefallProbe2" /f > D:\freefall\freefall\clients\windows-gui\bin\publish\reg-probe.txt 2>&1
whoami /groups >> D:\freefall\freefall\clients\windows-gui\bin\publish\reg-probe.txt 2>&1
