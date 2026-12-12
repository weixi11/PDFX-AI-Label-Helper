# Use a dedicated, disposable host copied to obj/host before running this script.
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot -Parent)
$base=(Resolve-Path -LiteralPath 'obj/host/App/PDF-XChange/PDF Editor').Path
$exe=Join-Path $base 'PXCEditor.exe'
if((Get-Process PXCEditor -ErrorAction SilentlyContinue|Where-Object Path -eq $exe)){throw 'Test editor is running.'}
if(!(Test-Path 'dist/AIAnnotation/Engine/worker.exe')){throw 'Run build.ps1 -Engine first.'}
& .\build.ps1 -HostTests -EditorDirectory $base
python tests/fixture.py
if($LASTEXITCODE){throw 'Fixture creation failed'}
Copy-Item -Path dist/* -Destination "$base\Plugins.x64" -Recurse -Force
$env:CLICKCIRCLE_DATA_DIR="$pwd\obj\cc"
$env:AIANNOTATION_DATA_DIR="$pwd\obj\testdata"
$env:AIA_TEST='yes'
$env:AIA_FIXTURE="$pwd\obj\fixture.pdf"
$env:NO_PROXY="127.0.0.1"
$portfile="obj\port$([guid]::NewGuid().ToString('N'))"
$py=(Resolve-Path 'obj/buildenv/Scripts/python.exe').Path
Start-Process -FilePath $py -WindowStyle Hidden -ArgumentList "tests/loopback.py $portfile"
$end=(Get-Date).AddSeconds(8)
while(!(Test-Path $portfile) -and (Get-Date) -lt $end){Start-Sleep -Milliseconds 100}
$env:AIA_MOCK_PORT=Get-Content -LiteralPath $portfile
$log="$env:AIANNOTATION_DATA_DIR\logs\plugin.log"
$offset=0
if(Test-Path $log){$offset=@(Get-Content -LiteralPath $log).Count}
$proc=Start-Process -FilePath $exe -WorkingDirectory $base -ArgumentList ('"'+$env:AIA_FIXTURE+'"') -WindowStyle Hidden -PassThru
try{
    $end=(Get-Date).AddSeconds(35)
    do{
        Start-Sleep -Milliseconds 300
        if(Test-Path $log){$lines=Get-Content -LiteralPath $log -Encoding UTF8 | Select-Object -Skip $offset}
    }while((Get-Date) -lt $end -and !($lines -match 'END OK|FLOW FAILED'))
    $lines
    if(!($lines -match 'END OK') -or !($lines -match 'PASS card undo')){throw 'Host smoke test failed.'}
    python tests/verify_saved.py
    if($LASTEXITCODE){throw 'PDF check failed.'}
}finally{
    $proc.Refresh()
    if(!$proc.HasExited -and $proc.Path -eq $exe -and $proc.MainWindowTitle -like 'fixture*'){
        if(!$proc.CloseMainWindow() -or !$proc.WaitForExit(6000)){throw 'Please check the test editor.'}
    }
}
