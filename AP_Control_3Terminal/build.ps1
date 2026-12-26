param(
    [string]$ToolchainRoot = "C:\ST\STM32CubeCLT_1.22.0",
    [switch]$Rebuild
)

$ErrorActionPreference = "Stop"
$gccBin = Join-Path $ToolchainRoot "GNU-tools-for-STM32\bin"
$makeBin = Join-Path $ToolchainRoot "Make\bin"
$makeExe = Join-Path $makeBin "make.exe"
$gccExe = Join-Path $gccBin "arm-none-eabi-gcc.exe"
foreach ($requiredFile in @($makeExe, $gccExe, (Join-Path $PSScriptRoot "Makefile"))) {
    if (-not (Test-Path -LiteralPath $requiredFile -PathType Leaf)) {
        throw "Required build file not found: $requiredFile"
    }
}

$originalPath = $env:Path
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:Path = "$gccBin;$makeBin;$originalPath"
    $makeArguments = @("--no-print-directory", "-j4")
    # Recompile objects without rerunning CubeMX mkdir on an existing build directory.
    if ($Rebuild) { $makeArguments += @("-W", "Makefile") }
    $makeArguments += "all"
    Write-Host "Toolchain: $ToolchainRoot"
    Write-Host "Project: $PSScriptRoot"
    $makeOutput = & $makeExe @makeArguments 2>&1
    $makeExitCode = $LASTEXITCODE
    $makeOutput | Tee-Object -FilePath (Join-Path $PSScriptRoot "build/verification-build.log")
    if ($makeExitCode -ne 0) {
        throw "AP_Control_3Terminal build failed (make exit code $makeExitCode)."
    }
    foreach ($extension in @("elf", "hex", "bin")) {
        $artifact = Join-Path $PSScriptRoot "build/AP_Control_3Terminal.$extension"
        if (-not (Test-Path -LiteralPath $artifact -PathType Leaf)) {
            throw "Build output missing: $artifact"
        }
        Write-Host "Output: $artifact"
    }
}
finally {
    $env:Path = $originalPath
    Pop-Location
}
