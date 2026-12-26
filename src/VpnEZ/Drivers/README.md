# Драйвер исключений из VPN

В этой папке лежит **неизменённый** подписанный драйвер
[`mullvad-split-tunnel.sys`](https://github.com/mullvad/win-split-tunnel) от
Mullvad VPN AB. VpnEZ не содержит собственного кода драйвера: он лишь
устанавливает этот файл как службу ядра и управляет им из `--split-agent`.

| | |
|---|---|
| Файл | `mullvad-split-tunnel.sys` |
| Версия | 1.3.1.0 (x64) |
| SHA-256 | `b5c6d9a1c5b467dd82cb4fdb78aaa5314cb8df945088b4457d95d14c03061654` |
| Источник | <https://github.com/mullvad/mullvadvpn-app-binaries>, коммит `aa4180585db14327669f7ebe1af7f7a2d17e15ba`, папка `x86_64-pc-windows-msvc/split-tunnel/` |
| Исходный код | <https://github.com/mullvad/win-split-tunnel> |
| Подпись | Mullvad VPN AB (проверяется Windows при загрузке драйвера) |
| Лицензия | MPL-2.0 (см. `LICENSE-MPL.txt`) или GPL-3.0+ на выбор |

Перед установкой VpnEZ сверяет SHA-256 файла с зашитой в коде константой —
другой файл драйвера установлен не будет.

Драйвер несовместим с одновременно работающими приложениями Mullvad VPN,
Mozilla VPN и AmneziaVPN: они загружают тот же драйвер, а устройство
`\\.\MULLVADSPLITTUNNEL` может быть открыто только одним клиентом.
