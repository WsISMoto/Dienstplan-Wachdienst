<#
Prüft das Programm und baut das Windows-Setup in den Ordner „ausgabe“.
Voraussetzungen: .NET SDK 10, Inno Setup 6.
#>
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$version = ([xml](Get-Content Directory.Build.props -Encoding UTF8)).Project.PropertyGroup.Version
function Test-Ergebnis($schritt) { if ($LASTEXITCODE -ne 0) { throw "$schritt fehlgeschlagen (Code $LASTEXITCODE)" } }

$publish = Join-Path $env:LOCALAPPDATA 'Dienstplan-Wachdienst-Build\setup'
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
dotnet test src\DienstplanWachdienst.Tests
Test-Ergebnis 'Tests'
dotnet publish src\DienstplanWachdienst.App -c Release -r win-x64 --self-contained -o $publish
Test-Ergebnis 'Windows-Programm'
# Startprobe: baut alle Seiten einmal auf. Fehlt etwas, scheitert der Bau hier und nicht erst der Start beim Anwender
$probe = Join-Path $env:TEMP 'Dienstplan-Wachdienst-Startprobe'
$p = Start-Process "$publish\Dienstplan-Wachdienst.exe" -ArgumentList "--startprobe --datenordner `"$probe`"" -PassThru -Wait
if ($p.ExitCode -ne 0) { throw "Startprobe fehlgeschlagen (Code $($p.ExitCode))" }
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" /Qp "/DAppVersion=$version" "/DQuelle=$publish" installer\Dienstplan-Wachdienst.iss
Test-Ergebnis 'Setup'
Get-ChildItem ausgabe | Select-Object Name, Length
