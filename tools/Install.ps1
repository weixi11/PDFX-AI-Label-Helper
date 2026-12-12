param([string]$Target,[int]$WaitFor,[string]$Restart)
$ErrorActionPreference='Stop'
function Assert-Closed {
    foreach($p in (Get-Process -Name PXCEditor,PDFXEdit -ErrorAction SilentlyContinue)){
        if(!$p.Path -or (Split-Path $p.Path -Parent) -eq $editor){
            throw 'Please save your PDFs and exit PDF-XChange Editor first.'
        }
    }
}
function Assert-Files([string]$Root){
    foreach($name in $hashes.Keys){
        if((Get-FileHash -LiteralPath (Join-Path $Root $name) -Algorithm SHA256).Hash -ne $hashes[$name]){
            throw "SHA256 mismatch: $name"
        }
    }
}
function Install-Plugin {
    if(!$Target){
        Add-Type -AssemblyName System.Windows.Forms
        $dialog=New-Object System.Windows.Forms.OpenFileDialog
        $dialog.Title='Select PDF-XChange Editor (x64)'
        $dialog.Filter='PDF-XChange Editor|PXCEditor.exe;PDFXEdit.exe'
        if($dialog.ShowDialog() -ne 'OK'){return}
        $Target=Join-Path (Split-Path $dialog.FileName -Parent) 'Plugins.x64'
    }
    $Target=(Resolve-Path -LiteralPath $Target).Path
    $editor=Split-Path $Target -Parent
    $hosts=@('PXCEditor.exe','PDFXEdit.exe' | ForEach-Object {Join-Path $editor $_} | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf})
    if((Split-Path $Target -Leaf) -ne 'Plugins.x64' -or !$hosts.Count -or
        ($Restart -and $Restart -notin $hosts)){throw 'Invalid PDF-XChange Editor directory.'}
    $source=$PSScriptRoot
    if($WaitFor){
        $source=Join-Path $source 'payload'
        $running=Get-Process -Id $WaitFor -ErrorAction SilentlyContinue
        if($running -and ($running.Path -ne $Restart -or !$running.WaitForExit(60000))){
            throw 'Editor did not exit. Update cancelled.'
        }
        $launcher=[IO.Path]::GetFullPath((Join-Path $editor '..\..\..\PDFXChangeEditorPlusPortable.exe'))
        if(Test-Path -LiteralPath $launcher -PathType Leaf){
            foreach($wrapper in (Get-Process -Name PDFXChangeEditorPlusPortable -ErrorAction SilentlyContinue)){
                if($wrapper.Path -eq $launcher -and !$wrapper.WaitForExit(30000)){
                    throw 'Portable launcher still active. Update cancelled.'
                }
            }
            $Restart=$launcher
        }
    }
    Assert-Closed
    $parts=@('AIAnnotation.pvp','AIAnnotation.Core.dll','AIAnnotation')
    $hashes=@{}
    foreach($line in (Get-Content -LiteralPath "$source\manifest.sha256" -Encoding UTF8)){
        if($line -notmatch '^([0-9a-f]{64})  (AIAnnotation\.pvp|AIAnnotation\.Core\.dll|AIAnnotation/[a-zA-Z0-9_./+-]+)$' -or $Matches[2].Contains('..')){
            throw 'Invalid manifest.'
        }
        $hashes[$Matches[2]]=$Matches[1]
    }
    foreach($required in @('AIAnnotation.pvp','AIAnnotation.Core.dll','AIAnnotation/Engine/worker.exe','AIAnnotation/Interop/AIAnnotation.Interop.dll','AIAnnotation/Install.ps1')){
        if(!$hashes.ContainsKey($required)){throw "Missing file: $required"}
    }
    Assert-Files $source
    $stamp=(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)
    $backup=Join-Path $editor "AIAnnotation-backups\$stamp"
    $stage=Join-Path $backup 'candidate'
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    foreach($name in $hashes.Keys){
        $dest=Join-Path $stage $name
        [IO.Directory]::CreateDirectory((Split-Path $dest -Parent)) | Out-Null
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination $dest
    }
    Assert-Files $stage
    Assert-Closed
    $old=@()
    $installed=@()
    try{
        foreach($name in $parts){
            $path=Join-Path $Target $name
            if(Test-Path -LiteralPath $path){
                Move-Item -LiteralPath $path -Destination $backup
                $old+=$name
            }
        }
        foreach($name in $parts){
            Move-Item -LiteralPath (Join-Path $stage $name) -Destination $Target
            $installed+=$name
        }
        Assert-Files $Target
    }catch{
        $failure=$_
        foreach($name in $installed){Move-Item -LiteralPath (Join-Path $Target $name) -Destination $stage}
        foreach($name in $old){Move-Item -LiteralPath (Join-Path $backup $name) -Destination $Target}
        throw "Installation failed. Previous files restored. $failure"
    }
    [IO.Directory]::Delete($stage)
    if($old.Count){Write-Output "Backup: $backup"}else{[IO.Directory]::Delete($backup)}
    Write-Output "AIAnnotation installed and verified: $Target"
    if($Restart){Start-Process -FilePath $Restart -WorkingDirectory (Split-Path $Restart -Parent)}
}
$mutex=New-Object Threading.Mutex($false,'Local\AIAnnotationInstall')
try{
    if(!$mutex.WaitOne(0)){throw 'Another installation is in progress.'}
    try{Install-Plugin}finally{$mutex.ReleaseMutex()}
}catch{
    if($WaitFor){
        Add-Type -AssemblyName System.Windows.Forms
        [Windows.Forms.MessageBox]::Show($_.Exception.Message,'AIAnnotation') | Out-Null
    }
    throw
}finally{$mutex.Dispose()}
