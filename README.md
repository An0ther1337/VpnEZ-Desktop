# VpnEZ Desktop

> Приложение предназначено только для личного использования. При использовании ЛЮБОГО впн всегда соблюдайте цифровую гигиену.
>
> This application is intended for personal use only. When using ANY vpn, always practice digital hygiene.

### Другие версии

- Приложение для Android: https://play.google.com/store/apps/details?id=com.an0ther.vpnez

## Русский

### Инструкция

1. Скачайте последнюю версию из https://github.com/An0ther1337/VpnEZ-Desktop/releases
2. Распакуйте и запустите VpnEZ.exe
3. Нажмите «Обновить список» — приложение загрузит серверы и проверит, какие из них доступны.
4. Выберите страну в списке локаций.
5. Нажмите «Подключиться». Статус и длительность видны в секции «Подключение».

Для отключения нажмите «Отключиться».

#### Важно

Если подключение «зависло» или не удаётся, нажмите «Сброс сети»: приложение разорвёт все RAS-подключения и перезапустит службы. Для сброса нужны права администратора.

Перед подключением проверьте, не запущен ли другой VPN и не включён ли локальный системный прокси (например, nekobox). Если они активны, подключение установить нельзя.

#### Исключения из VPN

Кнопка «Исключения из VPN» позволяет выбрать приложения (и их дочерние процессы), которые пойдут через обычное подключение, минуя VPN. Весь остальной трафик останется в туннеле. При первом применении Windows запросит права администратора и установит драйвер. Нужна Windows 10 2004+ x64 и выше.

#### Приложение использует серверы VPN Gate, не записывает и не хранит логи

---

## English

### Instructions

1. Download latest build from https://github.com/An0ther1337/VpnEZ-Desktop/releases
2. Extract and run VpnEZ.exe
3. Click **Refresh list** — the app downloads servers and checks which of them are reachable.
4. Select a country in the locations list.
5. Click **Connect**. The status and connection duration are shown in the **Connection** section.

To disconnect, click **Disconnect**.

#### Important

If the connection hangs or fails, click **Reset network**: the app will drop all RAS connections and restart the services. Administrator rights are required for a reset.

Before connecting, make sure no other VPN is running and no local system proxy (e.g. nekobox) is enabled. If either is active, the connection cannot be established.

#### VPN exclusions

The **Exclusions from VPN** button lets you choose applications (and their child processes) that will use the regular connection, bypassing the VPN. All other traffic stays in the tunnel. On first use Windows will request administrator rights and install the driver. Requires Windows 10 2004+ x64 or newer.

#### The application uses VPN Gate servers and does not record or store logs

---

## Требования и зависимости

### Windows

- **Windows 10 версии 2004 (сборка 19041) или новее, либо Windows 11, только x64.** ARM64 и Windows Server не поддерживаются.
- Встроенные компоненты Windows, которые должны быть включены (обычно включены по умолчанию):
  - клиент SSTP и службы RAS — `RasMan`, `SstpSvc`, `rasapi32.dll`, `WAN Miniport (SSTP)`;
  - Windows PowerShell 5.1 (`powershell.exe`) — используется для запроса прав администратора при «Сбросе сети»;
  - Windows Filtering Platform (WFP) — используется драйвером исключений.
- Права администратора (UAC) нужны только для:
  - «Сброса сети»;
  - включения исключений VPN.
- Приложению нужен доступ на запись в `%LOCALAPPDATA%\VpnEZ` (настройки исключений, статус и лог агента).

### Зависимости

- Для сборки из исходников: **.NET 8 SDK**.

---

## Requirements and dependencies

### Windows

- **Windows 10 version 2004 (build 19041) or newer, or Windows 11, x64 only.** ARM64 and Windows Server are not supported.
- Built-in Windows components that must be enabled (normally enabled by default):
  - SSTP client and RAS services — `RasMan`, `SstpSvc`, `rasapi32.dll`, `WAN Miniport (SSTP)`;
  - Windows PowerShell 5.1 (`powershell.exe`) — used to request administrator rights for **Reset network**;
  - Windows Filtering Platform (WFP) — used by the exclusion driver.
- Administrator rights (UAC) are required only for:
  - **Reset network**;
  - enabling VPN exclusions.
- The app needs write access to `%LOCALAPPDATA%\VpnEZ` (exclusion settings, agent status and log).

### Dependencies

- To build from source: **.NET 8 SDK**.

---

### Обратная связь

Приложение ещё сырое, поэтому возможны баги.

- Discord: @an0ther_777
- Telegram: https://t.me/an0ther1337
