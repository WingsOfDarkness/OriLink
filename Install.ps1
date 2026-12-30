[CmdletBinding()]
param(
    [ValidateNotNullOrEmpty()][string]$Game,
    [ValidateNotNullOrEmpty()][string]$Cache
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# Windows PowerShell 5.1 can bind parameters before it initializes $PSScriptRoot.
if (-not $PSBoundParameters.ContainsKey('Game')) { $Game = Join-Path $PSScriptRoot 'OriHallownest-0.9.25/Game' }
if (-not $PSBoundParameters.ContainsKey('Cache')) { $Cache = Join-Path $PSScriptRoot '.downloads' }
$Game = [IO.Path]::GetFullPath($Game)
$Cache = [IO.Path]::GetFullPath($Cache)
$bridge = Join-Path $PSScriptRoot 'OriLink.dll'
if (-not (Test-Path -LiteralPath $bridge)) { $bridge = Join-Path $PSScriptRoot 'out/OriLink.dll' }
if (-not (Test-Path -LiteralPath $bridge -PathType Leaf)) { throw 'Build OriLink first or use the release ZIP.' }
if (Get-Process -Name 'hollow_knight','oriwotw' -ErrorAction SilentlyContinue) { throw 'Close Hollow Knight and Ori and the Will of the Wisps before installing.' }

function Assert-File($Path, $Digest) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected file version or checksum: $Path"
    }
}

function Get-Release($Url, $Digest) {
    $null = New-Item -ItemType Directory -Path $Cache -Force
    $path = Join-Path $Cache ([IO.Path]::GetFileName($Url))
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "Downloading $Url"
        $tmp = $path + '.' + [guid]::NewGuid().ToString('N')
        try {
            if ($PSVersionTable.PSVersion.Major -eq 5) {
                [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
            }
            Invoke-WebRequest -Uri $Url -UseBasicParsing -OutFile $tmp
            Assert-File $tmp $Digest
            [IO.File]::Move($tmp, $path)
        } finally {
            if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
        }
    }
    Assert-File $path $Digest
    return $path
}

function Run-Checked($File, $Arguments) {
    $run = Start-Process -FilePath $File -WindowStyle Hidden -ArgumentList $Arguments -PassThru -Wait
    if ($run.ExitCode -ne 0) { throw "Exit $($run.ExitCode) from $File. Check the OriHallownest Logs folder." }
}

if (-not (Test-Path -LiteralPath $Game)) {
    if ($PSBoundParameters.ContainsKey('Game')) { throw 'The supplied Ori game folder does not exist.' }
    if ($PSScriptRoot.Length -gt 70 -or $PSScriptRoot -match '[^ -~]|[%#]|steamapps') {
        throw 'Unzip to a short English path outside steamapps, e.g. E:\OriLink.'
    }
    $release = 'https://github.com/yydk/OriInHallownest/releases/download/v0.9.25'
    $setup = Get-Release "$release/OriInHallownest-0.9.25-Setup-x64.exe" '566745b6c1ba632295883ce486356cfabf2b08ae76c1b08f218d49c55f3c336e'
    $null = Get-Release "$release/moddingapi.v78.windows.zip" '2215288bdff23f2cd5df4df1af81da09238c67bef4318ea61bc132523d19b4f0'
    $null = Get-Release "$release/vgmstream-win64.zip" '692d45070852a35c1fa42726aa3c9de528e44eec925d37d99b1074256b99a229'
    Write-Host 'Preparing an isolated local installation with OriInHallownest Setup...'
    Run-Checked $setup @('--install', ('"' + $PSScriptRoot + '"'))
}

$mods = Join-Path $Game 'hollow_knight_Data/Managed/Mods'
$play = Join-Path $Game 'Play.exe'
if ([IO.File]::ReadAllText((Join-Path $Game 'OriInHallownest.install')) -ne 'OriHallownest/0.9.25/Steam/x64') {
    throw 'Select the standalone OriInHallownest 0.9.25 Game folder.'
}
Assert-File $play 'eb0bd4bd36d31e788150a25e5636fe1cdd9b0982fd1d8ce7c8a15dc21ee57762'
Assert-File (Join-Path $mods 'OriInHallownest/OriInHallownest.dll') '6eb6a2062a0ffcc94440ce8c637a8a5de32fa956d0b9fbdd356646d6c03485a5'
Assert-File (Join-Path $Game 'hollow_knight_Data/Managed/Assembly-CSharp.dll') '635f88f09ea9e9eb509e902d5362ee49bed4b4584191f1adc357f42f2ad402f0'
Run-Checked $play '--check'

$hkmp = Join-Path $mods 'HKMP'
$addon = Join-Path $mods 'OriLink'
$target = Join-Path $addon 'OriLink.dll'
$expected = '50c874aedb7091fc4179a6364fcfab6ae2d6c1430a94b531962488ddda1048bf'
foreach ($item in Get-ChildItem -LiteralPath $mods -File -Recurse -Filter 'HKMP.dll') {
    if ($item.DirectoryName -ne $hkmp) { throw "Another multiplayer mod is installed: $($item.FullName)" }
}
if (Test-Path -LiteralPath $hkmp) {
    Assert-File (Join-Path $hkmp 'HKMP.dll') $expected
    Assert-File (Join-Path $hkmp 'BouncyCastle.Cryptography.dll') '3d7ced058d7264036323f8cfd87d3203761b5fe45dfddf1ebce069c1e36b81b8'
} else {
    $zip = Get-Release 'https://github.com/Connor-Kasper/EasyHKMP/releases/download/v3.0.0-easy22/EasyHKMP-manual.zip' '4475fbdc237ff2f93dca288ceab72edee95335c5b6456552d361e9ec1a70139b'
}

$stage = Join-Path $Game ('.orilink-' + [guid]::NewGuid().ToString('N'))
$installedBase = $false
$null = New-Item -ItemType Directory -Path $stage
try {
    $newDll = Join-Path $stage 'OriLink.dll'
    Copy-Item -LiteralPath $bridge -Destination $newDll
    Assert-File $newDll (Get-FileHash -LiteralPath $bridge).Hash
    if ($zip) {
        Expand-Archive -LiteralPath $zip -DestinationPath $stage
        $base = Join-Path $stage 'Hollow Knight 1.5.12620/Mods/HKMP'
        Assert-File (Join-Path $base 'HKMP.dll') $expected
        Assert-File (Join-Path $base 'BouncyCastle.Cryptography.dll') '3d7ced058d7264036323f8cfd87d3203761b5fe45dfddf1ebce069c1e36b81b8'
        [IO.Directory]::Move($base, $hkmp)
        $installedBase = $true
    }
    $null = New-Item -ItemType Directory -Path $addon -Force
    if (Test-Path -LiteralPath $target) {
        if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $newDll).Hash) {
            $backup = Join-Path $Game ('OriLink-' + [guid]::NewGuid().ToString('N') + '.bak')
            [IO.File]::Replace($newDll, $target, $backup)
            Write-Host "Previous version saved to $backup"
        }
    } else {
        [IO.File]::Move($newDll, $target)
    }
} catch {
    if ($installedBase -and -not (Test-Path -LiteralPath $target)) { [IO.Directory]::Move($hkmp, $base) }
    throw
} finally {
    $resolved = (Resolve-Path -LiteralPath $stage).Path
    if ((Split-Path $resolved) -eq $Game -and (Split-Path $resolved -Leaf) -match '^[.]orilink-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
Write-Host "OriLink ready. Launch $play" -ForegroundColor Green
