# Run directly with PowerShell; no build, compiler invocation or publish occurs.
$ErrorActionPreference='Stop'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('Upracadabra-PackContract-'+[Guid]::NewGuid().ToString('N'))
$markers=@('Directory.Build.props','src\Upracadabra.App\Upracadabra.App.csproj','src\Upracadabra.Core\Upracadabra.Core.csproj','src\Upracadabra.Platform.Windows\Upracadabra.Platform.Windows.csproj','installer\Upracadabra.iss')
$passed=0
$failed=0
function New-Fixture {
 $root=Join-Path $testRoot ([Guid]::NewGuid().ToString('N'))
 New-Item -ItemType Directory -Path (Join-Path $root 'scripts') -Force | Out-Null
 Copy-Item -LiteralPath (Join-Path $repoRoot 'scripts\Pack.ps1') -Destination (Join-Path $root 'scripts\Pack.ps1')
 foreach($marker in $markers){
  $path=Join-Path $root $marker
  New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
  Copy-Item -LiteralPath (Join-Path $repoRoot $marker) -Destination $path
 }
 return $root
}
# A valid preflight reaches this sentinel; it never checks real tooling or runs dotnet.
function Get-AuthenticodeSignature { throw 'PACK_TEST_EXECUTION_BOUNDARY' }
function dotnet { throw 'PACK_TEST_UNEXPECTED_PUBLISH' }
function Assert-Rejected($name,$root,$version,$expected,$candidate=$true,$harness=$false){
 $before=@(Get-ChildItem -LiteralPath $root -File -Recurse | ForEach-Object { $_.FullName+':'+(Get-FileHash -LiteralPath $_.FullName).Hash })
 $errorText=''
 try { & (Join-Path $root 'scripts\Pack.ps1') -CompilerPath (Join-Path $root 'ISCC.exe') -Version $version -Candidate:$candidate -Harness:$harness | Out-Null }
 catch { $errorText=$_.Exception.Message }
 $after=@(Get-ChildItem -LiteralPath $root -File -Recurse | ForEach-Object { $_.FullName+':'+(Get-FileHash -LiteralPath $_.FullName).Hash })
 if($errorText -notmatch $expected -or @(Compare-Object $before $after).Count -ne 0){
  $script:failed++; Write-Output "FAIL $name : $errorText"
 } else { $script:passed++; Write-Output "PASS $name" }
}
try {
 $root=New-Fixture
 Assert-Rejected 'Portable 0.2.0 project reaches tooling boundary' $root '0.2.0' '^PACK_TEST_EXECUTION_BOUNDARY$'
 Assert-Rejected 'Existing 0.1.13 version reaches tooling boundary' $root '0.1.13' '^PACK_TEST_EXECUTION_BOUNDARY$'
 foreach($version in @('../0.2.0','0.2','0.2.0.0','0.2.0-beta','00.2.0',"0.2.0`n",'65536.2.0')){
  Assert-Rejected "Invalid version [$($version.Trim())]" $root $version 'Version'
 }
 Assert-Rejected 'Candidate is required' $root '0.2.0' 'Only the approved' $false
 Assert-Rejected 'Harness is refused' $root '0.2.0' 'Only the approved' $true $true
 foreach($marker in $markers){
  $missingRoot=New-Fixture
  Remove-Item -LiteralPath (Join-Path $missingRoot $marker)
  Assert-Rejected "Missing project marker $marker" $missingRoot '0.2.0' 'project marker'
 }
 foreach($relative in @('artifacts\publish\0.2.0','artifacts\candidates\0.2.0\releases-final')){
  $occupiedRoot=New-Fixture
  $occupied=Join-Path $occupiedRoot $relative
  New-Item -ItemType Directory -Path (Join-Path $occupied 'nested') -Force | Out-Null
  Set-Content -LiteralPath (Join-Path $occupied 'nested\frozen.bin') -Value 'Frozen candidate bytes'
  Assert-Rejected "Occupied output $relative" $occupiedRoot '0.2.0' 'output already exists'
 }
 $fileRoot=New-Fixture
 Set-Content -LiteralPath (Join-Path $fileRoot 'artifacts') -Value 'Preserve this file'
 Assert-Rejected 'Artifact ancestor cannot be a file' $fileRoot '0.2.0' 'not a directory'
 Write-Output "Packaging contracts: $passed passed, $failed failed. No publish/build/package executed."
 if($failed -gt 0){throw "$failed packaging contract checks failed."}
} finally {
 $resolved=[IO.Path]::GetFullPath($testRoot)
 $tempPrefix=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')+'\'
 if(!$resolved.StartsWith($tempPrefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Refusing cleanup outside temporary directory.'}
 Remove-Item -LiteralPath $resolved -Recurse -Force
}
