param(
    [string]$ToolchainRoot = "C:\ST\STM32CubeCLT_1.22.0"
)

$ErrorActionPreference = "Stop"
$gccBin = Join-Path $ToolchainRoot "GNU-tools-for-STM32\bin"
$makeBin = Join-Path $ToolchainRoot "Make\bin"
$makeExe = Join-Path $makeBin "make.exe"
$gccExe = Join-Path $gccBin "arm-none-eabi-gcc.exe"
$outputDirectory = Join-Path $PSScriptRoot "build\serial_diagnostic"
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

foreach ($requiredFile in @($makeExe, $gccExe, (Join-Path $PSScriptRoot "Makefile"))) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "Required build file not found: $requiredFile"
    }
}

$originalPath = $env:Path
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:Path = "$gccBin;$makeBin;$originalPath"
    $makeArguments = @(
        "--no-print-directory", "-j4", "-W", "Makefile",
        "TARGET=AP_Control_3Terminal_serial_diagnostic",
        "BUILD_DIR=build/serial_diagnostic",
        "C_DEFS=-DUSE_HAL_DRIVER -DSTM32F030x6 -DSERIAL_DIAGNOSTIC",
        "all"
    )
    $makeOutput = & $makeExe @makeArguments 2>&1
    $makeExitCode = $LASTEXITCODE
    $makeOutput | Tee-Object -FilePath (Join-Path $outputDirectory "build.log")
    if ($makeExitCode -ne 0) {
        throw "Serial diagnostic build failed (make exit code $makeExitCode)."
    }
    foreach ($extension in @("elf", "hex", "bin")) {
        $artifact = Join-Path $outputDirectory "AP_Control_3Terminal_serial_diagnostic.$extension"
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Diagnostic build output missing: $artifact"
        }
        Write-Host "Output: $artifact"
    }
}
finally {
    $env:Path = $originalPath
    Pop-Location
}
