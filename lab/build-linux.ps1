# Собирает Linux-машину стенда в Hyper-V (Ubuntu 24.04). Повторный запуск пересоздаёт её.
#   build-linux.ps1            tvl-net, «интернет» стенда; после сборки выключить и сделать снимок base
#   build-linux.ps1 tvl-vps1   VPS1 (198.51.100.1), чистый сервер со входом root по паролю; снимок base делается сам
#   build-linux.ps1 tvl-vps2   VPS2 (198.51.100.2)
# Нужны: C:\TwoVpsLab\iso\ubuntu-24.04.img, WSL Ubuntu-24.04 с qemu-utils и genisoimage, в /opt/twovps-lab sing-box
# и архив sing-box-1.14.7-linux-amd64.tar.gz. Пароль root серверов: vpsPassword в C:\TwoVpsLab\secrets.json (создаётся сам).
param([ValidateSet("tvl-net", "tvl-vps1", "tvl-vps2")][string]$Name = "tvl-net")
$ErrorActionPreference = "Stop"
$B = "C:\TwoVpsLab"; $name = $Name; $vps = $name -ne "tvl-net"
$src = if ($vps) { "$PSScriptRoot\linux-vps" } else { "$PSScriptRoot\linux" }
$seed = if ($vps) { "$name-seed.iso" } else { "seed.iso" }
New-Item -ItemType Directory -Force "$B\build", "$B\vm" | Out-Null
if (Get-VM $name -ErrorAction SilentlyContinue) { Stop-VM $name -TurnOff -Force -ErrorAction SilentlyContinue; Remove-VM $name -Force }
Remove-Item "$B\vm\$name.vhdx", "$B\build\$seed" -Force -ErrorAction SilentlyContinue
Remove-Item "$B\build\seed" -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force "$B\build\seed\lab" | Out-Null
Copy-Item "$src\user-data", "$src\meta-data", "$src\network-config" "$B\build\seed\"
if ($vps) {
    $sec = Get-Content "$B\secrets.json" | ConvertFrom-Json
    if (-not $sec.vpsPassword) {
        $pw = [Convert]::ToBase64String([byte[]](1..18 | ForEach-Object { Get-Random -Maximum 256 })) -replace '[+/=]', 'x'
        $sec | Add-Member vpsPassword $pw -Force
        $sec | ConvertTo-Json | Set-Content "$B\secrets.json" -Encoding UTF8
    }
    $addr = @{ "tvl-vps1" = "198.51.100.1"; "tvl-vps2" = "198.51.100.2" }[$name]
    foreach ($f in "user-data", "meta-data", "network-config") {
        $t = (Get-Content "$B\build\seed\$f" -Raw -Encoding UTF8) -replace "__NAME__", $name -replace "__PASSWORD__", $sec.vpsPassword -replace "__ADDRESS__", $addr
        [IO.File]::WriteAllText("$B\build\seed\$f", $t)
    }
    Copy-Item "$PSScriptRoot\linux\lab\agent.sh", "$PSScriptRoot\linux\lab\lab-agent.service" "$B\build\seed\lab\"
    $sbFile = "sing-box-1.14.7-linux-amd64.tar.gz"
} else {
    Copy-Item "$src\lab\*" "$B\build\seed\lab\"
    $sbFile = "sing-box"
}

# Диск первичной настройки (метка cidata) и диск системы в формате Hyper-V.
wsl.exe -d Ubuntu-24.04 -u root -- bash -c "set -e; cd /mnt/c/TwoVpsLab/build; sed -i 's/\r`$//' seed/user-data seed/meta-data seed/network-config seed/lab/*; cp /opt/twovps-lab/$sbFile seed/lab/; genisoimage -quiet -output $seed -volid cidata -joliet -rock seed; qemu-img convert -O vhdx -o subformat=dynamic /mnt/c/TwoVpsLab/iso/ubuntu-24.04.img /mnt/c/TwoVpsLab/vm/$name.vhdx"
if ($LASTEXITCODE) { throw "Сборка дисков в WSL не удалась" }
Resize-VHD "$B\vm\$name.vhdx" -SizeBytes 10GB

$mem = if ($vps) { 512MB } else { 1GB }
New-VM -Name $name -Generation 1 -MemoryStartupBytes $mem -VHDPath "$B\vm\$name.vhdx" -SwitchName TwoVpsLab -Path "$B\vm" | Out-Null
Set-VM $name -ProcessorCount 2 -StaticMemory -AutomaticCheckpointsEnabled $false -CheckpointType Standard -AutomaticStartAction Nothing -AutomaticStopAction TurnOff
Set-VMDvdDrive -VMName $name -ControllerNumber 1 -ControllerLocation 0 -Path "$B\build\$seed"
Set-VMComPort -VMName $name -Number 1 -Path "\\.\pipe\$name"
Start-VM $name

. "$PSScriptRoot\lx.ps1"
Connect-Lx 600 $name
$check = if ($vps) { "systemctl is-active ssh; ls /opt/lab/*.tar.gz; grep SINGBOX /etc/environment; free -m | head -2" } else { "which tcpdump nft python3; /opt/lab/sing-box version | head -1" }
# Конец первичной настройки cloud-init печатает в тот же порт: ответ на ожидание может прийти испорченным, это не ошибка.
try { $null = Invoke-Lx "cloud-init status --wait >/dev/null" 600 } catch { if ("$_" -notmatch "повреждён") { throw } }
Write-Output (Invoke-Lx "cloud-init status; ip -br a; $check" 60)
if ($vps) {
    $null = Invoke-Lx "sync"
    Disconnect-Lx
    Stop-VM $name -Force
    Checkpoint-VM $name -SnapshotName base
    "Снимок base машины $name готов"
} else { Disconnect-Lx }
