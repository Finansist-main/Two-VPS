#!/bin/bash
# Пересобирает установочный диск Windows для стенда (запускается в WSL из build-windows.ps1).
# Файл ответов в корне, загрузка без «Press any key», install.wim больше 4 ГБ делится на части.
set -euo pipefail
B=/mnt/c/TwoVpsLab; W=/root/winiso
rm -rf $W
# Файлы Windows лежат только в разделе UDF, xorriso его не читает; 7-Zip читает.
command -v 7z >/dev/null || DEBIAN_FRONTEND=noninteractive apt-get -qq install -y p7zip-full >/dev/null
7z x -y -o$W $B/iso/win11-eval.iso >/dev/null
echo "распаковано: $(du -sh $W | cut -f1)"
chmod -R u+w $W
if [ -f $W/sources/install.wim ] && [ $(stat -c %s $W/sources/install.wim) -gt 4000000000 ]; then
    wimlib-imagex split $W/sources/install.wim $W/sources/install.swm 3800 >/dev/null
    rm $W/sources/install.wim
    echo "install.wim разделён"
fi
cp $B/build/autounattend.xml $W/autounattend.xml
xorriso -as mkisofs -quiet -iso-level 3 -J -joliet-long -relaxed-filenames -V TVLWIN \
    -b boot/etfsboot.com -no-emul-boot -boot-load-size 8 \
    -eltorito-alt-boot -e efi/microsoft/boot/efisys_noprompt.bin -no-emul-boot \
    -o $B/build/win-auto.iso $W
rm -rf $W $B/build/autounattend.xml
echo "диск собран: $(stat -c %s $B/build/win-auto.iso) байт"
