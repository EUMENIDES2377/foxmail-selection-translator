$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw 'The 64-bit .NET Framework compiler was not found.' }
$wpf = Join-Path $fx 'WPF'
$dist = Join-Path $PSScriptRoot 'dist'
$local = Join-Path $dist '翻译运行库'
New-Item -ItemType Directory -Path $local -Force | Out-Null
$exe = Join-Path $dist 'Foxmail选区翻译.exe'
$refs = @('/reference:System.Net.Http.dll', '/reference:System.Web.Extensions.dll',
    '/reference:System.Security.dll', "/reference:$wpf\UIAutomationClient.dll",
    "/reference:$wpf\UIAutomationTypes.dll", "/reference:$wpf\WindowsBase.dll")
$sources = @((Join-Path $PSScriptRoot 'src/FoxmailTranslator.cs'),
    (Join-Path $PSScriptRoot 'src/OnlineTranslation.cs'))
& $csc /nologo /codepage:65001 /target:winexe /optimize+ @refs "/out:$exe" @sources
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'runtime/translate.py'),(Join-Path $PSScriptRoot 'runtime/Foxmail联动启动.ps1') -Destination $local
Write-Output $exe
