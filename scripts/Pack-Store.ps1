#requires -Version 7.2
# Produce an unsigned MSIX for local validation. Never sign, register or upload.
[CmdletBinding(DefaultParameterSetName='Lab')]
param(
    [Parameter(Mandatory,ParameterSetName='Lab')][switch]$Lab,
    [Parameter(ParameterSetName='Lab')][ValidateRange(1,65535)][int]$Revision=1,
    [Parameter(Mandatory,ParameterSetName='Partner')][string]$PartnerIdentity,
    [Parameter(Mandatory,ParameterSetName='Partner')][version]$PackageVersion,
    [ValidatePattern('^(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z')]
    [string]$Version='0.3.54'
)
$ErrorActionPreference='Stop'
if (@($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }).Count) { throw 'Invalid Windows version.' }
if ($PSCmdlet.ParameterSetName -eq 'Lab' -and !$Lab) { throw 'Specify -Lab for a test-only identity.' }
$root=Split-Path -Parent $PSScriptRoot
$assets=Join-Path $root 'installer\Store'
$make=Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin\10.0.26100.0\x64\makeappx.exe'
$gate=Join-Path $PSScriptRoot 'privacy.py'
[xml]$xml=Get-Content -LiteralPath "$assets\AppxManifest.xml" -Raw
$manifest=$xml.DocumentElement
if ($Lab) {
    $buildVersion="$Version-preview"
    $PackageVersion=[version]"$Version.$Revision"
    $kind="lab-$Revision"
} else {
    if ($PackageVersion.Major -lt 1 -or $PackageVersion.Revision -ne 0 -or
        $PackageVersion.Major -gt 65535 -or $PackageVersion.Minor -gt 65535 -or $PackageVersion.Build -gt 65535) {
        throw 'Supply a four-part Store version with positive major and zero revision.'
    }
    $path=(Get-Item -LiteralPath $PartnerIdentity -Force).FullName
    if ($path.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Keep Partner Center identity outside the source checkout.'
    }
    $product=Get-Content -LiteralPath $path -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
    if ($product.Count -ne 4) { throw 'Supply only the four product identity values.' }
    foreach ($key in 'Name','Publisher','PublisherDisplayName','DisplayName') {
        $v=$product[$key]
        if ($v -isnot [string] -or !$v.Trim() -or $v -cne $v.Trim() -or
            $v -match '[\x00-\x1f]|Store ?Lab|Offline ?Check|placeholder|packaging check|example') {
            throw "Invalid or test identity field $key"
        }
    }
    if ($product.Name -cnotmatch '^[a-zA-Z0-9.-]{3,50}$' -or $product.Publisher -cnotmatch '^CN=.{1,8189}$' -or
        $product.DisplayName -cnotin 'Upracadabra!', 'Upracadabra') { throw 'Check the reserved product identity.' }
    $manifest.Identity.SetAttribute('Name',$product.Name)
    $manifest.Identity.SetAttribute('Publisher',$product.Publisher)
    $manifest.Properties.DisplayName=$product.DisplayName
    $manifest.Properties.PublisherDisplayName=$product.PublisherDisplayName
    $manifest.Applications.Application.VisualElements.SetAttribute('DisplayName',$product.DisplayName)
    $buildVersion=$Version
    $kind="partner-$PackageVersion"
}
$manifest.Identity.SetAttribute('Version',$PackageVersion.ToString())
foreach ($node in @($xml.SelectNodes('//comment()'))) { [void]$node.ParentNode.RemoveChild($node) }
$dir=$root
foreach ($part in 'artifacts','store',$buildVersion,$kind) {
    $dir=Join-Path $dir $part
    if (Test-Path -LiteralPath $dir) {
        $item=Get-Item -LiteralPath $dir -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $part -eq $kind) {
            throw 'Refusing redirected or occupied package output.'
        }
    }
}
$signature=Get-AuthenticodeSignature -LiteralPath $make
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Microsoft Corporation[, ]') {
    throw 'Expected Microsoft Windows SDK packaging tool.'
}
python -I -B $gate source
if ($LASTEXITCODE) { throw 'Source review failed.' }
$payload=Join-Path $dir 'app'
$msix=Join-Path $dir 'Upracadabra.msix'
dotnet publish "$root\src\Upracadabra.App" -c Release -r win-x64 --self-contained true --artifacts-path "$dir\build" -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false -p:Distribution=Store -p:Version=$buildVersion -p:DebugType=None -p:DebugSymbols=false -o $payload
if ($LASTEXITCODE) { throw 'Store build failed.' }
python -I -B $gate payload --store --version $buildVersion --folder $payload
if ($LASTEXITCODE) { throw 'Store payload review failed.' }

$xml.Save("$dir\AppxManifest.xml")
$map=[Collections.Generic.List[string]]::new()
$map.Add('[Files]')
$expected=@{}
function Add-PackageEntry([string]$Source,[string]$Name) {
    if ($Name -match '(^[\\/]|:|\.\.|"|[\r\n])' -or $Source -match '["\r\n]') { throw 'Unsafe package entry.' }
    $map.Add('"'+$Source+'" "'+$Name+'"')
    $expected.Add($Name.Replace('\','/'),(Get-FileHash -LiteralPath $Source).Hash)
}
Add-PackageEntry "$dir\AppxManifest.xml" 'AppxManifest.xml'
foreach ($name in 'Logo44.png','StoreLogo.png','Logo150.png') { Add-PackageEntry "$assets\$name" "Assets\$name" }
foreach ($file in Get-ChildItem -LiteralPath $payload -Recurse -File) {
    Add-PackageEntry $file.FullName ('App\'+[IO.Path]::GetRelativePath($payload,$file.FullName))
}
# WinRT needs package-root metadata as well as the private copy beside the executable.
$metadata='Microsoft.Management.Deployment.winmd'
Add-PackageEntry "$payload\$metadata" $metadata
[IO.File]::WriteAllLines("$dir\layout.txt",$map,[Text.Encoding]::UTF8)
$output=& $make pack /f "$dir\layout.txt" /p "$dir\checking.msix" /no 2>&1
if ($LASTEXITCODE) { $output | Select-Object -Last 8; throw 'MSIX packaging failed.' }

$zip=[IO.Compression.ZipFile]::OpenRead("$dir\checking.msix")
try {
    $seen=@{}
    foreach ($entry in $zip.Entries) {
        $name=$entry.FullName.Replace('\','/')
        $seen.Add($name,$true)
        if ($name -cin 'AppxBlockMap.xml','[Content_Types].xml') { continue }
        if (!$expected.ContainsKey($name)) { throw 'Unexpected package entry.' }
        $stream=$entry.Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -cne $expected[$name]) { throw "Changed package entry $name" }
        } finally { $stream.Dispose() }
        $expected.Remove($name)
    }
    if ($expected.Count -or !$seen.ContainsKey('AppxBlockMap.xml') -or !$seen.ContainsKey('[Content_Types].xml')) {
        throw 'Incomplete package.'
    }
    $caps=$manifest.Capabilities.ChildNodes
    $app=$manifest.Applications.Application
    if ($caps.Count -ne 1 -or $caps[0].GetAttribute('Name') -cne 'runFullTrust' -or
        $app.GetAttribute('uap10:TrustLevel') -cne 'mediumIL' -or $app.Executable -cne 'App\Upracadabra.exe' -or
        $manifest.Identity.ProcessorArchitecture -cne 'x64') { throw 'Unexpected package activation policy.' }
} finally { $zip.Dispose() }
[IO.File]::Move("$dir\checking.msix",$msix)
Get-FileHash -LiteralPath $msix
