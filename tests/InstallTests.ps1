$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=Join-Path (Resolve-Path obj).Path ('install-test-'+[guid]::NewGuid().ToString('N'))
$target="$root\host\Plugins.x64"
[IO.Directory]::CreateDirectory($target)|Out-Null
$version=(Get-Content -LiteralPath version.txt -Raw).Trim().TrimStart('v')
$archive=(Resolve-Path "release\AIAnnotation-v$version-x64.zip").Path
[IO.Compression.ZipFile]::ExtractToDirectory($archive,"$root\package")
[IO.File]::WriteAllText("$root\host\PXCEditor.exe",'dummy')
[IO.File]::WriteAllText("$target\ClickCircle.pvp",'unrelated')
$install="$root\package\Install.ps1"
& $install -Target $target
[IO.File]::WriteAllText("$target\AIAnnotation.pvp",'old plugin')
[IO.File]::WriteAllText("$target\AIAnnotation\previous.txt",'old engine')
# Inject a move failure after two new files are installed, only inside this test.
function Move-Item([string]$LiteralPath,[string]$Destination){
    if($LiteralPath.EndsWith('\candidate\AIAnnotation')){throw 'synthetic failure'}
    Microsoft.PowerShell.Management\Move-Item -LiteralPath $LiteralPath -Destination $Destination
}
try{
    try{& $install -Target $target;throw 'Expected rollback'}catch{if($_.Exception.Message -notlike '*restored*synthetic failure*'){throw}}
}finally{Remove-Item -LiteralPath Function:\Move-Item}
if((Get-Content "$target\AIAnnotation.pvp") -ne 'old plugin' -or !(Test-Path "$target\AIAnnotation\previous.txt")){throw 'Rollback failed'}
& $install -Target $target
if((Get-Content "$target\ClickCircle.pvp") -ne 'unrelated' -or (Test-Path "$target\AIAnnotation\previous.txt")){throw 'Isolation failed'}
[IO.File]::AppendAllText("$root\package\AIAnnotation.pvp",'corrupt')
try{& $install -Target $target;throw 'Expected rejection'}catch{if($_.Exception.Message -notlike '*SHA256 mismatch*'){throw}}
Write-Output 'PASS install, rollback, replacement, isolation, tamper rejection'
