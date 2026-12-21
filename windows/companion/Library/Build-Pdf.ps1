#requires -Version 7.3
param(
 [Parameter(Mandatory)][string]$OutputDir,
 [string]$Vcvars64='C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat'
)
$ErrorActionPreference='Stop'
if(!(Test-Path -LiteralPath $Vcvars64)){throw 'Missing Visual Studio x64 C++ tools'}
$dest=[IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($OutputDir)).FullName
$temp=[IO.Directory]::CreateTempSubdirectory('SuperAssist-Pdf-')
$environment=@{}
try{
 $lines=& $env:ComSpec /d /c "call ""$Vcvars64"" >nul && set"
 if($LASTEXITCODE){throw 'vcvars64 failed'}
 foreach($line in $lines){
  if($line -match '^([^=]+)=(.*)$'){
   $key=$Matches[1]
   $environment[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
   [Environment]::SetEnvironmentVariable($key,$Matches[2],'Process')
  }
 }
 Push-Location -LiteralPath $temp.FullName
 try{
  & cl.exe /nologo /std:c++20 /utf-8 /O1 /MT /EHsc /permissive- /guard:cf /DNOMINMAX /DUNICODE /D_UNICODE "$PSScriptRoot\PdfPage.cpp" "/Fe:$dest\SuperAssistPageRenderer.exe" /link /DYNAMICBASE /NXCOMPAT /guard:cf /DELAYLOAD:mfplat.dll /DELAYLOAD:mfreadwrite.dll delayimp.lib windowsapp.lib
  if($LASTEXITCODE){throw 'PDF page renderer failed to compile'}
 } finally { Pop-Location }
}finally{
 foreach ($pair in $environment.GetEnumerator()){
  [Environment]::SetEnvironmentVariable($pair.Key,$pair.Value,'Process')
 }
 if($temp.Parent.FullName.TrimEnd('\') -eq [IO.Path]::GetTempPath().TrimEnd('\') -and $temp.Name.StartsWith('SuperAssist-Pdf-') -and !$temp.LinkType){
   Remove-Item -LiteralPath $temp.FullName -Force -Recurse
 }
}
