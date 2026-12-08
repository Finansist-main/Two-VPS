# Сборка установщика: служба и окно публикуются в одну папку (со своим .NET, ставить его отдельно не нужно), рядом sing-box.exe, затем MSI.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$pub = Join-Path $PSScriptRoot 'publish'
if (Test-Path $pub) { Remove-Item $pub -Recurse -Force }
foreach ($p in '..\src\TwoVps.Service\TwoVps.Service.csproj', '..\src\TwoVps.App\TwoVps.App.csproj') {
    dotnet publish $p -c Release -r win-x64 --self-contained -o $pub -v q --nologo
    if ($LASTEXITCODE) { throw "Публикация $p не удалась" }
}
$sb = if ($env:TWOVPS_SINGBOX) { $env:TWOVPS_SINGBOX } else { '..\tools\sing-box\sing-box.exe' }
if (-not (Test-Path $sb)) { throw "Нет sing-box.exe ($sb)" }
Copy-Item $sb $pub
Get-ChildItem $pub -Filter *.pdb | Remove-Item
dotnet build TwoVps.Installer.wixproj -c Release -v q --nologo
if ($LASTEXITCODE) { throw 'Сборка MSI не удалась' }
Get-ChildItem bin\Release\*.msi | ForEach-Object { "{0}  {1:N1} МБ" -f $_.FullName, ($_.Length / 1MB) }
