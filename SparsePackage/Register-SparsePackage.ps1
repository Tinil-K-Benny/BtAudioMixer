[CmdletBinding()]
param(
    [string]$ExeDir,
    [string]$MakeAppxPath,
    [string]$SignToolPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "`nThis script needs Administrator privileges to install the self-signed certificate." -ForegroundColor Yellow
    Write-Host "Please approve the UAC prompt..." -ForegroundColor Yellow
    Start-Process powershell -ArgumentList "-ExecutionPolicy Bypass -File `"$PSCommandPath`" -ExeDir `"$ExeDir`" -MakeAppxPath `"$MakeAppxPath`" -SignToolPath `"$SignToolPath`"" -Verb RunAs
    exit
}

$scriptDir  = $PSScriptRoot
$projectDir = Split-Path $scriptDir -Parent

if (-not $ExeDir) {
    $ExeDir = Join-Path $projectDir "bin\Debug\net10.0-windows10.0.19041.0"
}

$ExeDir = [IO.Path]::GetFullPath($ExeDir)

if (-not (Test-Path (Join-Path $ExeDir "BtAudioMixer.exe"))) {
    Write-Error ("BtAudioMixer.exe not found in '$ExeDir'.`n" +
                 "Build the project first (Ctrl+Shift+B in Visual Studio), then re-run this script.")
}

$manifestSrc = Join-Path $scriptDir "AppxManifest.xml"
$workDir     = Join-Path $scriptDir "_build"
$msixPath    = Join-Path $workDir   "BtAudioMixer.msix"
$pfxPath     = Join-Path $workDir   "BtAudioMixer.pfx"

if (Test-Path $workDir) { Remove-Item $workDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

$manifestDst = Join-Path $workDir "AppxManifest.xml"
Copy-Item $manifestSrc $manifestDst -Force

$assetsWork = Join-Path $workDir "Assets"
New-Item -ItemType Directory -Force -Path $assetsWork | Out-Null
$assetsSrc = Join-Path $scriptDir "Assets"
if (Test-Path $assetsSrc) {
    Copy-Item (Join-Path $assetsSrc "*") $assetsWork -Force
}

function Find-SdkTool([string]$ToolName) {
    $sdkBase = "C:\Program Files (x86)\Windows Kits\10\bin"
    $versions = Get-ChildItem $sdkBase -Directory |
                Where-Object { $_.Name -match '^\d+\.\d+\.\d+\.\d+$' } |
                Sort-Object { [Version]$_.Name } -Descending
    foreach ($ver in $versions) {
        $path = Join-Path $ver.FullName "x64\$ToolName"
        if (Test-Path $path) { return $path }
    }
    throw "Could not find '$ToolName' in Windows SDK under '$sdkBase'. " +
          "Install the Windows 10 SDK via Visual Studio Installer."
}

$makeAppx = if ($MakeAppxPath -and (Test-Path $MakeAppxPath)) { $MakeAppxPath } else { Find-SdkTool "makeappx.exe" }
$signTool = if ($SignToolPath -and (Test-Path $SignToolPath)) { $SignToolPath } else { Find-SdkTool "signtool.exe" }

Write-Host "Using SDK tools from: $(Split-Path $makeAppx -Parent)" -ForegroundColor Cyan

# Signing certificate: fresh and single-use on every run.
#  - Only its PUBLIC half stays on the PC, in LocalMachine\TrustedPeople: trusted for app packages only,
#    never in Root (which would make Windows trust it for everything).
#  - The private key and the .pfx are deleted right after signing, so nothing can sign with it later.
$certSubject = "CN=BtAudioMixer"

function Remove-BtAudioMixerCerts {
    # Delete private keys first (older versions of this script left them in LocalMachine\My).
    foreach ($c in @(Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $certSubject })) {
        Remove-Item -Path "Cert:\LocalMachine\My\$($c.Thumbprint)" -DeleteKey
    }
    foreach ($store in @("Root", "TrustedPeople", "My")) {
        $s = [System.Security.Cryptography.X509Certificates.X509Store]::new(
                 $store, [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
        $s.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        foreach ($c in @($s.Certificates | Where-Object { $_.Subject -eq $certSubject })) {
            $s.Remove($c)
            Write-Host "Removed old cert from LocalMachine\$store ($($c.Thumbprint))" -ForegroundColor Gray
        }
        $s.Close()
    }
}

Remove-BtAudioMixerCerts

Write-Host "Creating single-use signing certificate..." -ForegroundColor Yellow
$cert = New-SelfSignedCertificate `
    -Subject        $certSubject `
    -CertStoreLocation "Cert:\LocalMachine\My" `
    -Type           CodeSigningCert `
    -KeyUsage       DigitalSignature `
    -HashAlgorithm  SHA256 `
    -NotAfter       (Get-Date).AddYears(5)

$certPwd = [securestring]::new()
Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password $certPwd | Out-Null

$publicOnly = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($cert.RawData)
$s = [System.Security.Cryptography.X509Certificates.X509Store]::new(
         "TrustedPeople", [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
$s.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
$s.Add($publicOnly)
$s.Close()
Write-Host "Trusted public cert in LocalMachine\TrustedPeople (packages only)" -ForegroundColor Gray

# resources.pri lets Windows pick the sized/unplated taskbar + Start icons (Square44x44Logo.targetsize-*).
# Optional: without makepri the package still works, just with the plain 44x44 logo on a coloured plate.
try {
    # The installer bundles makepri.exe next to makeappx.exe; developers fall back to the Windows SDK.
    $makePri = Join-Path (Split-Path $makeAppx -Parent) "makepri.exe"
    if (-not (Test-Path $makePri)) { $makePri = Find-SdkTool "makepri.exe" }
    $priConfig = Join-Path $env:TEMP "BtAudioMixer-priconfig.xml"
    & $makePri createconfig /cf $priConfig /dq en-US /o 2>&1 | Out-Null
    & $makePri new /pr $workDir /cf $priConfig /mn $manifestDst /of (Join-Path $workDir "resources.pri") /o 2>&1 | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "MakePri failed (exit $LASTEXITCODE)." }
} catch {
    Write-Host "Skipping resources.pri: $($_.Exception.Message)" -ForegroundColor Yellow
}

$pfxTemp = $pfxPath
try {
    Write-Host "`nPacking manifest into .msix..." -ForegroundColor Cyan
    if (Test-Path $msixPath) { Remove-Item $msixPath -Force }

    # The .pfx sits in $workDir, so keep it out of the package.
    $pfxTemp = Join-Path $env:TEMP "BtAudioMixer-$([guid]::NewGuid()).pfx"
    Move-Item $pfxPath $pfxTemp -Force

    & $makeAppx pack /d $workDir /p $msixPath /nv 2>&1 | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "MakeAppx failed (exit $LASTEXITCODE)." }

    Write-Host "Signing .msix..." -ForegroundColor Cyan
    & $signTool sign /fd SHA256 /a /f $pfxTemp $msixPath 2>&1 | Write-Host
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed (exit $LASTEXITCODE)." }
}
finally {
    # Destroy the signing key whether or not signing worked.
    Remove-Item $pfxPath, $pfxTemp -Force -ErrorAction SilentlyContinue
    Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue
    Write-Host "Signing key deleted." -ForegroundColor Gray
}

$pkgName = "BtAudioMixer.SparsePackage"
$existing = Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue
if ($existing) {
    Write-Host "Removing previous registration ($($existing.PackageFullName))..." -ForegroundColor Yellow
    Remove-AppxPackage $existing.PackageFullName
}

Write-Host "Registering sparse package..." -ForegroundColor Cyan
Write-Host "  Manifest : $manifestSrc"
Write-Host "  Exe dir  : $ExeDir"

$exeAssetsDir = Join-Path $ExeDir "Assets"
if (-not (Test-Path $exeAssetsDir)) {
    New-Item -ItemType Directory -Force -Path $exeAssetsDir | Out-Null
}
Copy-Item (Join-Path $scriptDir "Assets\*") $exeAssetsDir -Force

Add-AppxPackage `
    -Path             $msixPath `
    -ExternalLocation $ExeDir

$registered = Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue
if ($registered) {
    Write-Host "`n✓ Sparse package registered successfully!" -ForegroundColor Green
    Write-Host "  PackageFullName : $($registered.PackageFullName)" -ForegroundColor Green
    Write-Host "  ExternalLocation: $ExeDir" -ForegroundColor Green
    Write-Host "`nYou can now launch BtAudioMixer.exe normally and click Connect — AudioPlaybackConnection will work." -ForegroundColor Cyan
} else {
    Write-Error "Registration appeared to complete but the package is not visible via Get-AppxPackage. Check the Windows Event Log (Application) for DISM/AppX errors."
}
