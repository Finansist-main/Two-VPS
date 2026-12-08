#!/bin/bash
# Two-VPS: настройка сервера (VPS1 или VPS2). Запускает программа по SSH; повторный запуск безопасен:
# уже сделанное не ломается, недостающее доделывается.
#
#   server-setup.sh prepare <порт>                 ставит sing-box, создаёт ключи Reality, печатает PUBLIC_KEY и SHORT_ID
#   server-setup.sh apply <порт> [разрешён_адрес]  ставит присланную настройку (stdin, base64) и запускает службу;
#                                                  с разрешённым адресом порт туннеля открыт только ему (VPS2 -> только VPS1)
#   server-setup.sh status                          состояние службы
#   server-setup.sh whoami                          адрес, с которого пришло SSH-подключение (для VPS2 это адрес VPS1)
set -euo pipefail
export LC_ALL=C

VERSION=1.14.7
SHA256=f75e976ec0159c7d4734708d66247303a3f5c923614aa37c5764bfd82e57b97a
URL="https://github.com/SagerNet/sing-box/releases/download/v$VERSION/sing-box-$VERSION-linux-amd64.tar.gz"
DIR=/etc/twovps
BIN=/usr/local/bin/twovps-sing-box
UNIT=/etc/systemd/system/twovps.service

die() { echo "ОШИБКА: $*" >&2; exit 1; }
[ "$(id -u)" = 0 ] || die "нужны права root (войдите как root или через sudo)"

# В круглых скобках: /etc/os-release задаёт свою VERSION и иначе затёр бы версию sing-box.
check_os() (
    . /etc/os-release
    case "$ID-$VERSION_ID" in
        ubuntu-22.04|ubuntu-24.04|debian-12) ;;
        *) die "система $PRETTY_NAME не поддерживается (нужны Ubuntu 22.04, 24.04 или Debian 12)" ;;
    esac
    [ "$(uname -m)" = x86_64 ] || die "поддерживается только процессор x86_64"
    command -v systemctl >/dev/null || die "нет systemd"
)

install_bin() {
    if [ -x "$BIN" ] && "$BIN" version 2>/dev/null | grep -q "version $VERSION\$"; then return; fi
    command -v curl >/dev/null || { apt-get -qq update && DEBIAN_FRONTEND=noninteractive apt-get -qq install -y curl >/dev/null; }
    local t; t=$(mktemp -d)
    if [ -n "${SINGBOX_TARBALL:-}" ]; then cp "$SINGBOX_TARBALL" "$t/sb.tgz"; else curl -fsSL --retry 3 -o "$t/sb.tgz" "$URL"; fi
    echo "$SHA256  $t/sb.tgz" | sha256sum -c --quiet - || die "контрольная сумма sing-box не совпала"
    tar xzf "$t/sb.tgz" -C "$t"
    install -m 755 "$t/sing-box-$VERSION-linux-amd64/sing-box" "$BIN.new"
    mv -f "$BIN.new" "$BIN"
    rm -rf "$t"
}

ensure_keys() {
    install -d -m 700 "$DIR"
    if [ ! -s "$DIR/reality.key" ]; then
        local kp; kp=$("$BIN" generate reality-keypair)
        echo "$kp" | awk '/PrivateKey/ {print $2}' > "$DIR/reality.key"
        echo "$kp" | awk '/PublicKey/ {print $2}' > "$DIR/reality.pub"
        chmod 600 "$DIR/reality.key"
    fi
    [ -s "$DIR/short_id" ] || "$BIN" generate rand 4 --hex > "$DIR/short_id"
}

firewall() { # порт [разрешён_адрес]
    local port=$1 allow=${2:-}
    if command -v nft >/dev/null; then
        nft list table inet twovps >/dev/null 2>&1 && nft delete table inet twovps
        if [ -n "$allow" ]; then
            nft -f - <<EOF
table inet twovps {
    chain input {
        type filter hook input priority -10; policy accept;
        tcp dport $port ip saddr != $allow drop
        tcp dport $port ip6 saddr ::/0 drop
    }
}
EOF
            # Правило переживает перезагрузку: таблицу ставит сама служба перед запуском.
            cat > "$DIR/firewall.nft" <<EOF
table inet twovps
delete table inet twovps
table inet twovps {
    chain input {
        type filter hook input priority -10; policy accept;
        tcp dport $port ip saddr != $allow drop
        tcp dport $port ip6 saddr ::/0 drop
    }
}
EOF
        else
            rm -f "$DIR/firewall.nft"
        fi
    elif [ -n "$allow" ]; then
        die "нет nftables: не могу закрыть порт туннеля для всех, кроме VPS1"
    fi
    if command -v ufw >/dev/null && ufw status | grep -q "Status: active"; then
        if [ -n "$allow" ]; then ufw allow proto tcp from "$allow" to any port "$port" >/dev/null
        else ufw allow "$port/tcp" >/dev/null; fi
    fi
}

case "${1:-}" in
prepare)
    check_os
    install_bin
    ensure_keys
    echo "PUBLIC_KEY=$(cat $DIR/reality.pub)"
    echo "SHORT_ID=$(cat $DIR/short_id)"
    ;;
apply)
    port=${2:?порт}; allow=${3:-}
    install_bin; ensure_keys
    base64 -d > "$DIR/config.json.new"
    sed -i "s|__PRIVATE_KEY__|$(cat $DIR/reality.key)|" "$DIR/config.json.new"
    chmod 600 "$DIR/config.json.new"
    "$BIN" check -c "$DIR/config.json.new" || die "sing-box не принял настройку"
    mv -f "$DIR/config.json.new" "$DIR/config.json"
    firewall "$port" "$allow"
    cat > "$UNIT" <<EOF
[Unit]
Description=Two-VPS tunnel (sing-box $VERSION)
After=network-online.target
Wants=network-online.target

[Service]
ExecStartPre=-/bin/sh -c 'test -f $DIR/firewall.nft && nft -f $DIR/firewall.nft'
ExecStart=$BIN run -c $DIR/config.json
Restart=always
RestartSec=2
LimitNOFILE=65535

[Install]
WantedBy=multi-user.target
EOF
    systemctl daemon-reload
    systemctl enable -q twovps.service
    systemctl restart twovps.service
    sleep 2
    systemctl is-active -q twovps.service || { journalctl -u twovps -n 20 --no-pager >&2; die "служба twovps не запустилась"; }
    echo "OK"
    ;;
status)
    systemctl is-active twovps.service || true
    ;;
whoami)
    echo "${SSH_CLIENT%% *}"
    ;;
*)
    die "неизвестная команда: ${1:-}"
    ;;
esac
