"""Exercise the MSI staging step without a toolchain or downloads."""

import os
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

SCRIPT = Path("clients/windows/packaging/build-msi.ps1")
GUI_PROJECT = Path("clients/windows-gui/VoxClick.Windows.csproj")


@pytest.mark.skipif(sys.platform != "win32" and not shutil.which("pwsh"), reason="needs PowerShell")
@pytest.mark.parametrize("checkout", ["plain", "build[2026]"])
def test_msi_uses_literal_checkout_paths(tmp_path, checkout):
    root = tmp_path / checkout
    script = root / SCRIPT
    script.parent.mkdir(parents=True)
    shutil.copyfile(Path(__file__).resolve().parents[1] / SCRIPT, script)
    # Copy GUI project so the build script can find it
    gui_src = Path(__file__).resolve().parents[1] / GUI_PROJECT
    if gui_src.exists():
        gui_dst = root / GUI_PROJECT
        gui_dst.parent.mkdir(parents=True)
        shutil.copyfile(gui_src, gui_dst)
    # Also copy to the checkout-specific location if different
    if checkout != "plain":
        gui_dst2 = root / "clients" / "windows-gui" / "VoxClick.Windows.csproj"
        if gui_dst2 != gui_dst:
            gui_dst2.parent.mkdir(parents=True)
            shutil.copyfile(gui_src, gui_dst2)
    exe = root / "clients/target/release/voxclick-windows.exe"
    exe.parent.mkdir(parents=True)
    exe.write_bytes(b"fixture")
    stage = script.parent / "out/stage"
    stage.mkdir(parents=True)
    stale = stage / "stale.txt"
    stale.touch()

    command = r"""
    $ErrorActionPreference = 'Stop'
    function cargo {
        $global:LASTEXITCODE = 0
        $exe = Join-Path $env:CHECKOUT 'clients\target\release\voxclick-windows.exe'
        @{ reason = 'compiler-artifact'; target = @{ name = 'voxclick-windows' }; executable = $exe } |
            ConvertTo-Json -Compress
    }
    function dotnet {
        if ($args[0] -eq 'restore') { $global:LASTEXITCODE = 0; return }
        if ($args[0] -eq 'build') {
            # Create the expected output files for the GUI build
            $guiOut = Join-Path $env:CHECKOUT 'clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64'
            [IO.Directory]::CreateDirectory($guiOut) | Out-Null
            'VoxClick.exe', 'VoxClick.dll', 'VoxClick.pdb', 'VoxClick.Windows.csproj.nuspec' | ForEach-Object {
                [IO.File]::WriteAllText((Join-Path $guiOut $_), 'fixture')
            }
            $global:LASTEXITCODE = 0; return
        }
        throw "unexpected dotnet command: $args"
    }
    function Invoke-WebRequest { throw 'stopped before download' }
    try {
        $script = Join-Path $env:CHECKOUT 'clients\windows\packaging\build-msi.ps1'
        & $script -PythonUrl offline -PythonSha256 ('0' * 64)
    } catch {
        if ($_.Exception.Message -ne 'stopped before download') { throw }
        exit 0
    }
    exit 1
    """
    subprocess.run(
        [shutil.which("pwsh") or "powershell.exe", "-NoProfile", "-NonInteractive", "-Command", command],
        cwd=tmp_path,
        env={**os.environ, "CHECKOUT": str(root)},
        check=True,
        timeout=30,
    )
    assert not stale.exists()
    assert (stage / "bin" / exe.name).read_bytes() == b"fixture"
