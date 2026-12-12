$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot -Parent)
$python="$pwd\obj\buildenv\Scripts\python.exe"
if(!(Test-Path -LiteralPath $python)){
    python -m venv obj/buildenv
}
& $python -m pip install --disable-pip-version-check -q -r requirements-build.txt
if($LASTEXITCODE){throw 'Dependencies failed'}
& $python -m PyInstaller --noconfirm --onedir --clean --log-level WARN --name worker --specpath obj --workpath obj/work --distpath obj/bundle --paths "$pwd" --collect-all socksio --hidden-import httpcore._sync.socks_proxy "$pwd\worker.py"
if($LASTEXITCODE){throw 'Engine build failed'}
$root="$pwd\dist\AIAnnotation"
$engine="$root\Engine"
if(Test-Path -LiteralPath $engine){
    if((Resolve-Path -LiteralPath $engine).Path -ne "$pwd\dist\AIAnnotation\Engine"){throw 'Invalid output'}
    Remove-Item -LiteralPath $engine -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $engine | Out-Null
Copy-Item -Path obj/bundle/worker/* -Destination $engine -Recurse
Copy-Item -Path rules -Destination $root -Recurse -Force
Copy-Item -LiteralPath tools/Install.ps1 -Destination $root -Force
& $python tools/notices.py
if($LASTEXITCODE){throw 'Notices failed'}
