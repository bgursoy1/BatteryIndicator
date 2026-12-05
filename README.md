# BatteryIndicator

Shows the battery level of wireless headsets, mice and AirPods right on the Windows 11 taskbar,
next to the clock (outside the `^` overflow), in the same font and size as the system clock.

![taskbar](docs/taskbar.png)

- A device glyph (Segoe Fluent Icons) followed by the percentage (Segoe UI Variable).
- A device that is asleep or switched off keeps its last reading, dimmed. It disappears only when its receiver is unplugged.
- Last readings are saved next to the exe, so they show again after a reboot.
- 20 % and below is shown in red; a blue bolt appears while charging.
- Hover for details (AirPods: left / right / case), click for the menu: **Refresh**, **Start with Windows**, **Exit**.
- A single small exe (~60 KB) with no dependencies: built with the C# compiler that ships with Windows (.NET Framework 4.8).
- The UI text is in Turkish.

## Supported devices

| Device | How it is read | Shown |
|---|---|---|
| HyperX Cloud III Wireless (`03F0:05B7`, `03F0:0C9D`) | Vendor HID report `66 <cmd>` | While its dongle is plugged in |
| ATK / VXE / Kysona wireless mice (VID `373B`), e.g. ATK Y9 Ultimate on the 8K dongle `373B:11D9` | 17-byte report `08` with checksum (Kysona protocol); NearLink dongles use the BITMOUSE protocol | While its dongle is plugged in |
| Apple AirPods / Beats | BLE "proximity pairing" broadcast (10 % steps) | Only while connected to the PC |

Only these devices were tested on real hardware: HyperX Cloud III Wireless, ATK Y9 Ultimate and AirPods Pro.
Adding another device means adding a reader in [src/Devices.cs](src/Devices.cs); `WirelessBattery.exe --probe`
writes the HID collections and raw replies it sees to `probe.txt`.

## Build

```
build.bat
```

Output: `bin\WirelessBattery.exe`. No SDK or Visual Studio needed.

## Install

1. Copy `bin\WirelessBattery.exe` to a folder of your own (for example `%USERPROFILE%\WirelessBattery`).
2. Run it, then right-click the strip on the taskbar and tick **Windows ile başlat** (Start with Windows).

**Smart App Control:** the exe is not code-signed, so Windows 11 blocks it while Smart App Control is on
(event 3077 in the CodeIntegrity log). Either sign the exe or turn Smart App Control off
(Windows Security → App & browser control); note that it cannot be turned back on without resetting Windows.

## Source layout

| File | What it does |
|---|---|
| [src/Hid.cs](src/Hid.cs) | HID enumeration and overlapped read/write through `hid.dll` / `setupapi.dll` |
| [src/Devices.cs](src/Devices.cs) | HyperX and ATK battery readers |
| [src/AirPods.cs](src/AirPods.cs) | BLE advertisement watcher (WinRT) and paired-device lookup |
| [src/Widget.cs](src/Widget.cs) | The taskbar strip: a per-pixel-alpha layered child window of `Shell_TrayWnd` |
| [src/TrayApp.cs](src/TrayApp.cs) | Polling, last values, menu, autostart; tray-icon fallback for vertical taskbars |
| [src/Probe.cs](src/Probe.cs) | `--probe` diagnostics |

## Credits

This is a small C# rewrite inspired by
[krisgfx9/Wireless-Device-Battery-Monitor](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) (GPL-3.0),
whose taskbar widget technique and layout this project follows; that project supports far more devices.
Battery protocols come from public reverse-engineering work:
[Medprj/HyperXWM](https://github.com/Medprj/HyperXWM) and [Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) (HyperX),
the Linux `hid-kysona` driver by Lode Willems (ATK / Kysona),
[qwr79/mouse-battery](https://github.com/qwr79/mouse-battery) (ATK BITMOUSE),
and OpenPods / AirPodsDesktop / librepods (AirPods broadcast layout).

## License

[GPL-3.0](LICENSE). Not affiliated with HyperX, HP, ATK or Apple.

---

## Türkçe

Kablosuz kulaklık, fare ve AirPods pil yüzdesini Windows 11 görev çubuğunda, saatin solunda gösterir.
Uyuyan cihazın son değeri soluk olarak kalır; AirPods yalnızca bağlıyken görünür.
Derlemek için `build.bat` yeterli, hiçbir şey kurmaya gerek yok.
Akıllı Uygulama Denetimi açıksa imzasız exe engellenir (yukarıdaki *Smart App Control* notuna bakın).
