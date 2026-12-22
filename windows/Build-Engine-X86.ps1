#requires -Version 7.3
# Build the 32-bit TSF front-end (SuperAssist.Input.1127.x86.dll) with MSVC x86.
# The x86 front-end talks to the same x64 core_private_server.exe through the
# named pipe, so only the TSF DLL itself is compiled for x86.
param([string]$Vcvars32 = 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars32.bat')
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$target = 'SuperAssist.Input.1127.x86.dll'
if (!(Test-Path -LiteralPath $Vcvars32)) { throw "Missing vcvars32.bat: $Vcvars32" }
$src = Join-Path $PSScriptRoot 'src'
$build = Join-Path ([IO.Path]::GetTempPath()) ('superassist-x86-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Path $build -Force | Out-Null
try {
    $def = @"
LIBRARY $target
EXPORTS
  DllGetClassObject PRIVATE
  DllCanUnloadNow PRIVATE
"@
    [IO.File]::WriteAllText((Join-Path $build 'exports.def'), $def, [Text.Encoding]::ASCII)
    $envLines = & $env:ComSpec /c "call `"$Vcvars32`" >nul 2>&1 && set" 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'vcvars32 failed' }
    foreach ($line in $envLines) {
        if ($line -match '^([^=]+)=(.*)$') { Set-Item -Path ("Env:" + $Matches[1]) -Value $Matches[2] }
    }
    Push-Location -LiteralPath $build
    try {
        $cpps = @('tsf_dll.cpp','core_pipe_transport.cpp','tsf_native_processor.cpp','tsf_candidate_ui.cpp','candidate_window.cpp','habit_engine.cpp') | ForEach-Object { Join-Path $src $_ }
        & cl.exe /nologo /c /std:c++17 /O1 /MT /EHsc /DNOMINMAX /DWINBOOL=BOOL /DSUPERASSIST_DESKTOP /DSUPERASSIST_ENABLE_CONFIRMED_HABITS ("/I$src") @cpps *> compile.log
        if ($LASTEXITCODE -ne 0) { Get-Content compile.log -Tail 30; throw 'x86 compile failed' }
        $rc = (Get-Command rc.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
        if (!$rc) {
            $rc = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\rc.exe" -File | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
            if (!$rc) { throw 'Windows SDK resource compiler missing' }
        }
        & $rc /nologo /fo notes_x86.res (Join-Path $PSScriptRoot 'notes.rc') *> rc.log
        if ($LASTEXITCODE -ne 0) { Get-Content rc.log -Tail 20; throw 'x86 resource failed' }
        $out = Join-Path $build $target
        & link.exe /nologo /DLL ("/DEF:" + (Join-Path $build 'exports.def')) ("/OUT:$out") /MACHINE:X86 /SUBSYSTEM:WINDOWS /OPT:REF /OPT:ICF /DYNAMICBASE /NXCOMPAT tsf_dll.obj core_pipe_transport.obj tsf_native_processor.obj tsf_candidate_ui.obj candidate_window.obj habit_engine.obj notes_x86.res user32.lib gdi32.lib ole32.lib oleaut32.lib advapi32.lib uuid.lib shell32.lib *> link.log
        if ($LASTEXITCODE -ne 0) { Get-Content link.log -Tail 20; throw 'x86 link failed' }
        Copy-Item -LiteralPath $out -Destination (Join-Path $PSScriptRoot $target) -Force
        (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $target)).Hash.ToLowerInvariant()
    } finally {
        Pop-Location
    }
} finally {
    $safe = [IO.Path]::GetFullPath($build)
    if ([IO.Path]::GetDirectoryName($safe) -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and [IO.Path]::GetFileName($safe) -match '^superassist-x86-[0-9a-f]{8}$' -and !(Get-Item -LiteralPath $safe).LinkType) { Remove-Item -LiteralPath $safe -Recurse -Force }
}
