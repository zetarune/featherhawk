param([string]$OutFile = (Join-Path $PSScriptRoot 'release/FeatherHawk.exe'))

$ErrorActionPreference = 'Stop'
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
New-Item -ItemType Directory -Force (Split-Path -Parent $output) | Out-Null

$compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    throw 'The Windows .NET Framework 4.x C# compiler (csc.exe) was not found.'
}

$srcDir = Join-Path $PSScriptRoot 'src'
$meltyFiles = Get-ChildItem -LiteralPath (Join-Path $srcDir 'MeltySynth') -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
$sourceFiles = @(
    (Join-Path $srcDir 'FeatherHawk.cs'),
    (Join-Path $srcDir 'NativeFlight.cs'),
    (Join-Path $srcDir 'D3d11Presenter.cs'),
    (Join-Path $srcDir 'CockpitEffects.cs'),
    (Join-Path $srcDir 'ModernAudioEngine.cs'),
    (Join-Path $srcDir 'CdImage.cs'),
    (Join-Path $srcDir 'CdMission.cs'),
    (Join-Path $srcDir 'CdAssetResolver.cs'),
    (Join-Path $srcDir 'NativeCatalog.cs'),
    (Join-Path $srcDir 'FeatherHawkSetup.cs'),
    (Join-Path $srcDir 'BonusGallery.cs'),
    (Join-Path $srcDir 'FeatherHawkMenu.cs')
) + $meltyFiles

& $compiler /nologo /target:winexe /optimize+ "/out:$output" /reference:System.Drawing.dll,System.Windows.Forms.dll,System.Web.Extensions.dll $sourceFiles
if ($LASTEXITCODE -ne 0) { throw 'FeatherHawk compilation failed.' }

Get-Item -LiteralPath $output
