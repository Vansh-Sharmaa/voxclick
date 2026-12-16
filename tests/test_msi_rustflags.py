"""The MSI build's remapping flags are temporary, even when Cargo fails."""

import os
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

SCRIPT = Path("clients/windows/packaging/build-msi.ps1")
GUI_PROJECT = Path("clients/windows-gui/Freefall.Windows.csproj")


@pytest.mark.skipif(sys.platform != "win32" and not shutil.which("pwsh"), reason="needs PowerShell")
@pytest.mark.parametrize("original", [None, "-C debuginfo=2"])
@pytest.mark.parametrize("outcome", ["success", "failure", "throw"])
def test_msi_restores_rustflags(tmp_path, original, outcome):
    script = tmp_path / SCRIPT
    script.parent.mkdir(parents=True)
    shutil.copyfile(Path(__file__).resolve().parents[1] / SCRIPT, script)
    # Copy GUI project so the build script can find it
    gui_src = Path(__file__).resolve().parents[1] / GUI_PROJECT
    if gui_src.exists():
        gui_dst = tmp_path / GUI_PROJECT
        gui_dst.parent.mkdir(parents=True)
        shutil.copyfile(gui_src, gui_dst)
    client = tmp_path / "clients/target/release/freefall-windows.exe"
    client.parent.mkdir(parents=True)
    client.write_bytes(b"fixture")
    env = dict(os.environ, CARGO_OUTCOME=outcome)
    if original is None:
        env.pop("RUSTFLAGS", None)
    else:
        env["RUSTFLAGS"] = original

    command = r"""
    $ErrorActionPreference = 'Stop'
    $before = $env:RUSTFLAGS
    function cargo {
        $global:observed = $env:RUSTFLAGS
        if ($env:CARGO_OUTCOME -eq 'throw') { throw 'cannot start cargo' }
        $global:LASTEXITCODE = if ($env:CARGO_OUTCOME -eq 'failure') { 1 } else { 0 }
        $exe = Join-Path (Get-Location) 'clients\target\release\freefall-windows.exe'
        @{ reason = 'compiler-artifact'; target = @{ name = 'freefall-windows' }; executable = $exe } |
            ConvertTo-Json -Compress
    }
    function dotnet {
        if ($args[0] -eq 'restore') { $global:LASTEXITCODE = 0; return }
        if ($args[0] -eq 'build') {
            # Create the expected output files for the GUI build
            $guiOut = Join-Path (Get-Location) 'clients\windows-gui\bin\Release\net9.0-windows10.0.22621.0\win-x64'
            [IO.Directory]::CreateDirectory($guiOut) | Out-Null
            'Freefall.exe', 'Freefall.dll', 'Freefall.pdb', 'Freefall.Windows.csproj.nuspec' | ForEach-Object {
                [IO.File]::WriteAllText((Join-Path $guiOut $_), 'fixture')
            }
            $global:LASTEXITCODE = 0; return
        }
        throw "unexpected dotnet command: $args"
    }
    function Invoke-WebRequest { throw 'stopped before download' }
    $expected = @{ success = 'stopped before download'; failure = 'cargo build failed'; throw = 'cannot start cargo' }
    try {
        & .\clients\windows\packaging\build-msi.ps1 -PythonUrl offline -PythonSha256 ('0' * 64)
    } catch {
        if ($_.Exception.Message -ne $expected[$env:CARGO_OUTCOME]) { throw }
        if ($observed -notlike '*--remap-path-prefix=*=freefall*--remap-path-prefix=*=cargo*') {
            throw 'missing remapping flags'
        }
        if ($before -cne $env:RUSTFLAGS) { throw 'RUSTFLAGS changed' }
        exit 0
    }
    exit 1
    """
    subprocess.run(
        [shutil.which("pwsh") or "powershell.exe", "-NoProfile", "-NonInteractive", "-Command", command],
        cwd=tmp_path,
        env=env,
        timeout=30,
        check=True,
    )
