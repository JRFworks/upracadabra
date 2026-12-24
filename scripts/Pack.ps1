#requires -Version 7.2
param([ValidatePattern('^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z')][string]$Version='0.3.56',[switch]$Candidate,[switch]$PerMachine,[switch]$Harness,[switch]$Dev,[string]$CompilerPath)
$ErrorActionPreference='Stop'
if(@($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }).Count -gt 0){throw 'Version components must fit the Windows/Inno version range (0..65535).'}
$projectRoot=[IO.Path]::GetFullPath([IO.Path]::Combine($PSScriptRoot,'..'))
if(!$Candidate -or $Harness){throw 'Only the approved separate actual-app Inno candidate is supported.'}
foreach($marker in @('Directory.Build.props','src\Upracadabra.App\Upracadabra.App.csproj','src\Upracadabra.Core\Upracadabra.Core.csproj','src\Upracadabra.Platform.Windows\Upracadabra.Platform.Windows.csproj','installer\Upracadabra.iss')){
 if(!(Test-Path -LiteralPath (Join-Path $projectRoot $marker) -PathType Leaf)){throw ('Required Upracadabra project marker is missing: '+$marker)}
}
$buildVersion = if ($Dev) { "$Version-preview" } else { $Version }
$publish=[IO.Path]::GetFullPath([IO.Path]::Combine($projectRoot,'artifacts','publish',$buildVersion))
$output=[IO.Path]::GetFullPath([IO.Path]::Combine($projectRoot,'artifacts','candidates',$buildVersion,'releases-final'))
$rootPrefix=$projectRoot.TrimEnd([IO.Path]::DirectorySeparatorChar)+[IO.Path]::DirectorySeparatorChar
$isolated = Join-Path $projectRoot "artifacts\build\$buildVersion"
foreach($path in @($publish,$output,$isolated)){
 if(!$path.StartsWith($rootPrefix,[StringComparison]::OrdinalIgnoreCase)){throw 'Candidate output must stay within the project root.'}
 $ancestor=$path
 while($ancestor -and $ancestor.StartsWith($projectRoot,[StringComparison]::OrdinalIgnoreCase)){
  if(Test-Path -LiteralPath $ancestor){
   $item=Get-Item -LiteralPath $ancestor -Force
   if(($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw 'Candidate output cannot be redirected through a filesystem link.'}
   if(!$item.PSIsContainer){throw 'Candidate output path or ancestor is not a directory.'}
  }
  if($ancestor.Equals($projectRoot,[StringComparison]::OrdinalIgnoreCase)){break}
  $ancestor=Split-Path -Parent $ancestor
 }
 if([IO.Directory]::Exists($path) -and [IO.Directory]::GetFileSystemEntries($path).Count -gt 0){throw 'Candidate/publish output already exists. Preserve frozen bytes.'}
}
# Resolve Inno relative to standard installation folders. Never run a PATH match.
if ($CompilerPath) {
 if (![IO.Path]::IsPathFullyQualified($CompilerPath) -or [IO.Path]::GetFileName($CompilerPath) -ne 'ISCC.exe') { throw 'Expected an absolute path to ISCC.exe.' }
 $compiler = [IO.Path]::GetFullPath($CompilerPath)
} else {
 $paths = @(
   (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Inno Setup 7\ISCC.exe')
   (Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'Inno Setup 7\ISCC.exe')
   (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Inno Setup 7\ISCC.exe')
 )
 $compiler = $paths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
 if (!$compiler) { throw 'Inno Setup 7 was not found. Set -CompilerPath to its ISCC.exe.' }
}
$toolRoot=Split-Path -LiteralPath $compiler
foreach($name in @('ISCC.exe','ISCmplr.dll','ISPP.dll','islzma-x64.dll','iszlib-x64.dll','isbzip-x64.dll','is7z.dll','is7z-x64.dll')){
 $signature=Get-AuthenticodeSignature -LiteralPath (Join-Path $toolRoot $name)
 if($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Pyrsys B.V.'){throw ('Official compiler/module trust check failed: '+$name)}
}
$gate=Join-Path $PSScriptRoot 'privacy.py'
function Invoke-UpracadabraCheck([string]$Phase, [string]$Folder) {
 & python -I -B $gate $Phase --version $buildVersion --folder $Folder
 if ($LASTEXITCODE -ne 0) { throw "Privacy or integrity check failed ($Phase). Packaging stopped." }
}
Invoke-UpracadabraCheck source $projectRoot
dotnet publish ([IO.Path]::Combine($projectRoot,'src\Upracadabra.App\Upracadabra.App.csproj')) -c Release -r win-x64 --self-contained true --artifacts-path $isolated -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false -p:Distribution=Desktop -p:Version=$buildVersion -p:DebugType=None -p:DebugSymbols=false -o $publish
if($LASTEXITCODE -ne 0){throw 'Publish failed.'}
if(Test-Path -LiteralPath (Join-Path $publish 'Velopack.dll')){throw 'Publish still contains retired Velopack dependency; use a fresh reviewed output.'}
Invoke-UpracadabraCheck payload $publish
$variant = @()
if ($Dev) { $variant += "--define=DevPreview=1" }
& $compiler --no-ide-signtools @variant "--define=AppVersion=$Version" "--define=PublishDir=$publish" "--define=CandidateDir=$output" ([IO.Path]::Combine($projectRoot,'installer','Upracadabra.iss'))
if($LASTEXITCODE -ne 0){throw 'Inno compilation failed; no alternate execution route is attempted.'}
if (!$Dev) {
 $name="Upracadabra-Setup-$Version-win-x64-stable.exe"
 $file=Join-Path $output $name
 $manifest=[ordered]@{SchemaVersion=1;PackageId='JRF.Upracadabra';Version=$Version;Channel='win-x64-stable';Architecture='x64';FileName=$name;Size=(Get-Item -LiteralPath $file).Length;Sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash}
 $manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'upracadabra-win-x64-stable.json') -Encoding utf8NoBOM
}
Invoke-UpracadabraCheck payload $publish
Invoke-UpracadabraCheck installer $output
'Local Inno candidate compiled. It has not been installed or published; output trust is assessed separately.'
