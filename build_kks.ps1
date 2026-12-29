param([string]$GameRoot = 'E:\KKS')
$ErrorActionPreference = 'Stop'

$M = Join-Path $GameRoot 'CharaStudio_Data\Managed'
$B = Join-Path $GameRoot 'BepInEx\core'
$sdkDir = Get-ChildItem -LiteralPath 'C:\Program Files\dotnet\sdk' -Directory | Sort-Object Name -Descending | Select-Object -First 1
if ($null -eq $sdkDir) { throw 'No .NET SDK found under C:\Program Files\dotnet\sdk' }
$csc = Join-Path $sdkDir.FullName 'Roslyn\bincore\csc.dll'
if (!(Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Missing Roslyn compiler: $csc" }

$refs = @(
    "$M\mscorlib.dll",
    "$M\System.dll",
    "$M\System.Core.dll",
    "$M\netstandard.dll",
    "$M\UnityEngine.dll",
    "$M\UnityEngine.CoreModule.dll",
    "$M\UnityEngine.IMGUIModule.dll",
    "$M\UnityEngine.InputLegacyModule.dll",
    "$M\UnityEngine.PhysicsModule.dll",
    "$M\UnityEngine.TextRenderingModule.dll",
    "$M\UnityEngine.UI.dll",
    "$M\UnityEngine.UIModule.dll",
    "$M\Assembly-CSharp.dll",
    "$B\BepInEx.dll",
    "$B\0Harmony.dll"
)
foreach ($r in $refs) {
    if (!(Test-Path -LiteralPath $r -PathType Leaf)) { throw "Missing KKS reference: $r" }
}

$files = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -File -Filter '*.cs' | Sort-Object FullName | ForEach-Object { $_.FullName })
$out = Join-Path $PSScriptRoot 'bin\KKS_JointRig.dll'
[IO.Directory]::CreateDirectory((Split-Path -Parent $out)) | Out-Null
$argRefs = @($refs | ForEach-Object { "-reference:$_" })
& dotnet $csc -nologo -noconfig -target:library -langversion:4 -nostdlib+ -warnaserror+ -optimize+ -deterministic+ -define:KKS "-out:$out" @argRefs @files
if ($LASTEXITCODE -ne 0) { throw "KKS compiler failed $LASTEXITCODE" }
Get-FileHash -LiteralPath $out -Algorithm SHA256 | Format-List
