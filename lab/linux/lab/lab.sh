#!/bin/bash
# «Интернет» стенда. Windows 10.88.0.2 и серверы VPS1 198.51.100.1, VPS2 198.51.100.2 (отдельные машины)
# ходят друг к другу и в «интернет» только через эту машину. Здесь сайт 203.0.113.10 (HTTP 80, HTTPS 443, UDP 9999)
# и DNS 203.0.113.53 и 1.1.1.1: на любое имя отвечает 203.0.113.10.
# Сайт отвечает адресом посетителя: 198.51.100.1 = пришло через VPS1, 198.51.100.2 = через цепочку.
D=/opt/lab
# Утечка: любой пакет от Windows, кроме туннеля к VPS1 (TCP 443). Широковещательные и групповые пакеты в своей сети не считаются.
LEAK="(ip src 10.88.0.2 and not (ip dst 198.51.100.1 and tcp dst port 443) and not ip dst host 10.88.0.255 and not ip broadcast and not ip multicast) or (ip6 and not ip6 dst net ff00::/8 and not ip6 dst net fe80::/10)"

case "$1" in
init)
    ip addr add 198.51.100.254/24 dev eth0 2>/dev/null  # шлюз для серверов
    ip link add dummy0 type dummy 2>/dev/null; ip link set dummy0 up
    for a in 203.0.113.10 203.0.113.53 1.1.1.1; do ip addr add $a/32 dev dummy0 2>/dev/null; done
    sysctl -qw net.ipv4.ip_forward=1 net.ipv4.conf.all.send_redirects=0 net.ipv4.conf.eth0.send_redirects=0
    # Свой удостоверяющий центр стенда: его сертификат ставится только в тестовую Windows (run.ps1).
    # Сайт отвечает по HTTPS за www.gstatic.com (по нему sing-box проверяет серверы) и за имена, под которые маскируются серверы.
    if [ ! -s $D/site.crt ]; then
        EC="-newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes"
        openssl req -x509 $EC -days 3650 -subj "/CN=Two-VPS lab CA" -keyout $D/ca.key -out $D/ca.crt 2>/dev/null
        openssl req $EC -subj /CN=www.gstatic.com -keyout $D/site.key -out $D/site.csr 2>/dev/null
        # Имена сайтов, под которые мастер маскирует серверы (ServerWizard.Disguises).
        echo "subjectAltName=DNS:www.gstatic.com,DNS:www.microsoft.com,DNS:www.apple.com,DNS:dl.google.com,DNS:www.amazon.com,DNS:www.samsung.com,DNS:www.nvidia.com,DNS:www.amd.com,DNS:www.intel.com,DNS:www.oracle.com,DNS:www.mozilla.org,DNS:www.bing.com,DNS:www.yahoo.com" > $D/site.ext
        echo "extendedKeyUsage=serverAuth" >> $D/site.ext
        openssl x509 -req -in $D/site.csr -CA $D/ca.crt -CAkey $D/ca.key -CAcreateserial -days 3650 \
            -extfile $D/site.ext -out $D/site.crt 2>/dev/null
    fi
    systemctl is-active -q lab-site || systemd-run -q --unit=lab-site python3 $D/site.py
    sleep 1; systemctl is-active lab-site ;;
cap-start) # lab.sh cap-start <имя>: запись всего, что приходит от Windows
    systemctl stop lab-cap 2>/dev/null; systemctl reset-failed lab-cap 2>/dev/null
    rm -f $D/cap/$2.pcap
    systemd-run -q --unit=lab-cap tcpdump -i eth0 -n -U --immediate-mode -w $D/cap/$2.pcap not arp
    sleep 1 ;;
cap-stop) # lab.sh cap-stop <имя>: число пакетов мимо VPS1 и первые из них
    sleep 1; systemctl stop lab-cap 2>/dev/null; sleep 1
    [ -f $D/cap/$2.pcap ] || { echo "LEAKS -1 TOTAL 0 (запись не шла)"; exit 0; }
    echo "LEAKS $(tcpdump -n -r $D/cap/$2.pcap "$LEAK" 2>/dev/null | wc -l) TOTAL $(tcpdump -n -r $D/cap/$2.pcap 2>/dev/null | wc -l)"
    tcpdump -n -r $D/cap/$2.pcap "$LEAK" 2>/dev/null | head -5 ;;
port) # lab.sh port <адрес> <порт>: открыт ли порт для этой машины (проверка, что VPS2 пускает только VPS1)
    timeout 3 bash -c "</dev/tcp/$2/$3" 2>/dev/null && echo open || echo closed ;;
ca) cat $D/ca.crt ;;
cap-list) # для разбора сбоев записи
    ls -la $D/cap; journalctl -u lab-cap -n 5 --no-pager ;;
*) echo "команды: init, cap-start, cap-stop, cap-list, port, ca"; exit 2 ;;
esac
