param([string]$EditorDirectory, [switch]$HostTests, [switch]$Engine, [switch]$Tests)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
if (!$EditorDirectory) { $EditorDirectory='../App/PDF-XChange/PDF Editor' }
$framework="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$core=(Resolve-Path -LiteralPath "$EditorDirectory/PXCEditorCore.x64.dll").Path
$out="$PSScriptRoot\dist"
$interop="$out\AIAnnotation\Interop"
New-Item -Type Directory -Path obj,$interop -Force | Out-Null
function Invoke-Compiler {
    & "$framework\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ @args
    if($LASTEXITCODE){ throw 'Compilation failed' }
}
Invoke-Compiler /out:obj\Extract.exe tools\Interop.cs
& .\obj\Extract.exe $core $interop
if($LASTEXITCODE){throw 'SDK import failed'}
$sources=@(Get-ChildItem src -Filter *.cs | ForEach-Object FullName)
if($HostTests){$sources+=@('/define:HOSTTEST','tests\HostTests.cs')}
$refs=@("/r:$interop\AIAnnotation.Interop.dll",'/r:System.Windows.Forms.dll','/r:System.Drawing.dll','/r:System.Web.Extensions.dll','/r:System.IO.Compression.dll','/r:System.IO.Compression.FileSystem.dll')
$refs += '/r:Microsoft.VisualBasic.dll'
Invoke-Compiler /target:library "/out:$out\AIAnnotation.Core.dll" @refs @sources
& "$framework\ilasm.exe" /nologo /quiet /dll /x64 "/output:$out\AIAnnotation.pvp" tools\Bootstrap.il
if($LASTEXITCODE){throw 'Bootstrap failed'}
Copy-Item -LiteralPath tools/Install.ps1 -Destination "$out\AIAnnotation" -Force
if($Engine){& .\tools\engine.ps1}
if($Tests){
    Copy-Item -LiteralPath "$interop\AIAnnotation.Interop.dll" -Destination obj -Force
    Invoke-Compiler /target:exe /out:obj\NativeTests.exe @refs @sources tests\Native.cs
    & .\obj\NativeTests.exe
    if($LASTEXITCODE){throw 'Native tests failed'}
    & .\obj\buildenv\Scripts\python.exe -m unittest discover -s tests -p "test_*.py"
    if($LASTEXITCODE){throw 'Engine tests failed'}
}
