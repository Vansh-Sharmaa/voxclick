@echo off
set LOCALAPPDATA=D:\freefall\freefall\clients\target\appdata
set FREEFALL_ENGINE=D:\freefall\freefall\clients\target\release\freefall-windows.exe
set DOTNET_ROOT=C:\Users\XALTA\.dotnet
cd /d D:\freefall\freefall\clients\windows-gui\bin\publish-fd
start "" Freefall.exe
