# Собирает машину tvl-win (Windows 11 Enterprise, ознакомительная) в Hyper-V и ставит систему без вопросов.
# Пароль учётной записи lab стенда лежит в C:\TwoVpsLab\secrets.json (вне репозитория).
# Итог: машина выключена, есть снимок «clean» (чистая система с адресом 10.88.0.2).
$ErrorActionPreference = "Stop"
$B = "C:\TwoVpsLab"; $name = "tvl-win"

$sec = "$B\secrets.json"
if (-not (Test-Path $sec)) {
    $pw = "Tvl-" + (-join ((48..57) + (65..90) + (97..122) | Get-Random -Count 16 | ForEach-Object { [char]$_ }))
    @{ winUser = "lab"; winPassword = $pw } | ConvertTo-Json | Set-Content -Encoding ascii $sec
}
$pw = (Get-Content $sec | ConvertFrom-Json).winPassword

# Установочный диск: файл ответов в корне, загрузка без «Press any key», install.wim больше 4 ГБ делится на части.
if (-not (Test-Path "$B\build\win-auto.iso")) {
    (Get-Content "$PSScriptRoot\windows\autounattend.xml" -Raw -Encoding UTF8).Replace("__PASSWORD__", $pw) | Set-Content -Encoding utf8 "$B\build\autounattend.xml"
    # Многострочную команду PowerShell 5.1 передаёт в WSL с искажениями, поэтому скрипт идёт файлом.
    $sh = [IO.File]::ReadAllText("$PSScriptRoot\windows\make-iso.sh").Replace("`r", "")
    [IO.File]::WriteAllText("$B\build\make-iso.sh", $sh)
    wsl.exe -d Ubuntu-24.04 -u root -- bash /mnt/c/TwoVpsLab/build/make-iso.sh
    if ($LASTEXITCODE) { throw "Сборка установочного диска не удалась" }
}

if (Get-VM $name -ErrorAction SilentlyContinue) { Stop-VM $name -TurnOff -Force -ErrorAction SilentlyContinue; Remove-VM $name -Force }
Remove-Item "$B\vm\$name.vhdx" -Force -ErrorAction SilentlyContinue
New-VM -Name $name -Generation 2 -MemoryStartupBytes 4GB -NewVHDPath "$B\vm\$name.vhdx" -NewVHDSizeBytes 64GB -SwitchName TwoVpsLab -Path "$B\vm" | Out-Null
Set-VM $name -ProcessorCount 4 -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Standard -AutomaticStartAction Nothing -AutomaticStopAction TurnOff
Enable-VMIntegrationService -VMName $name -Name "Guest Service Interface"
$dvd = Add-VMDvdDrive -VMName $name -Path "$B\build\win-auto.iso" -Passthru
Set-VMFirmware $name -FirstBootDevice $dvd
Start-VM $name

# Ждём, пока PowerShell Direct пустит под учётной записью lab: значит, установка и первый вход прошли.
$cred = New-Object PSCredential("lab", (ConvertTo-SecureString $pw -AsPlainText -Force))
$t = (Get-Date).AddMinutes(60)
while ($true) {
    try { $s = New-PSSession -VMName $name -Credential $cred -ErrorAction Stop; break }
    catch { if ((Get-Date) -gt $t) { throw "Windows не установилась за 60 минут" }; Start-Sleep 20 }
}
Invoke-Command -Session $s -ScriptBlock {
    $a = Get-NetAdapter | Where-Object Status -eq Up | Select-Object -First 1
    New-NetIPAddress -InterfaceIndex $a.ifIndex -IPAddress 10.88.0.2 -PrefixLength 24 -DefaultGateway 10.88.0.1 | Out-Null
    Set-DnsClientServerAddress -InterfaceIndex $a.ifIndex -ServerAddresses 203.0.113.53
    Set-NetConnectionProfile -InterfaceIndex $a.ifIndex -NetworkCategory Private -ErrorAction SilentlyContinue
    powercfg /change standby-timeout-ac 0
    "{0} {1}" -f (Get-CimInstance Win32_OperatingSystem).Caption, (Get-CimInstance Win32_OperatingSystem).BuildNumber
}
Remove-PSSession $s
Stop-VM $name -Force
Set-VMFirmware $name -FirstBootDevice (Get-VMHardDiskDrive -VMName $name)
Get-VMDvdDrive -VMName $name | Remove-VMDvdDrive
Checkpoint-VM $name -SnapshotName clean
"Готово: снимок clean"
