# Builds OtomoEQ-Setup.exe. Needs the .NET 10 SDK and Inno Setup 6. The first run downloads the two bundled programs.
param([string]$Artifacts = (Join-Path $env:TEMP 'otomoeq-build'), [switch]$Test)
$ErrorActionPreference = 'Stop'
$expected = @{
    'EqualizerAPO-x64-1.4.2.exe' = '7403BE7427BBE1936A40DDED082829B6E217FC4F5990FEE5CBA501F0AE055AFA'
    'rnnoise_mono.dll'           = '02A4717D1D1B5140A7B1ED4D64D2FBED4AF8838249F6777DB5DF183511928CB6'
}
$redist = "$PSScriptRoot\redist"
New-Item -ItemType Directory -Force $redist | Out-Null
function Get-Download($url, $file) {
    curl.exe -sSfL -o $file $url
    if ($LASTEXITCODE) { throw "Couldn't download $url" }
}
if (-not (Test-Path "$redist\EqualizerAPO-x64-1.4.2.exe")) {
    Get-Download 'https://sourceforge.net/projects/equalizerapo/files/1.4.2/EqualizerAPO-x64-1.4.2.exe/download' "$redist\EqualizerAPO-x64-1.4.2.exe"
}
if (-not (Test-Path "$redist\rnnoise_mono.dll")) {
    $zip = "$redist\win-rnnoise.zip"
    Get-Download 'https://github.com/werman/noise-suppression-for-voice/releases/download/v1.22/win-rnnoise.zip' $zip
    Expand-Archive $zip "$redist\unpacked" -Force
    Move-Item "$redist\unpacked\win-rnnoise\vst\rnnoise_mono.dll" $redist
    Remove-Item "$redist\unpacked", $zip -Recurse
}
foreach ($name in $expected.Keys) {
    if ((Get-FileHash "$PSScriptRoot\redist\$name" -Algorithm SHA256).Hash -ne $expected[$name]) { throw "$name isn't the expected file." }
}
$app = "$PSScriptRoot\app"
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$PSScriptRoot\..\src\OtomoEQ" -c Release -r win-x64 --self-contained -o $app --artifacts-path $Artifacts -p:DebugType=none -v quiet --nologo
if ($LASTEXITCODE) { throw 'Build failed.' }
$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is not installed.' }
& $iscc /Qp "$PSScriptRoot\OtomoEQ.iss"
if ($LASTEXITCODE) { throw 'Installer failed.' }
if ($Test) {
    & $iscc /Qp /DTest "$PSScriptRoot\OtomoEQ.iss"
    if ($LASTEXITCODE) { throw 'Test installer failed.' }
}
Remove-Item $app -Recurse -Force
Get-Item "$PSScriptRoot\..\OtomoEQ-Setup.exe" | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
