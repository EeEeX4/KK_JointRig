$ErrorActionPreference = 'Stop'
$M = 'E:\Koikatu-Game\CharaStudio_Data\Managed'
$B = 'E:\Koikatu-Game\BepInEx\core'
$compiler = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = @("$M\mscorlib.dll","$M\System.dll","$M\UnityEngine.dll","$M\UnityEngine.UI.dll","$M\Assembly-CSharp.dll","$B\BepInEx.dll","$B\0Harmony.dll")
$files = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Recurse -File -Filter '*.cs' | Sort-Object FullName | ForEach-Object { $_.FullName })
$out = Join-Path $PSScriptRoot 'bin\KK_JointRig.dll'
[IO.Directory]::CreateDirectory((Split-Path -Parent $out)) | Out-Null
$argRefs = @($refs | ForEach-Object { "-reference:$_" })
& $compiler -nologo -noconfig -target:library -langversion:4 -nostdlib+ -warnaserror+ -optimize+ -codepage:65001 "-out:$out" @argRefs @files
if($LASTEXITCODE -ne 0){throw "compiler failed $LASTEXITCODE"}
Get-FileHash -LiteralPath $out -Algorithm SHA256 | Format-List
