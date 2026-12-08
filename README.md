# Two-VPS

Two-VPS is a Windows app that sends traffic through two of your own servers. Programs you choose go out through the first server (VPS1). Everything else goes out through a chain, VPS1 then VPS2. A kill switch built on the Windows Filtering Platform blocks all traffic if something breaks, so nothing leaks past your servers. That includes Windows startup and crashes of the app itself. It is built on [sing-box](https://github.com/SagerNet/sing-box) (VLESS Reality). It is free software under GPL-3.0.

Ниже по-русски.

## Что делает программа

- Выбранные программы выходят в интернет через VPS1 и видны сайтам с адресом VPS1.
- Все остальные идут цепочкой VPS1 → VPS2 и видны с адресом VPS2.
- Компьютер знает только VPS1. Адрес VPS2 хранится только на VPS1.
- Если что-то сломалось, интернет закрыт, а не открыт напрямую. Так бывает, когда:
  - сервер недоступен;
  - sing-box упал;
  - Windows загружается.

  Защита сделана на фильтрах Windows (WFP) и действует даже до запуска программы.
- Первые секунды после запуска sing-box выход закрыт, пока служба не убедится, что sing-box различает программы. Без этого выбранная программа могла бы уйти с адресом VPS2.
- DNS тоже идёт через туннель, IPv6 закрыт.

## Что нужно

- Windows 10 или 11, 64 бита.
- Два сервера VPS с Ubuntu 22.04 или 24.04 и входом root (или sudo без пароля) по SSH.
- Мастер в программе сам ставит и настраивает sing-box на обоих серверах:
  - к VPS2 он подключается только через VPS1;
  - сайт для маскировки выбирается свой для каждого сервера.

## Установка

Скачайте установщик `TwoVps-*.msi` со страницы выпусков (Releases) этого проекта и запустите. Скачивайте только отсюда: настоящая сборка подписана (см. «Правила подписи кода»).

После установки откройте Two-VPS, на вкладке «Серверы» введите адреса и пароли серверов и нажмите «Настроить серверы». Пароли нужны только на время настройки и не сохраняются.

## Сборка из исходного кода

Нужны .NET SDK 10 и `sing-box.exe` 1.14.7 из официального архива `sing-box-1.14.7-windows-amd64.zip`.

```powershell
$env:TWOVPS_SINGBOX = "путь\к\sing-box.exe"
.\installer\build.ps1
```

Быстрые тесты: `dotnet test --project tests/TwoVps.Core.Tests`.

## Стенд для проверки

В папке [lab](lab/README.md) лежит стенд на Hyper-V: Windows, два сервера и «интернет» с записью всего трафика. Один запуск проверяет программу целиком: установку, мастер настройки, отказы серверов, падения, три перезагрузки и удаление. Утечка считается по записи снаружи.

## Устройство

- `src/TwoVps.Core`: настройки sing-box, план фильтров, мастер серверов, скрипт настройки сервера.
- `src/TwoVps.Service`: служба Windows. Она держит фильтры WFP и sing-box и проверяет серверы.
- `src/TwoVps.App`: окно и значок у часов.
- `installer`: установщик MSI (WiX).
- `docs/TZ.ru.md`: техническое задание и итоги проверок.

## Правила подписи кода / Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- Committers and reviewers: [Finansist-main](https://github.com/Finansist-main)
- Approvers: [Finansist-main](https://github.com/Finansist-main)

Подписываются только сборки, сделанные автоматически на GitHub из кода этого репозитория.

## Данные и сеть / Privacy policy

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

Подробно, куда программа соединяется:
- со своими серверами пользователя: по SSH при настройке, через туннель при работе;
- через туннель, для проверки:
  - `https://www.gstatic.com/generate_204` (так sing-box проверяет, работает ли сервер);
  - `1.1.1.1:443` (так служба проверяет, что sing-box различает программы);
- запросы DNS программ идут на `1.1.1.1` через туннель.

Программа ничего не отправляет разработчикам: нет ни статистики, ни отчётов об ошибках. Отчёт для диагностики сохраняется только на компьютере, когда пользователь сам нажмёт кнопку. Адреса и ключи в нём скрыты.

## Лицензия

GPL-3.0, см. [LICENSE](LICENSE). Сторонние компоненты и их лицензии перечислены в [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
