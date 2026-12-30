# Downloads typst.exe into tools/bin, to ship it next to the app.
param([string]$Version = '0.15.1')
$ErrorActionPreference = 'Stop'
$target = Join-Path $PSScriptRoot 'bin'
$temp = Join-Path ([IO.Path]::GetTempPath()) "typst-$([guid]::NewGuid())"
New-Item -ItemType Directory -Force $target, $temp | Out-Null
$zip = Join-Path $temp 'typst.zip'
Invoke-WebRequest "https://github.com/typst/typst/releases/download/v$Version/typst-x86_64-pc-windows-msvc.zip" -OutFile $zip
Expand-Archive $zip $temp
Copy-Item (Join-Path $temp 'typst-x86_64-pc-windows-msvc/typst.exe') $target
Remove-Item $temp -Recurse -Force
