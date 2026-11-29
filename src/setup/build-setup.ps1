param(
    [Parameter(Mandatory)][string]$AppPath,
    [Parameter(Mandatory)][string]$SetupPath
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$app = (Resolve-Path -LiteralPath $AppPath).Path
$setup = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SetupPath)
$icon = Join-Path (Split-Path $PSScriptRoot) 'TaskbarLyrics.ico'
$compilerArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$setup", "/win32icon:$icon", "/resource:$app,TaskbarLyrics.exe",
    '/r:System.Windows.Forms.dll', '/r:Microsoft.CSharp.dll',
    (Join-Path $PSScriptRoot 'Setup.cs')
)
& (Join-Path $framework 'csc.exe') @compilerArgs
if ($LASTEXITCODE -ne 0) { throw "Setup compilation failed with exit code $LASTEXITCODE." }
