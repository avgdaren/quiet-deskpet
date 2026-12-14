$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw "csc.exe"
$wpf = Join-Path $fw "WPF"

$src = Join-Path $root "src\DeskPet.cs"
$out = Join-Path $root "DeskPet.exe"
$ico = Join-Path $root "characters\columbina\icon.ico"

$cscArgs = @(
  "/nologo",
  "/target:winexe",
  "/optimize+",
  "/utf8output",
  "/out:$out",
  "/r:$wpf\PresentationCore.dll",
  "/r:$wpf\PresentationFramework.dll",
  "/r:$wpf\WindowsBase.dll",
  "/r:$fw\System.Xaml.dll",
  "/r:$fw\System.Windows.Forms.dll",
  "/r:$fw\System.Drawing.dll",
  "/r:$fw\System.Web.Extensions.dll"
)
if (Test-Path $ico) {
  $cscArgs += "/win32icon:$ico"
}
$cscArgs += $src

Write-Host "Building $out ..."
& $csc @cscArgs

if ($LASTEXITCODE -ne 0) {
  throw "Compilation failed with exit code $LASTEXITCODE"
}
Write-Host "Build succeeded: $out"
