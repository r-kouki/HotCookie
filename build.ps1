# Builds dist\HotCookie (portable app), its zip, and the installer.
# Uses the C# compiler that ships with Windows; the only download is the sensor library, checked by hash.
param([string]$Version = '1.0.0')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$dist = "$root\dist"; $app = "$dist\HotCookie"; $cache = "$root\.cache"

# Sensor library
$lhmVersion = '0.9.6'
$lhmHash = '086D9F1B5A99E643EDC2CFAAAC16051685B551E4C5AC0B32A57C58C0E529C001'
$zip = "$cache\lhm.zip"
New-Item -ItemType Directory -Force $cache | Out-Null
if (-not (Test-Path $zip)) {
    [Net.ServicePointManager]::SecurityProtocol = 'Tls12'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/download/v$lhmVersion/LibreHardwareMonitor.zip" -OutFile $zip -UseBasicParsing
}
if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $lhmHash) { throw "Unexpected hash for $zip" }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force "$app\lib" | Out-Null
Expand-Archive $zip "$cache\lhm" -Force
$dlls = 'LibreHardwareMonitorLib', 'HidSharp', 'RAMSPDToolkit-NDD', 'DiskInfoToolkit', 'BlackSharp.Core',
        'System.Memory', 'System.Buffers', 'System.Numerics.Vectors', 'System.Runtime.CompilerServices.Unsafe',
        'System.Threading.AccessControl', 'System.Security.AccessControl', 'System.Security.Principal.Windows'
foreach ($d in $dlls) { Copy-Item "$cache\lhm\$d.dll" "$app\lib" }
Copy-Item "$root\LICENSE", "$root\THIRD-PARTY-NOTICES.md" $app

# App and installer
$info = "$cache\Version.cs"
"[assembly: System.Reflection.AssemblyVersion(""$Version.0"")]" | Set-Content $info
$refs = '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll', '/r:Microsoft.CSharp.dll',
        '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll'
$common = '/nologo', '/optimize+', '/warn:4', '/target:winexe', '/platform:x64', "/win32icon:$root\installer\cookie.ico"
& $csc $common $refs "/resource:$root\installer\cookie.ico,cookie.ico" "/out:$app\HotCookie.exe" "$root\src\*.cs" $info
if ($LASTEXITCODE) { throw 'App build failed' }
Compress-Archive "$app\*" "$dist\payload.zip"
& $csc $common $refs "/win32manifest:$root\installer\setup.manifest" "/resource:$dist\payload.zip,payload.zip" "/out:$dist\HotCookie-Setup.exe" "$root\installer\Setup.cs" $info
if ($LASTEXITCODE) { throw 'Installer build failed' }
Move-Item "$dist\payload.zip" "$dist\HotCookie-portable.zip"
Get-ChildItem $dist -File | Get-FileHash | ForEach-Object { "$($_.Hash.ToLower())  $(Split-Path $_.Path -Leaf)" }
