#requires -Version 7.3
param([string]$Runtime,[string]$Python='python',[switch]$Resume,[switch]$PackageOnly,
 [string]$Compiler="$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")
$ErrorActionPreference='Stop'
if ($Runtime) {$Runtime=(Resolve-Path -LiteralPath $Runtime).Path}
Set-Location -LiteralPath $PSScriptRoot
$common=@('-std=c++17','-static','-O1','-s','-DSUPERASSIST_DESKTOP','-DSUPERASSIST_ENABLE_CONFIRMED_HABITS','-DSUPERASSIST_ENGINE_BUILD=120','-Wl,--no-insert-timestamp')
$libs=@('-luuid','-loleaut32','-lole32','-lgdi32','-luser32','-ladvapi32','-lshell32')
function Build-Native([string[]]$Options){& g++.exe @common @Options @libs;if($LASTEXITCODE){throw 'C++ compilation failed'}}
if (!$PackageOnly) {
 if (!$Resume) {
  & $Python build_index.py $Runtime
  if ($LASTEXITCODE){throw 'Dictionary generation failed'}
 }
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
& $Compiler /Q SuperAssist.iss
if ($LASTEXITCODE){throw 'Packaging failed'}
