# Installs Henkan.msix for the user who runs it. Started by Henkan.iss as that user.
#
# Add-AppxPackage treats a package of the version already installed as already
# installed: it reports success and leaves the old files in place. A repair, or a
# rebuilt package that kept its version, would then change nothing. So the same
# version is removed first; settings and menu entries live in %LocalAppData%\Henkan,
# outside the package, and stay.
param(
    [Parameter(Mandatory)] [string]$Package,
    [Parameter(Mandatory)] [string]$Dependencies,
    [Parameter(Mandatory)] [string]$Log
)

$ErrorActionPreference = 'Stop'

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($Package)
    try {
        $reader = New-Object System.IO.StreamReader($zip.GetEntry('AppxManifest.xml').Open())
        $identity = ([xml]$reader.ReadToEnd()).Package.Identity
        $reader.Dispose()
    }
    finally {
        $zip.Dispose()
    }

    $installed = Get-AppxPackage -Name $identity.Name
    if ($installed -and [version]$installed.Version -eq [version]$identity.Version) {
        Remove-AppxPackage -Package $installed.PackageFullName
    }

    $deps = @(Get-ChildItem $Dependencies -Filter *.msix | ForEach-Object FullName)
    Add-AppxPackage -Path $Package -DependencyPath $deps -ForceApplicationShutdown -ForceUpdateFromAnyVersion

    $now = Get-AppxPackage -Name $identity.Name
    if (-not $now -or [version]$now.Version -ne [version]$identity.Version) {
        throw "After installing, Windows reports version $($now.Version) instead of $($identity.Version)."
    }
}
catch {
    $_ | Out-File $Log
    exit 1
}
