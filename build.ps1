param([string]$OutputName = "StrokeLink.exe")
$ErrorActionPreference = "Stop"
$compiler = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$sources = @(
    "Protocol.cs", "CanvasTheme.cs", "CanvasHost.cs", "CanvasLogic.cs",
    "CanvasUi.cs", "CanvasPaint.cs", "CanvasDrawers.cs", "Program.cs"
) | ForEach-Object { Join-Path $PSScriptRoot $_ }
$outputDirectory = Join-Path $PSScriptRoot "bin"
if ([System.IO.Path]::GetFileName($OutputName) -ne $OutputName -or -not $OutputName.EndsWith('.exe')) {
    throw 'OutputName must be an EXE filename.'
}
$output = Join-Path $outputDirectory $OutputName
$icon = Join-Path $PSScriptRoot "StrokeLink.ico"
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) { throw "C# compiler not found: $compiler" }
if (-not (Test-Path -LiteralPath $icon -PathType Leaf)) { throw "Application icon not found: $icon" }
foreach ($source in $sources) {
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Application source not found: $source" }
}
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
& $compiler /nologo /codepage:65001 /target:winexe /optimize+ `
    ("/win32icon:" + $icon) `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    ("/out:" + $output) $sources
if ($LASTEXITCODE -ne 0) { throw "Canvas application build failed (csc exit code $LASTEXITCODE)." }
Write-Host "Output: $output"