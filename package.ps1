param([string]$EditorDirectory)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
& .\build.ps1 -EditorDirectory $EditorDirectory -Engine -Tests
& .\obj\buildenv\Scripts\python.exe tools/package.py
if($LASTEXITCODE){throw 'Packaging failed'}
& .\tests\InstallTests.ps1
