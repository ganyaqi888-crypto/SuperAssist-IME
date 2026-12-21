#requires -Version 7.3
param([string]$Runtime,[string]$Python='python',[switch]$Resume,[switch]$PackageOnly,[switch]$NativeOnly,[string]$DesktopRoot,
 [string]$Compiler="$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference='Stop'
if ($Runtime) {$Runtime=(Resolve-Path -LiteralPath $Runtime).Path}
if(!$NativeOnly){$DesktopRoot=(Resolve-Path -LiteralPath $DesktopRoot).Path}
Set-Location -LiteralPath $PSScriptRoot
$common=@('-std=c++17','-static','-O2','-s','-DSUPERASSIST_DESKTOP','-DSUPERASSIST_ENABLE_CONFIRMED_HABITS','-DSUPERASSIST_ENGINE_BUILD=140','-Wl,--no-insert-timestamp')
$libs=@('-luuid','-loleaut32','-lole32','-lgdi32','-luser32','-ladvapi32','-lshell32')
function Build-Native([string[]]$Options){& g++.exe @common @Options @libs;if($LASTEXITCODE){throw 'C++ compilation failed'}}
if (!$PackageOnly) {
 if (!$Resume) {
  & $Python build_index.py $Runtime
  if ($LASTEXITCODE){throw 'Dictionary generation failed'}
 }
 $index=(Get-FileHash 'payload/SuperAssist.Smart.1127.bin' -Algorithm SHA256).Hash
 $digest=([Convert]::FromHexString($index) -join ',')
 if(!(Get-Content 'src/smart_digest.h' -Raw).Contains("modelSha[32]={"+$digest+"}")){throw 'Index mismatch. Rebuild in a clean directory without -Resume.'}
 & windres.exe notes.rc -O coff -o notes.res
 if ($LASTEXITCODE){throw 'Resource compilation failed'}
 Build-Native @('-municode','src/core_private_server.cpp','src/rime_session.cpp','src/habit_engine.cpp','notes.res','-o','payload/core_private_server.exe')
 Build-Native @('-shared','-Wl,--image-base,0x1ebaa0000','src/tsf_dll.cpp','src/core_pipe_transport.cpp','src/tsf_candidate_ui.cpp','src/candidate_window.cpp','src/habit_engine.cpp','src/tsf_native_processor.cpp','notes.res','-o','payload/SuperAssist.Input.1127.dll')
 & pwsh -NoProfile -File Build-Engine-X86.ps1
 if ($LASTEXITCODE){throw 'x86 compilation failed'}
 Copy-Item -LiteralPath SuperAssist.Input.1127.x86.dll -Destination payload -Force
}
& ./Compile-Helper.ps1
Copy-Item -LiteralPath SuperAssist.Setup.exe -Destination payload -Force
try {
 foreach ($test in '--model-tests','--verify-only') {
  $p=Start-Process -FilePath "$PWD\payload\SuperAssist.Setup.exe" -WindowStyle Hidden -ArgumentList $test -Wait -PassThru
  if ($p.ExitCode){throw "Verification failed $test ($($p.ExitCode))"}
  "Passed $test"
 }
} finally {Remove-Item -LiteralPath "$PSScriptRoot\payload\SuperAssist.Setup.exe"}
if($NativeOnly){return}
& $Python smoke.py
if($LASTEXITCODE){throw 'Packaged backend smoke test failed'}
$desktopFiles=Get-Content -LiteralPath "$DesktopRoot\inventory.json" -Raw | ConvertFrom-Json -AsHashtable
if ($desktopFiles.Count -lt 662){throw 'Incomplete desktop package'}
$files=foreach($entry in $desktopFiles.GetEnumerator()){
 $name=$entry.Key
 if($name -notmatch '^(runtime|settings)\\[A-Za-z0-9_.\\-]+$' -or $name.Contains('..')){throw 'Invalid inventory path'}
 $file=Get-Item -LiteralPath "$DesktopRoot\$name" -Force
 if($file.LinkType -or $entry.Value -ne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Desktop dependency changed $name"}
 'Source: "{#DeskRoot}\'+$name+'"; DestDir: "{app}\'+[IO.Path]::GetDirectoryName($name)+'"; Flags: ignoreversion uninsrestartdelete'
}
$files|Set-Content -LiteralPath 'desktop-files.iss' -Encoding ascii
& $Compiler /Q "/DDeskRoot=$DesktopRoot" SuperAssist.iss
if ($LASTEXITCODE){throw 'Packaging failed'}
