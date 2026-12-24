# Packs and signs the ARM Release .appx from the .NET Native ilc output.
# Build first: msbuild PocketTavern.UWP.sln /restore /p:Configuration=Release /p:Platform=ARM
# (the build stops at the logo size check after ilc has finished; that is expected).
$projectDir = Join-Path $PSScriptRoot 'PocketTavern.UWP'
$ilcDir   = "$projectDir\bin\ARM\Release\ilc"
$winkits  = 'C:\Program Files (x86)\Windows Kits\10'
$makeappx = "$winkits\bin\10.0.16299.0\x64\makeappx.exe"
$signtool = "$winkits\bin\10.0.16299.0\x64\signtool.exe"
$pfxPath  = "$projectDir\PocketTavern_TemporaryKey.pfx"
$appxOut  = Join-Path $PSScriptRoot 'PocketTavern_ARM.appx'
$layout   = Join-Path $PSScriptRoot 'AppXLayoutARM'

if (-not (Test-Path "$ilcDir\PocketTavern.UWP.dll")) { Write-Error "No ilc output at $ilcDir. Build Release|ARM first."; exit 1 }
if (-not (Test-Path $pfxPath)) {
    # Self-signed sideload certificate. The subject must stay CN=Developer (the manifest's Publisher).
    $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=Developer' -KeyUsage DigitalSignature `
        -FriendlyName 'PocketTavern UWP Dev' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(10) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    Export-PfxCertificate -Cert $cert -FilePath $pfxPath -Password (ConvertTo-SecureString 'DevOnly' -Force -AsPlainText) | Out-Null
}

# Clean and create layout
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }
New-Item $layout                    -ItemType Directory | Out-Null
New-Item "$layout\RuntimeDlls"      -ItemType Directory | Out-Null
New-Item "$layout\Assets"           -ItemType Directory | Out-Null

Write-Host "Building ARM layout from ilc/..."

# Manifest — remove the Debug VCLibs entry (Release VCLibs is already declared separately)
$manifest = Get-Content "$ilcDir\AppxManifest.xml" -Raw
$manifest = $manifest -replace '\s*<PackageDependency Name="Microsoft\.VCLibs\.140\.00\.Debug"[^/]*/>', ''
Set-Content "$layout\AppxManifest.xml" $manifest -Encoding UTF8

# App binaries
Copy-Item "$ilcDir\PocketTavern.UWP.exe"     "$layout\"
Copy-Item "$ilcDir\PocketTavern.UWP.dll"     "$layout\"
Copy-Item "$ilcDir\PocketTavern.UWP.xr.xml"  "$layout\"
Copy-Item "$ilcDir\resources.pri"            "$layout\"
Copy-Item "$ilcDir\clrcompression.dll"       "$layout\"
Copy-Item "$ilcDir\e_sqlite3.dll"            "$layout\"

# Runtime DLLs — keep in RuntimeDlls\ subfolder (NOT flattened to root)
Copy-Item "$ilcDir\RuntimeDlls\System.Private.CoreLib.dll" "$layout\RuntimeDlls\"
Copy-Item "$ilcDir\RuntimeDlls\clrjit.dll"                 "$layout\RuntimeDlls\"
Copy-Item "$ilcDir\RuntimeDlls\uwphost.dll"                "$layout\RuntimeDlls\"

# Assets (recursive — includes Presets, Themes, Extensions etc.)
Copy-Item "$ilcDir\Assets\*" "$layout\Assets\" -Recurse

Write-Host "Packing..."
& $makeappx pack /d $layout /p $appxOut /o
if ($LASTEXITCODE -ne 0) { Write-Error "MakeAppx failed"; exit 1 }

Write-Host "Signing..."
& $signtool sign /fd SHA256 /f $pfxPath /p DevOnly $appxOut
if ($LASTEXITCODE -ne 0) { Write-Error "SignTool failed"; exit 1 }

Write-Host "Done. APPX at: $appxOut"
