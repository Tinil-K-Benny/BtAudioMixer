[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$pkgName = "BtAudioMixer.SparsePackage"
$pkg = Get-AppxPackage -Name $pkgName -ErrorAction SilentlyContinue

if ($pkg) {
    Write-Host "Removing $($pkg.PackageFullName)..." -ForegroundColor Cyan
    Remove-AppxPackage $pkg.PackageFullName
    Write-Host "Package removed." -ForegroundColor Green
} else {
    Write-Host "Package '$pkgName' is not currently registered." -ForegroundColor Yellow
}

# Setup puts the certificate in the MACHINE stores (older versions also in Root, with the private key in My),
# so clean those. Needs admin; the installer runs this elevated.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "Run as Administrator to also remove the BtAudioMixer certificate." -ForegroundColor Yellow
    return
}

$certSubject = "CN=BtAudioMixer"
foreach ($c in @(Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.Subject -eq $certSubject })) {
    Remove-Item -Path "Cert:\LocalMachine\My\$($c.Thumbprint)" -DeleteKey
}
foreach ($store in @("TrustedPeople", "Root")) {
    $s = [System.Security.Cryptography.X509Certificates.X509Store]::new(
             $store, [System.Security.Cryptography.X509Certificates.StoreLocation]::LocalMachine)
    $s.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
    foreach ($c in @($s.Certificates | Where-Object { $_.Subject -eq $certSubject })) {
        $s.Remove($c)
        Write-Host "Removed cert from LocalMachine\$store ($($c.Thumbprint))" -ForegroundColor Gray
    }
    $s.Close()
}
