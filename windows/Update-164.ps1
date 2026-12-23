# Windows 1.6.3 -> engine 1.6.4. No writes to user profiles or in-use binaries.
[CmdletBinding()]
param([switch]$CheckOnly,[switch]$Rollback)
$ErrorActionPreference='Stop'
$root=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'SuperAssist'
$ime=Join-Path $root 'ime'
$engines=Join-Path $ime 'engines'
$dest=Join-Path $engines 'v164'
$active=Join-Path $engines 'engine.active'
function Assert-Ordinary([string]$Path,[bool]$Directory) {
    $item=Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected path type: $Path"
    }
}
function Assert-Hash([string]$File,[string]$Expected) {
    Assert-Ordinary $File $false
    if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Expected) {throw "File mismatch: $File"}
}
if (![Environment]::Is64BitProcess) {throw 'Use 64-bit PowerShell.'}
foreach ($folder in @($root,$ime,$engines)) {Assert-Ordinary $folder $true}
Assert-Hash "$ime/core_private_server.exe" '6F2EAF1A2F582B9DD7078D40BA444EBDF46D13C1AC49724341D4335685D0B941'
Assert-Hash "$ime/SuperAssist.Input.1127.dll" 'EFB77C7CE798053C886A9E5F92C137C54DB9E86C9B364F9F662C8F0E0FCA51D8'
if(Test-Path -LiteralPath $active){
    Assert-Ordinary $active $false
    if ((Get-Content -Raw -LiteralPath $active).Trim() -notin 'base','v164') {throw 'An unrelated engine is active.'}
}
$files=[ordered]@{
    'core_private_server.exe'='4EBF644B3DD9940D91D607BBA5EF6AF696A04C48A17E8BBE680EB97F713CED84'
    'SuperAssist.Smart.1127.bin'='0A240D8FF6BD90C400486B2561646668D1B22379E65795D29BD7671B53457F2C'
    'core/rime.dll'='61F5793A3DFFD532B06CD9AEF4DB0314C4ABCBF75D007E4B4DA813BD910C7E62'
    'core/rime-data/build/superassist_pinyin_5.schema.yaml'='6C7051D82E131A21BA79FA5B53A1AC64B8BC05E7CEECF16246707B15C5BA796E'
    'core/rime-data/build/default.yaml'='30D874147F74473EFF86D33BDB93F32ECFCA4058B44D7F2240EAD1369F56C84E'
    'core/rime-data/build/pinyin_simp.prism.bin'='C4F24D4AD3DE32EEC61B084BD30912A2175D023EAE32D3F8A5A9D947E70642DE'
    'core/rime-data/build/pinyin_simp.reverse.bin'='D443BEB6712F9FF92AB933FBAA8BEC8BC195BE83D4A0D7A25254F2C53807943D'
    'core/rime-data/build/pinyin_simp.table.bin'='D3304E0323BA82A0776FDCD749CF426FC88D7E5B228737A3A085F3B3F9E88514'
}
$manifest=''
foreach($name in $files.Keys) {
    $manifest+=$files[$name].ToLowerInvariant()+'  '+$name+"`n"
    if($name -ne 'core_private_server.exe'){Assert-Hash "$ime/$name" $files[$name]}
}
if(!$Rollback){Assert-Hash "$PSScriptRoot/core_private_server.exe" $files['core_private_server.exe']}
if($CheckOnly){Write-Output 'Base and update verified';return}
if(!([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw 'Run from an elevated 64-bit PowerShell.'
}
$version='base'
if(!$Rollback){
    $version='v164'
    if(!(Test-Path -LiteralPath $dest)){
        $stage=Join-Path $engines ('stage-'+[Guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory("$stage/core/rime-data/build")|Out-Null
        foreach($name in $files.Keys){
            $from=if($name -eq 'core_private_server.exe'){$PSScriptRoot}else{$ime}
            [IO.File]::Copy("$from/$name","$stage/$name",$false)
            Assert-Hash "$stage/$name" $files[$name]
        }
        [IO.File]::WriteAllText("$stage/engine.sha256",$manifest,[Text.Encoding]::ASCII)
        [IO.Directory]::Move($stage,$dest)
    }
    foreach($folder in @($dest,"$dest/core","$dest/core/rime-data","$dest/core/rime-data/build")){Assert-Ordinary $folder $true}
    foreach($name in $files.Keys){Assert-Hash "$dest/$name" $files[$name]}
    Assert-Ordinary "$dest/engine.sha256" $false
    if([IO.File]::ReadAllText("$dest/engine.sha256") -cne $manifest){throw 'Invalid manifest'}
}
$tmp=Join-Path $engines ([Guid]::NewGuid().ToString('N')+'.pending')
[IO.File]::WriteAllText($tmp,$version,[Text.Encoding]::ASCII)
if([IO.File]::Exists($active)){[IO.File]::Replace($tmp,$active,[NullString]::Value)}else{[IO.File]::Move($tmp,$active)}
if([IO.File]::ReadAllText($active) -cne $version){throw 'Marker verification failed'}
Write-Output "Requested engine: $version"
