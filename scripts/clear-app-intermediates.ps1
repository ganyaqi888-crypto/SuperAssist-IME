# Run only after Gradle has finished. Outputs, reports and signing files are never targets.
[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference='Stop'
$project=(Get-Item -LiteralPath (Join-Path $PSScriptRoot '..')).FullName
$app=Get-Item -LiteralPath (Join-Path $project 'app')
$build=Get-Item -LiteralPath (Join-Path $app.FullName 'build')
if ($app.LinkType -or $build.LinkType -or $build.Parent.FullName -ne $app.FullName) { throw 'Unexpected app build root' }
foreach ($name in 'intermediates','generated','tmp','kotlin','kspCaches') {
    $path=Join-Path $build.FullName $name
    if (!(Test-Path -LiteralPath $path -PathType Container)) { continue }
    $dir=Get-Item -LiteralPath $path
    if ($dir.Parent.FullName -ne $build.FullName -or $dir.LinkType) { throw 'Unexpected intermediate path' }
    $protected=Get-ChildItem -LiteralPath $dir.FullName -Force -Recurse | Where-Object {
        ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $_.Name -match '^\.git$|\.(jks|p12|keystore|pfx)$'
    } | Select-Object -First 1
    if ($protected) { Write-Warning "Protected entry in $name, skipping"; continue }
    if ($PSCmdlet.ShouldProcess($dir.FullName,'Remove generated Android build cache')) {
        Remove-Item -LiteralPath $dir.FullName -Recurse -Force
    }
}
