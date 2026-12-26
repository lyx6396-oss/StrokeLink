param(
    [string]$ToolchainRoot = "C:\ST\STM32CubeCLT_1.22.0",
    [string]$ProbeSerial = "",
    [switch]$UnderReset,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$programmer = Join-Path $ToolchainRoot "STM32CubeProgrammer/bin/STM32_Programmer_CLI.exe"
$firmware = Join-Path $PSScriptRoot "build/serial_diagnostic/AP_Control_3Terminal_serial_diagnostic.hex"
if (-not (Test-Path -LiteralPath $programmer -PathType Leaf)) {
    throw "STM32CubeProgrammer CLI not found: $programmer"
}

$programArguments = @("-c", "port=SWD", "freq=1000")
if ($ProbeSerial) { $programArguments += "sn=$ProbeSerial" }
if ($UnderReset) {
    $programArguments += @("mode=UR", "reset=HWrst")
} else {
    $programArguments += "mode=NORMAL"
}
$programArguments += @("-w", $firmware, "-v", "-rst")

if ($DryRun) {
    Write-Host "DRY RUN: no build, target connection or Flash write performed."
    Write-Host "Firmware: $firmware"
    Write-Host ("Arguments: " + ($programArguments -join " | "))
    return
}

& (Join-Path $PSScriptRoot "build-serial-test.ps1") -ToolchainRoot $ToolchainRoot
Write-Host "Target: AP_Control_3Terminal serial diagnostic; motor output is disabled."
Write-Host "This replaces the firmware currently in the connected MCU."
& $programmer @programArguments
if ($LASTEXITCODE -ne 0) {
    throw "Serial diagnostic programming failed (exit $LASTEXITCODE). Check board power and SWD wiring."
}
Write-Host "Diagnostic firmware programmed, verified and reset."
