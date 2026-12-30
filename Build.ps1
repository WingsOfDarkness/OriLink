[CmdletBinding()]
param(
    [string]$Game = (Join-Path $PSScriptRoot 'OriHallownest-0.9.25/Game'),
    [string]$HKMP,
    [string]$Output = (Join-Path $PSScriptRoot 'out')
)

$ErrorActionPreference = 'Stop'
$managed = Join-Path $Game 'hollow_knight_Data/Managed'
if (-not $HKMP) { $HKMP = Join-Path $managed 'Mods/HKMP' }
$sdk = (& dotnet --version).Trim()
$compiler = Join-Path (Split-Path (Get-Command dotnet).Source) "sdk/$sdk/Roslyn/bincore/csc.dll"
if (-not (Test-Path -LiteralPath $compiler)) { throw 'Install a .NET SDK with Roslyn.' }

$references = @(
    'mscorlib', 'System', 'System.Core', 'netstandard', 'Assembly-CSharp',
    'Assembly-CSharp-firstpass', 'MMHOOK_Assembly-CSharp', 'PlayMaker', 'UnityEngine', 'UnityEngine.CoreModule',
    'UnityEngine.Physics2DModule', 'UnityEngine.IMGUIModule', 'UnityEngine.TextRenderingModule', 'UnityEngine.UI', 'TeamCherry.TK2D',
    'MonoMod.RuntimeDetour', 'MonoMod.Utils', 'Mono.Cecil',
    'Mods/OriInHallownest/OriInHallownest'
) | ForEach-Object { Join-Path $managed "$_.dll" }
$references += Join-Path $HKMP 'HKMP.dll'
$argsForCompiler = foreach ($file in $references) { '/reference:' + (Resolve-Path -LiteralPath $file).Path }
$sources = (Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' -File).FullName
$null = New-Item -ItemType Directory -Path $Output -Force
$dll = Join-Path $Output 'OriLink.dll'
& dotnet $compiler /noconfig /nostdlib+ /nologo /langversion:latest /target:library /deterministic+ /optimize+ /warnaserror+ "/out:$dll" @argsForCompiler @sources
if ($LASTEXITCODE -ne 0) { throw 'OriLink compilation failed.' }
Get-FileHash -LiteralPath $dll | Select-Object Hash, Path
