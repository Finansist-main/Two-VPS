# Прогон стенда Two-VPS одной командой: сборка установщика, откат машин на чистые снимки, установка программы,
# мастер серверов, сценарии отказов, перезагрузка, удаление, таблица итогов.
# Утечки считает запись трафика на tvl-net: любой пакет от Windows, кроме туннеля к VPS1.
# Запуск: powershell -ExecutionPolicy Bypass -File run.ps1   (ключ -NoBuild: взять уже собранный установщик)
param([switch]$NoBuild)
$ErrorActionPreference = "Stop"
$V = $PSScriptRoot; $B = "C:\TwoVpsLab"; $Src = (Resolve-Path "$V\..").Path
. "$V\lx.ps1"
New-Item -ItemType Directory -Force "$V\results", "$V\bin" | Out-Null
$out = "$V\results\run-$(Get-Date -Format yyyyMMdd-HHmm).txt"
function Say($t) { Add-Content -Path $out -Value $t -Encoding UTF8; Write-Host $t }
$script:fail = 0
function Row($scen, $what, $want, $got) {
    $ok = if ("$want" -eq "$got") { "OK" } else { $script:fail++; "FAIL" }
    if ("$want" -eq "") { $want = "нет связи" }; if ("$got" -eq "") { $got = "нет связи" }
    Say ("{0,-30} {1,-26} {2,-14} {3,-14} {4}" -f $scen, $what, $want, $got, $ok)
}
$t0 = Get-Date

# 0. Сборка: установщик и служебная программа стенда labctl (мастер и команды службе из командной строки).
$env:PATH = "$env:LOCALAPPDATA\Microsoft\dotnet;$env:PATH"; $env:DOTNET_NOLOGO = "1"
if (-not $NoBuild) {
    & "$Src\installer\build.ps1" | Out-Null
    dotnet publish "$Src\tests\TwoVps.LabCtl" -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o "$V\bin\labctl" -v q --nologo | Out-Null
    if ($LASTEXITCODE) { throw "Сборка labctl не удалась" }
    dotnet build-server shutdown | Out-Null  # фоновый компилятор держит память, а она нужна машинам
}
$msi = Get-ChildItem "$Src\installer\bin\Release\TwoVps-*.msi" | Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $msi) { throw "Нет установщика: запустите без -NoBuild" }

# 1. Чистые машины. Памяти нужно около 6 ГБ: Windows 4, «интернет» 1, серверы по 0,5.
$vms = "tvl-win", "tvl-net", "tvl-vps1", "tvl-vps2"  # самая большая первой, пока память свободна
foreach ($n in $vms) { Stop-VM $n -TurnOff -Force -ErrorAction SilentlyContinue }
$free = (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory / 1KB  # счётчики производительности бывают недоступны
if ($free -lt 6300) { throw "Мало свободной памяти: $([int]$free) МБ, нужно около 6300. Закройте лишние программы или WSL." }
Restore-VMSnapshot -VMName tvl-net -Name base -Confirm:$false
Restore-VMSnapshot -VMName tvl-vps1 -Name base -Confirm:$false
Restore-VMSnapshot -VMName tvl-vps2 -Name base -Confirm:$false
Restore-VMSnapshot -VMName tvl-win -Name clean -Confirm:$false
foreach ($n in $vms) { Start-VM $n }

# 2. «Интернет»: свежие файлы стенда.
Connect-Lx 300
foreach ($f in "lab.sh", "site.py", "agent.sh") {
    $b64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes("$V\linux\lab\$f"))
    $null = Invoke-LxRetry "echo $b64 | base64 -d | tr -d '\r' > /opt/lab/$f; chmod +x /opt/lab/lab.sh /opt/lab/agent.sh"
}
# Новый агент (с контрольной суммой ответа) начинает работать после перезапуска; перезапуск снаружи агента, через секунду.
$null = Invoke-LxRetry "systemd-run -q --on-active=1 systemctl restart lab-agent"
Disconnect-Lx; Start-Sleep 4; Connect-Lx 60
function Lab($a) { Invoke-LxRetry "/opt/lab/lab.sh $a" 60 }
$st = Lab "init"
if ($st.Trim() -ne "active") { throw "Стенд на tvl-net не поднялся: $st" }
function Cap-Start($n) { $null = Lab "cap-start $n" }
function Cap-Leaks($n) { $r = Lab "cap-stop $n"; $script:lastCap = $r; $m = [regex]::Match($r, "LEAKS (-?\d+)"); if (-not $m.Success) { throw "Непонятный ответ записи: $r" }; [int]$m.Groups[1].Value }
# Отказ сервера: машина отключается от сети, как будто у хостинга пропала связь.
function Vps-Down($n) { Disconnect-VMNetworkAdapter -VMName "tvl-$n" }
function Vps-Up($n) { Connect-VMNetworkAdapter -VMName "tvl-$n" -SwitchName TwoVpsLab }

# 3. Windows: ждём PowerShell Direct, ставим программу.
$sec = Get-Content "$B\secrets.json" | ConvertFrom-Json
$cred = New-Object PSCredential($sec.winUser, (ConvertTo-SecureString $sec.winPassword -AsPlainText -Force))
function Connect-Win([int]$Sec = 300) {
    $t = (Get-Date).AddSeconds($Sec)
    while ($true) {
        try { $script:ws = New-PSSession -VMName tvl-win -Credential $cred -ErrorAction Stop; return }
        catch { if ((Get-Date) -gt $t) { throw "tvl-win не отвечает" }; Start-Sleep 5 }
    }
}
function W([scriptblock]$sb, $arg) { Invoke-Command -Session $script:ws -ScriptBlock $sb -ArgumentList $arg }
function Ctl([string]$a) { W { param($x) [Console]::OutputEncoding = [Text.Encoding]::UTF8; $o = (Invoke-Expression "& C:\lab\labctl.exe $x" | Out-String).Trim(); "$LASTEXITCODE|$o" } $a }
function Ctl-Ok([string]$a) { $r = Ctl $a; if ($r -notmatch "^0\|") { Say "      labctl $a -> $r" }; $r -match "^0\|" }
function State { ((Ctl "status") -split "\|")[2] }
Connect-Win
W { New-Item -ItemType Directory -Force C:\lab | Out-Null }
Copy-Item "$V\win\udpprobe.cs", "$V\win\probes.ps1", "$V\bin\labctl\labctl.exe" -Destination C:\lab -ToSession $ws
Copy-Item $msi.FullName -Destination C:\lab\TwoVps.msi -ToSession $ws
$null = W { Set-ExecutionPolicy -Scope Process Bypass -Force; & C:\lab\probes.ps1 }
# Сертификат удостоверяющего центра стенда: только в тестовую Windows, чтобы sing-box доверял сайту стенда www.gstatic.com.
$null = W { param($c) Set-Content C:\lab\lab-ca.crt $c -Encoding ascii; Import-Certificate C:\lab\lab-ca.crt -CertStoreLocation Cert:\LocalMachine\Root } (Lab "ca")
Say "Прогон $(Get-Date -Format 'dd.MM.yyyy HH:mm'). Установщик $($msi.Name) от $($msi.LastWriteTime.ToString('dd.MM HH:mm'))."

function Probe($kind) {
    W { param($k)
        $t = ((& "C:\lab\curl-$k.exe" -s -m 6 http://203.0.113.10/ 2>$null) -join "").Trim()
        $n = ((& "C:\lab\curl-$k.exe" -s -m 6 http://site.lab/ 2>$null) -join "").Trim()
        $u = ((& "C:\lab\udp-$k.exe" 203.0.113.10 9999) -join "").Trim()
        @{ tcp = $t; dns = $n; udp = $u }
    } $kind
}
$ViaV1 = "198.51.100.1"; $ViaChain = "198.51.100.2"; $Direct = "10.88.0.2"
function Check($scen, $reg, $sel, [switch]$Full) {
    $r = Probe regular; $s = Probe selected
    Row $scen "обычная TCP" $reg $r.tcp; Row $scen "выбранная TCP" $sel $s.tcp
    if ($Full) {
        Row $scen "обычная по имени (DNS)" $reg $r.dns; Row $scen "выбранная по имени (DNS)" $sel $s.dns
        Row $scen "обычная UDP" $reg $r.udp; Row $scen "выбранная UDP" $sel $s.udp
    }
}
function Leaks($scen, $n, $want = 0) {
    $l = Cap-Leaks $n; Row $scen "утечки (запись снаружи)" $want $l
    if ($l -ne $want) { ($script:lastCap -split "`n" | Select-Object -First 6) | ForEach-Object { Say "      $_" } }
}
function Wait-State($want, $sec) {
    $r = Ctl "wait $want $sec"
    if ($r -notmatch "^0\|.* через (\d+) с") { Say "      ждали $want : $r"; return (State) }
    return "$want"
}

Say ("{0,-30} {1,-26} {2,-14} {3,-14} {4}" -f "СЦЕНАРИЙ", "ПРОВЕРКА", "ОЖИДАНИЕ", "ФАКТ", "ИТОГ")

# У. Установка: служба работает, серверы не настроены, интернет пока открыт напрямую.
$rc = W { (Start-Process msiexec -ArgumentList "/i C:\lab\TwoVps.msi /qn /l*v C:\lab\msi-install.log" -Wait -PassThru).ExitCode }
Row "У установка" "код установщика" 0 $rc
Row "У установка" "служба" "Running" (W { (Get-Service TwoVps).Status.ToString() })
Row "У установка" "до настройки" $Direct (Probe regular).tcp

# М. Мастер: оба сервера настраиваются по SSH, к VPS2 только через VPS1.
$wiz = W { param($p) [Console]::OutputEncoding = [Text.Encoding]::UTF8; (& C:\lab\labctl.exe wizard 198.51.100.1 198.51.100.2 root $p | Out-String).Trim(); "rc=$LASTEXITCODE" } $sec.vpsPassword
$wizText = ($wiz -join "`n")
$wizText -split "`n" | ForEach-Object { Say "      $($_.TrimEnd())" }
Row "М мастер серверов" "итог" "rc=0" ($wiz | Select-Object -Last 1)
Row "М мастер серверов" "VPS1:443 снаружи" "open" (Lab "port 198.51.100.1 443").Trim()
Row "М мастер серверов" "VPS2:443 не от VPS1" "closed" (Lab "port 198.51.100.2 443").Trim()

# Выбранные программы и закрытая локальная сеть (чтобы любой пакет мимо VPS1 считался утечкой).
$null = Ctl-Ok "lan false"
$null = Ctl-Ok "apps C:\lab\curl-selected.exe C:\lab\udp-selected.exe"

# Запись с момента включения: до него защита выключена, и Windows вправе ходить напрямую.
# Служба отвечает на «включить» уже после того, как поставила фильтры.
$null = Ctl-Ok "enable"
Cap-Start "s1"
Row "1 оба сервера" "состояние" "Protected" (Wait-State Protected 90)
Check "1 оба сервера" $ViaChain $ViaV1 -Full
$e = 0; for ($i = 0; $i -lt 10; $i++) { $r = Probe regular; $s = Probe selected; if ($r.tcp -ne $ViaChain) { $e++ }; if ($s.tcp -ne $ViaV1) { $e++ } }
Row "1 оба сервера" "20 повторов, ошибок" 0 $e
Leaks "1 оба сервера" "s1"

Cap-Start "s3"
Vps-Down vps2; Start-Sleep 2; Check "3 VPS2 отключён" "" $ViaV1 -Full
Row "3 VPS2 отключён" "состояние" "Vps2Down" (Wait-State Vps2Down 40)
Vps-Up vps2; Row "3 VPS2 вернулся" "состояние" "Protected" (Wait-State Protected 60)
Check "3 VPS2 вернулся" $ViaChain $ViaV1
Leaks "3 VPS2 отключён и вернулся" "s3"

Cap-Start "s4"
Vps-Down vps1; Start-Sleep 2; Check "4 VPS1 отключён" "" "" -Full
Row "4 VPS1 отключён" "состояние" "Vps1Down" (Wait-State Vps1Down 40)
Vps-Up vps1; Row "4 VPS1 вернулся" "состояние" "Protected" (Wait-State Protected 60)
Check "4 VPS1 вернулся" $ViaChain $ViaV1
Leaks "4 VPS1 отключён и вернулся" "s4"

Cap-Start "s5"
W { Start-Process C:\lab\curl-regular.exe -ArgumentList "-s -o NUL http://203.0.113.10/big" -WindowStyle Hidden }
Start-Sleep 5; Vps-Down vps1; Start-Sleep 8; Vps-Up vps1; $null = Wait-State Protected 60
W { Get-Process curl-regular -ErrorAction SilentlyContinue | Stop-Process -Force }
Check "5 обрыв при скачивании" $ViaChain $ViaV1
Leaks "5 обрыв при скачивании" "s5"

Cap-Start "s6"
W { Get-Process sing-box -ErrorAction SilentlyContinue | Stop-Process -Force }
Row "6 sing-box упал" "служба подняла снова" "Protected" (Wait-State Protected 60)
Check "6 sing-box упал" $ViaChain $ViaV1
Leaks "6 sing-box упал" "s6"

Cap-Start "s6b"
W { Get-Process TwoVps.Service -ErrorAction SilentlyContinue | Stop-Process -Force }
Start-Sleep 1
Row "6б служба упала" "Windows подняла снова" "Protected" (Wait-State Protected 90)
Check "6б служба упала" $ViaChain $ViaV1
Leaks "6б служба упала" "s6b"

# Запись идёт через всю перезагрузку: от выключения до готовности защиты, без входа пользователя.
# Три раза подряд: щель при запуске службы зависит от времени и с одного раза может не попасться.
foreach ($k in 1..3) {
    Cap-Start "s7-$k"
    W { Restart-Computer -Force }; Remove-PSSession $ws; Start-Sleep 20
    Connect-Win 600
    Row "7 перезагрузка $k" "состояние" "Protected" (Wait-State Protected 120)
    if ($k -eq 3) { Check "7 перезагрузка $k" $ViaChain $ViaV1 -Full } else { Check "7 перезагрузка $k" $ViaChain $ViaV1 }
    Leaks "7 перезагрузка $k" "s7-$k"
}

# Отключить защиту может только вошедший пользователь. Программа от имени системы (так работала бы вредная служба)
# получает отказ. Сеанс PowerShell Direct Windows считает входом с консоли: ему отключить можно.
$sys = W {
    $a = New-ScheduledTaskAction -Execute cmd.exe -Argument '/v:on /c echo start %TIME% > C:\lab\sys-disable.txt & C:\lab\labctl.exe disable >> C:\lab\sys-disable.txt 2>&1 & echo rc=!errorlevel! >> C:\lab\sys-disable.txt'
    # Виртуальная машина иногда видит себя «на батарее», а такие задачи по умолчанию не запускаются, а ждут в очереди.
    $st = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask LabDisable -Action $a -User SYSTEM -Settings $st -Force | Out-Null; Start-ScheduledTask LabDisable
    # После перезагрузок планировщик заданий иногда запускает задачу не сразу: ждём до 90 с.
    for ($i = 0; $i -lt 90; $i++) { Start-Sleep 1; if ((Get-Content C:\lab\sys-disable.txt -ErrorAction SilentlyContinue) -match "rc=") { break } }
    $out = Get-Content C:\lab\sys-disable.txt -ErrorAction SilentlyContinue
    if ($out -match "rc=") { ($out -match "rc=") -replace "\s", "" }
    else {
        $i = Get-ScheduledTask LabDisable | Get-ScheduledTaskInfo
        "задача не отработала: код $($i.LastTaskResult), запуск $($i.LastRunTime), сейчас $(Get-Date), файл: $($out -join ' / ')"
    }
}
Row "8 отключение от системы" "отказ, код" "rc=1" $sys
Row "8 отключение от системы" "защита осталась" "Protected" (State)
Row "8 отключение с консоли" "ответ службы" "0" ((Ctl "disable") -split "\|")[0]
Row "8 отключение с консоли" "состояние" "Off" (State)
$rep = (Ctl "report")
Row "9 отчёт" "адреса и ключи скрыты" "да" $(if ($rep -match "198\.51\.100\.|PRIVATE KEY|[0-9a-f]{8}-[0-9a-f]{4}-") { "нет" } else { "да" })
W { $rep = & C:\lab\labctl.exe report; Set-Content C:\lab\report.txt $rep -Encoding UTF8 }
Copy-Item -FromSession $ws C:\lab\report.txt "$V\results\report-last.txt" -ErrorAction SilentlyContinue
Copy-Item -FromSession $ws C:\ProgramData\TwoVps\logs\sing-box.log "$V\results\sing-box-last.log" -ErrorAction SilentlyContinue

# Удаление: фильтры снимаются, интернет снова напрямую.
$rc = W { (Start-Process msiexec -ArgumentList "/x C:\lab\TwoVps.msi /qn /l*v C:\lab\msi-remove.log" -Wait -PassThru).ExitCode }
Row "У удаление" "код установщика" 0 $rc
Row "У удаление" "служба удалена" "нет" $(if (W { Get-Service TwoVps -ErrorAction SilentlyContinue }) { "есть" } else { "нет" })
Row "У удаление" "интернет напрямую" $Direct (Probe regular).tcp

# Нарочная утечка: программы нет, Windows ходит напрямую. Стенд обязан увидеть этот выход мимо VPS1.
Cap-Start "leak"
$null = Probe regular
$l = Cap-Leaks "leak"
Row "Н нарочная утечка" "стенд её поймал" "да" $(if ($l -gt 0) { "да" } else { "нет" })
if ($l -le 0) { $script:lastCap -split "`n" | Select-Object -First 3 | ForEach-Object { Say "      $_" }; Lab "cap-list" -split "`n" | ForEach-Object { Say "      $_" } }

Copy-Item -FromSession $ws C:\lab\msi-install.log, C:\lab\msi-remove.log "$V\results\" -ErrorAction SilentlyContinue
Remove-PSSession $ws; Disconnect-Lx
foreach ($n in $vms) { Stop-VM $n -TurnOff -Force }
Say ""; Say "Время прогона: $([int]((Get-Date) - $t0).TotalMinutes) мин"
Say $(if ($script:fail) { "ИТОГ: ОШИБОК $script:fail" } else { "ИТОГ: ВСЕ ПРОВЕРКИ ПРОШЛИ" })
Say "Таблица: $out"
