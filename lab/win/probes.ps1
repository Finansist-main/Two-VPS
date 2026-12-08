# Пробники внутри tvl-win. «selected» программа стоит в списке выбранных (идёт через VPS1), «regular» нет (идёт цепочкой).
$L = "C:\lab"
foreach ($k in "selected", "regular") { Copy-Item "$env:windir\System32\curl.exe" "$L\curl-$k.exe" -Force }
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
foreach ($k in "selected", "regular") { & $csc /nologo /out:"$L\udp-$k.exe" "$L\udpprobe.cs" | Out-Null }
"готово"
