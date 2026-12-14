param(
    [switch]$ForceRebuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $root 'src\DeskPet.cs'
$exe = Join-Path $root 'DeskPet.exe'
$buildScript = Join-Path $root 'build.ps1'

$needBuild = $ForceRebuild.IsPresent -or (-not (Test-Path $exe))
if (-not $needBuild -and (Test-Path $src)) {
    if ((Get-Item $src).LastWriteTimeUtc -gt (Get-Item $exe).LastWriteTimeUtc) {
        $needBuild = $true
    }
}

if ($needBuild) {
    Write-Host 'Stopping running DeskPet.exe (if any)...'
    Get-Process -Name 'DeskPet' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 30; $i++) {
        if (-not (Get-Process -Name 'DeskPet' -ErrorAction SilentlyContinue)) { break }
        Start-Sleep -Milliseconds 150
    }
    Start-Sleep -Milliseconds 200
    & $buildScript
}

Start-Process -FilePath $exe -WorkingDirectory $root
