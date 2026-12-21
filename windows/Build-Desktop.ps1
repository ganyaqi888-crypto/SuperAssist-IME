#requires -Version 7.3
param([Parameter(Mandatory)][string]$SdkRoot,[Parameter(Mandatory)][string]$Inputs,
      [Parameter(Mandatory)][string]$Output,[switch]$ReuseRuntime)
$ErrorActionPreference='Stop'
$SdkRoot=(Resolve-Path -LiteralPath $SdkRoot).Path
$Inputs=(Resolve-Path -LiteralPath $Inputs).Path
$Output=[IO.Path]::GetFullPath($Output)
$dotnet="$SdkRoot\dotnet.exe"
$work=[IO.Directory]::CreateTempSubdirectory('SA-publish-').FullName
$src=Join-Path $PSScriptRoot 'companion'
function Check-File($File,$Hash){
 if ((Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash -ne $Hash){ throw "Unexpected dependency $File" }
}
Check-File $dotnet '674A11FD94AB276490E4A7246857DD8653AE122BADEB4435B941EE34303A1C46'
$script:expected=Get-Content -Raw -LiteralPath "$src\inputs.json" | ConvertFrom-Json -AsHashtable
foreach($f in $expected.Keys){
 if ($f -notmatch '^[a-zA-Z0-9_/.-]+$' -or $f.Contains('..') -or $f.StartsWith('/')){ throw 'Invalid input name' }
 Check-File "$Inputs\$f" $expected[$f]
}
$rt=Join-Path $Output 'runtime'
if(!$ReuseRuntime){
 Check-File "$SdkRoot\sdk.zip" '729B37A775298CDE91407534657FA090E752D07A4118A91B4DC2452F06414708'
 if(Test-Path -LiteralPath $rt){throw 'Use a fresh output directory'}
 $archive=[IO.Compression.ZipFile]::OpenRead("$SdkRoot\sdk.zip")
 try{
  $files=@($archive.Entries|Where-Object FullName -cmatch '^(?:LICENSE\.txt|ThirdPartyNotices\.txt|host/fxr/9\.0\.23/hostfxr\.dll|shared/Microsoft\.(?:NETCore|AspNetCore|WindowsDesktop)\.App/9\.0\.23/(?:[a-zA-Z0-9-]+/)?(?:[a-zA-Z0-9_.-]+\.(?:dll|json|txt)|\.version|createdump\.exe))$')
  if($files.Count -ne 619){throw 'Incomplete .NET package'}
  foreach($entry in $files){
   $target=Join-Path $rt $entry.FullName
   [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
   [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$target,$false)
  }
 }finally{$archive.Dispose()}
}
Check-File "$rt\host\fxr\9.0.23\hostfxr.dll" 'C4DA9C6A89CBB332FC428E12943176D2AAE45F4C8D1716D6393D921FC9195C9D'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_HOME=$env:NUGET_PACKAGES=$work
$out=Join-Path $Output 'settings'
# Do not mix a reused runtime with retired model files or nested notices.
if(Test-Path -LiteralPath "$out\models\ocr\det.onnx"){throw 'Use a fresh output for the new desktop model inventory'}
if (!$ReuseRuntime -and (Test-Path -LiteralPath $out)){throw 'Settings directory must be new'}
& $dotnet publish "$src\SuperAssist.Settings.csproj" -c Release --configfile "$src\NuGet.Config" -o $out --self-contained false "-p:Inputs=$Inputs" "-p:BaseIntermediateOutputPath=$work/obj/" "-p:OutputPath=$work/bin/" -p:NuGetAudit=false -p:UseSharedCompilation=false -v:q
if($LASTEXITCODE){throw 'Desktop companion failed'}
foreach($f in $expected.Keys){
 $target=Join-Path $out $f
 [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
 if(!(Test-Path -LiteralPath $target)){[IO.File]::Copy("$Inputs\$f",$target)}
 Check-File $target $expected[$f]
}
& "$src\Library\Build-Pdf.ps1" -OutputDir $out
if ($LASTEXITCODE){throw 'PDF helper failed'}
foreach($file in Get-ChildItem "$src\Translation" -Recurse -File){
 if($file.Name -eq 'NOTICE.md' -or $file.Directory.Name -eq 'licenses'){
  $relative=[IO.Path]::GetRelativePath("$src\Translation",$file.FullName)
  $target=Join-Path "$out\licenses\translation" $relative
  [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
  [IO.File]::Copy($file.FullName,$target,$true)
 }
}
$expectedNames=@($expected.Keys)+@('SuperAssist.Settings.exe','SuperAssist.Settings.dll','SuperAssist.Settings.deps.json','SuperAssist.Settings.runtimeconfig.json','SuperAssistPageRenderer.exe')
$build=@{}
foreach($folder in @($out,$rt)){
 foreach($file in Get-ChildItem -LiteralPath $folder -Recurse -Force -File){
  $rel=[IO.Path]::GetRelativePath($folder,$file.FullName).Replace('\','/')
  if ($folder -eq $out -and $rel -notin $expectedNames -and $rel -notmatch '^licenses/translation/([A-Za-z0-9./_-]+)$'){throw "Unexpected file $rel"}
  if($file.LinkType -or $rel.Contains('..')){throw "Invalid output $rel"}
  $build[[IO.Path]::GetRelativePath($Output,$file.FullName)]=(Get-FileHash -LiteralPath $file.FullName).Hash
 }
}
foreach($name in $expectedNames){if(!$build.ContainsKey("settings\"+$name.Replace('/','\'))){throw "Missing $name"}}
$build|ConvertTo-Json|Set-Content -LiteralPath "$Output\inventory.json" -Encoding utf8
$env:DOTNET_DISABLE_GUI_ERRORS='1'
$p=Start-Process -FilePath "$out\SuperAssist.Settings.exe" -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
if ($p.ExitCode -ne 0){throw "Offline desktop verification failed $($p.ExitCode)"}
$p=Start-Process -FilePath "$out\SuperAssist.Settings.exe" -ArgumentList '--bar-test' -WindowStyle Hidden -Wait -PassThru
if ($p.ExitCode -ne 0){throw "Toolbar layout test failed $($p.ExitCode)"}
$p=Start-Process -FilePath "$out\SuperAssist.Settings.exe" -ArgumentList '--studio-test' -WindowStyle Hidden -Wait -PassThru
if ($p.ExitCode -ne 0){throw "Independent tool layout test failed $($p.ExitCode)"}
"Desktop companion built in $out"
