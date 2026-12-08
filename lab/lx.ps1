# Связь с машиной tvl-net через её последовательный порт (канал \\.\pipe\tvl-net), сеть не нужна.
# Подключается через dot-source: . .\lx.ps1; Connect-Lx; Invoke-Lx "uname -a"
function Connect-Lx([int]$WaitSec = 300, [string]$Name = "tvl-net") {
    $t = (Get-Date).AddSeconds($WaitSec)
    while ($true) {
        try {
            $p = New-Object IO.Pipes.NamedPipeClientStream(".", $Name, [IO.Pipes.PipeDirection]::InOut, [IO.Pipes.PipeOptions]::Asynchronous)
            # Асинхронный режим обязателен: иначе запись ждёт, пока не закончится ожидающее чтение.
            $p.Connect(5000); break
        } catch { if ((Get-Date) -gt $t) { throw "Нет связи с $Name`: $_" }; Start-Sleep 2 }
    }
    $script:lxr = New-Object IO.StreamReader($p, [Text.Encoding]::ASCII)
    $script:lxw = New-Object IO.StreamWriter($p, [Text.Encoding]::ASCII); $script:lxw.AutoFlush = $true
    $script:lxp = $p
    # Агент мог ещё не запуститься: ждём ответа на пустую команду.
    while ((Get-Date) -lt $t) { try { $null = Invoke-Lx "true" 15; return } catch { if ("$_" -notmatch "время|повреждён") { throw } } }
    throw "Агент tvl-net не ответил за $WaitSec с"
}
function Invoke-Lx([string]$Cmd, [int]$TimeoutSec = 120) {
    $id = [guid]::NewGuid().ToString("N").Substring(0, 8)
    $b = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Cmd))
    $script:lxw.Write("CMD $id $b`n")
    $end = (Get-Date).AddSeconds($TimeoutSec)
    while ($true) {
        if (-not $script:lxtask) { $script:lxtask = $script:lxr.ReadLineAsync() }
        $left = [int][Math]::Max(0, ($end - (Get-Date)).TotalMilliseconds)
        if (-not $script:lxtask.Wait($left)) { throw "истекло время ожидания ответа tvl-net" }
        $l = $script:lxtask.Result; $script:lxtask = $null
        if ($null -eq $l) { throw "канал tvl-net закрыт" }
        $i = $l.IndexOf("OUT $id ")
        if ($i -ge 0) {
            $f = $l.Substring($i).Split(" ")
            $script:LxCode = [int]$f[2]
            # Новый агент присылает контрольную сумму (5 полей), старый из снимка машины нет (4 поля).
            $sum = if ($f.Count -ge 5) { $f[3] } else { $null }
            $data = if ($f.Count -ge 5) { $f[4] } elseif ($f.Count -eq 4) { $f[3] } else { "" }
            try { $bytes = [Convert]::FromBase64String($data) } catch { throw "ответ tvl-net повреждён (код $($f[2]), длина $($l.Length))" }
            if ($sum) {
                $md5 = [Security.Cryptography.MD5]::Create()
                $got = (($md5.ComputeHash($bytes) | ForEach-Object { $_.ToString("x2") }) -join "").Substring(0, 8)
                if ($got -ne $sum) { throw "ответ tvl-net повреждён (не сошлась контрольная сумма)" }
            }
            return [Text.Encoding]::UTF8.GetString($bytes)
        }
    }
}
# Порт изредка теряет символы: ответ портится или теряется. Для команд, которые можно повторить без вреда.
function Invoke-LxRetry([string]$Cmd, [int]$TimeoutSec = 60) {
    for ($try = 1; ; $try++) {
        try { return Invoke-Lx $Cmd $TimeoutSec } catch { if ($try -ge 3 -or "$_" -notmatch "повреждён|истекло") { throw } }
    }
}
function Disconnect-Lx { if ($script:lxp) { $script:lxp.Dispose(); $script:lxp = $null; $script:lxtask = $null } }
