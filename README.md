# 🍪 HotCookie

A small Windows app (first released as ThermalLog) that records your PC's temperatures and usage every 2 seconds and graphs up to 7 days of history.

![HotCookie showing 24 hours of sample data](docs/screenshot.png)

*Screenshot uses generated sample data.*

## Download

Get **HotCookie-Setup.exe** from the [latest release](https://github.com/r-kouki/HotCookie/releases/latest), or the portable zip if you'd rather not install anything.

The files are not code-signed, so Windows SmartScreen may warn you: choose **More info**, then **Run anyway**. Each release lists SHA-256 hashes, and the files are built from this repository by GitHub Actions.

## What it records

| Reading | Works on |
|---|---|
| CPU usage, clock, memory, network, disk speed | Any 64-bit Windows 10 or 11 PC |
| CPU power | PCs where Windows exposes an energy meter |
| CPU temperature | Intel and AMD, with the driver below and administrator rights |
| GPU temperature, usage, power, fan, video memory | NVIDIA, first card only |
| SSD temperature | NVMe drives that report it (the hottest one is shown) |

Anything your PC can't report is left blank.

AMD and Intel graphics cards are not supported yet. So far it has been used on one real PC (Core i9-14900K, RTX 3090), so reports from other hardware are welcome.

### CPU temperature

Windows has no built-in way to read it. Install the [PawnIO driver](https://pawnio.eu), then click **Turn on CPU temperature** in the app. HotCookie reads the sensor through [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor), which is included.

## Good to know

- Closing the window keeps it logging in the tray. Right-click the tray icon to exit.
- Windows keeps no past temperatures, so history begins when you first run it.
- A gap in a graph means the PC was off, asleep, or HotCookie wasn't running.
- Lines show the average. The shaded band shows the lowest and highest readings in that slice of time.
- Logs are daily CSV files kept for 30 days, about 4 MB a day: in `%LOCALAPPDATA%\HotCookie\data` when installed, or `data` beside the portable app. Uninstalling keeps them.
- There's a cookie in the toolbar. Click it.
- It never reads your browser cookies, whatever the name suggests.
- Nothing is sent anywhere. The app makes no network connections.
- If you want it to start with Windows as administrator, prefer the installed version: its folder is protected, while any program can modify a portable copy.

## Build

```powershell
.\build.ps1
```

It uses the C# compiler that ships with Windows. The script downloads LibreHardwareMonitor and checks its hash. Results go to `dist\`.

## License

[MIT](LICENSE). Bundled libraries have their own licenses: see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
