param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin'))

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$sdkFolder = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\UnionMetadata'
$windowsMetadata = Get-ChildItem -LiteralPath $sdkFolder -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'Windows.winmd')) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (-not $windowsMetadata) { throw 'Windows SDK with Windows.winmd is required to build.' }

$output = New-Item -ItemType Directory -Path $OutputDirectory -Force
$sources = Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File
$references = @(
    'System.Runtime.dll', 'System.Runtime.WindowsRuntime.dll',
    'System.Runtime.InteropServices.WindowsRuntime.dll', 'System.Net.Http.dll',
    'System.Web.Extensions.dll', 'System.Xaml.dll', 'System.Windows.Forms.dll', 'System.Drawing.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll',
    'WPF\UIAutomationClient.dll', 'WPF\UIAutomationTypes.dll'
) | ForEach-Object { '/r:' + (Join-Path $framework $_) }
$compilerArgs = @(
    '/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    ('/out:' + (Join-Path $output.FullName 'TaskbarLyrics.exe')),
    ('/win32icon:' + (Join-Path $PSScriptRoot 'TaskbarLyrics.ico')),
    ('/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest')),
    ('/r:' + (Join-Path $windowsMetadata.FullName 'Windows.winmd'))
) + $references + $sources.FullName
& (Join-Path $framework 'csc.exe') @compilerArgs
if ($LASTEXITCODE -ne 0) { throw "Compilation failed with exit code $LASTEXITCODE." }
