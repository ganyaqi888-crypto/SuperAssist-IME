#requires -Version 7.3
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$dir=Join-Path $PSScriptRoot "payload"
$actual=@(Get-ChildItem -LiteralPath $dir -File -Recurse -Force)
if($actual.Count -ne 21){throw 'Unexpected runtime inventory'}
$lines=@('struct Entry { const wchar_t *name; const char *sha; };','static constexpr Entry inventory[] = {')
$plan=@()
foreach($file in ($actual|Sort-Object FullName)){
 $name=[IO.Path]::GetRelativePath($dir,$file.FullName)
 if($name -notmatch '^[a-zA-Z0-9_./\\-]+$' -or $name.Contains('..') -or $file.LinkType){throw 'Unexpected file'}
 $digest=(Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant()
 $lines+=' {L"'+$name.Replace('\','\\')+'","'+$digest+'"},'
 
 $folder=[IO.Path]::GetDirectoryName($name)
 if($folder){$folder='\'+$folder}
 $plan+='Source: "payload\'+$name+'"; DestDir: "{app}\ime'+$folder+'"; Flags: ignoreversion uninsrestartdelete; Check: NeedsPayload('''+$name+''', '''+$digest+''')'
}
$lines+='};'
$lines|Set-Content -LiteralPath 'digests.h' -Encoding ascii
$plan|Set-Content -LiteralPath 'files.iss' -Encoding ascii
& windres.exe setup.rc -O coff -o setup.res
if($LASTEXITCODE){throw 'Resources failed'}
& g++.exe -municode -std=c++17 -mwindows -Wall -Wextra -static -Os -s '-Wl,--no-insert-timestamp' setup.cpp setup.res -lole32 -luuid -lshell32 -ladvapi32 -luser32 -o SuperAssist.Setup.exe
if($LASTEXITCODE){throw 'Native build failed'}
(Get-FileHash -LiteralPath .\SuperAssist.Setup.exe).Hash
