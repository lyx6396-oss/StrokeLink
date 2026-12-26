$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outputDirectory = Join-Path $project 'verification'
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
$output = Join-Path $outputDirectory 'canvas_tests.exe'
$sources = @(
    'Protocol.cs', 'CanvasTheme.cs', 'CanvasHost.cs', 'CanvasLogic.cs',
    'CanvasUi.cs', 'CanvasPaint.cs', 'CanvasDrawers.cs', 'Program.cs'
) | ForEach-Object { Join-Path $project $_ }
& $compiler /nologo /codepage:65001 /target:exe /main:CanvasTests /optimize+ `
    /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
    ('/out:' + $output) $sources (Join-Path $PSScriptRoot 'CanvasTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Single-canvas test compilation failed.' }
& $output
if ($LASTEXITCODE -ne 0) { throw "Single-canvas tests failed (exit code $LASTEXITCODE)." }