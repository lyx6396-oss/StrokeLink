param(
    [string]$ToolchainRoot = "C:\ST\STM32CubeCLT_1.22.0",
    [string]$ProbeSerial = "",
    [switch]$UnderReset,
    [switch]$ListProbes,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$programmer = Join-Path $ToolchainRoot "STM32CubeProgrammer/bin/STM32_Programmer_CLI.exe"
$firmware = Join-Path $PSScriptRoot "build/AP_Control_3Terminal.hex"
if (-not (Test-Path -LiteralPath $programmer -PathType Leaf)) {
    throw "STM32CubeProgrammer CLI not found: $programmer"
}

if ($ListProbes) {
    & $programmer -l stlink
    if ($LASTEXITCODE -ne 0) { throw "ST-Link enumeration failed (exit $LASTEXITCODE)." }
    return
}

$programArguments = @("-c", "port=SWD", "freq=1000")
if ($ProbeSerial) { $programArguments += "sn=$ProbeSerial" }
if ($UnderReset) {
    # Connect NRST to the board's separate reset pad for this mode.
    $programArguments += @("mode=UR", "reset=HWrst")
} else {
    $programArguments += "mode=NORMAL"
}
# HEX carries its load address. Verify before resetting into the application.
$programArguments += @("-w", $firmware, "-v", "-rst")

if ($DryRun) {
    Write-Host "DRY RUN: no build, target connection or Flash write performed."
    Write-Host "Build script: $(Join-Path $PSScriptRoot 'build.ps1')"
    Write-Host "Programmer: $programmer"
    Write-Host ("Arguments: " + ($programArguments -join " | "))
    return
}

& (Join-Path $PSScriptRoot "build.ps1") -ToolchainRoot $ToolchainRoot
if (-not (Test-Path -LiteralPath $firmware -PathType Leaf)) {
    throw "Firmware not found: $firmware"
}
Write-Host "Target: AP_Control_3Terminal / STM32F030F4P6 three-terminal board."
Write-Host "Firmware: $firmware"
Write-Host "Connect SWCLK, SWDIO, GND and the probe's required target-voltage reference."
& $programmer @programArguments
if ($LASTEXITCODE -ne 0) {
    throw "Programming failed (exit $LASTEXITCODE). Check board power and SWD wiring."
}
Write-Host "Programming, verification and reset completed."
