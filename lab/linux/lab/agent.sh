#!/bin/bash
# Управление машиной через последовательный порт COM1 (на компьютере это канал \\.\pipe\tvl-net).
# Принимает строки "CMD <номер> <base64 команды>", отвечает "OUT <номер> <код выхода> <md5, 8 знаков> <base64 вывода>".
dmesg -n 1
stty -F /dev/ttyS0 115200 raw -echo
exec 3<>/dev/ttyS0
echo "AGENT READY" >&3
while IFS= read -r line <&3; do
    set -- $line
    [ "$1" = CMD ] || continue
    echo "$3" | base64 -d > /tmp/lab-cmd.sh
    timeout 900 bash /tmp/lab-cmd.sh > /tmp/lab-out.txt 2>&1
    rc=$?
    # Порт изредка теряет символы: контрольная сумма позволяет компьютеру заметить порчу и повторить команду.
    tail -c 30000 /tmp/lab-out.txt > /tmp/lab-out.tail
    echo "OUT $2 $rc $(md5sum < /tmp/lab-out.tail | cut -c1-8) $(base64 -w0 < /tmp/lab-out.tail)" >&3
done
