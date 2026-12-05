# BatteryIndicator

Shows the battery level of wireless headsets, mice, keyboards, controllers and AirPods right on the Windows 11 taskbar,
next to the clock (outside the `^` overflow), in the same font and size as the system clock.

![taskbar](docs/taskbar.png)

- A device glyph (Segoe Fluent Icons) followed by the percentage (Segoe UI Variable).
- A device that is asleep or switched off keeps its last reading, dimmed. It disappears only when its receiver is unplugged.
- Last readings are saved next to the exe, so they show again after a reboot.
- 20 % and below is shown in red; a blue bolt appears while charging.
- Hover for details (AirPods: left / right / case), click for the menu: **Refresh**, **Start with Windows**, **Exit**.
- A single small exe (~100 KB) with no dependencies: built with the C# compiler that ships with Windows (.NET Framework 4.8).
- The UI text is in Turkish.

## Supported devices

| Device | How it is read | Shown |
|---|---|---|
| HyperX Cloud III Wireless (`03F0:05B7`, `03F0:0C9D`) | Vendor HID report `66 <cmd>` | While its dongle is plugged in |
| ATK / VXE / Kysona wireless mice (VID `373B`), e.g. ATK Y9 Ultimate on the 8K dongle `373B:11D9` | 17-byte report `08` with checksum (Kysona protocol); NearLink dongles use the BITMOUSE protocol | While its dongle is plugged in |
| Apple AirPods / Beats | BLE "proximity pairing" broadcast (10 % steps) | Only while connected to the PC |
| Logitech (VID `046D`): Unifying / Bolt / LIGHTSPEED receivers, USB, Bluetooth, G headsets | HID++ 2.0 battery features `1004` / `1000` / `1001` / `1F20`, HID++ 1.0 registers | Receiver devices stay dimmed while asleep |
| Razer mice, keyboards and dongles (VID `1532`) | 90-byte feature report, class `07` | Receiver devices stay dimmed while asleep |
| SteelSeries Arctis 1 / 7 / 9 / Pro / Nova family, Aerox / Prime / Rival wireless mice (VID `1038`) | Per-model vendor commands | While the receiver is plugged in |
| Corsair Void / HS family, Bragi devices (Virtuoso, HS80, Slipstream receivers), Sabre V2 Pro (VID `1B1C`) | `C9 64`, Bragi property GETs, CompX report `08` | While the receiver is plugged in |
| Sony DualShock 4 / DualSense / DualSense Edge | Battery byte of the input report (USB or Bluetooth) | While connected |
| Xbox controllers (and GameSir in Xbox mode) | `Windows.Gaming.Input` battery report; XInput levels as a fallback | While connected |
| Any HID device with a standard battery usage (`06:20`, `85:65`) | Feature / input report through `hid.dll` | While connected |
| Any Bluetooth device Windows reads a level for (headphones, mice, keyboards, phones) | The battery property Settings › Bluetooth & devices shows | While connected |

Tested on real hardware: HyperX Cloud III Wireless, ATK Y9 Ultimate and AirPods Pro. The Logitech, Razer,
SteelSeries, Corsair, PlayStation, Xbox, generic HID and Bluetooth readers are ports of the drivers of
[krisgfx9/Wireless-Device-Battery-Monitor](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) and are
**not tested here yet**: reports are welcome. `WirelessBattery.exe --probe` writes the HID collections it sees,
the raw replies and what every reader found to `probe.txt`.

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
| [src/Drivers.cs](src/Drivers.cs) | Driver chain, shared poll context (claims so a device is not listed twice), helpers |
| [src/Devices.cs](src/Devices.cs) | HyperX and ATK battery readers |
| [src/Logitech.cs](src/Logitech.cs), [src/Razer.cs](src/Razer.cs), [src/SteelSeries.cs](src/SteelSeries.cs), [src/Corsair.cs](src/Corsair.cs) | Vendor readers |
| [src/Gamepads.cs](src/Gamepads.cs) | PlayStation and Xbox controllers |
| [src/Generic.cs](src/Generic.cs) | Fallbacks: standard HID battery usage, Windows' Bluetooth battery level |
| [src/AirPods.cs](src/AirPods.cs) | BLE advertisement watcher (WinRT) and paired-device lookup |
| [src/Widget.cs](src/Widget.cs) | The taskbar strip: a per-pixel-alpha layered child window of `Shell_TrayWnd` |
| [src/TrayApp.cs](src/TrayApp.cs) | Polling, last values, menu, autostart; tray-icon fallback for vertical taskbars |
| [src/Probe.cs](src/Probe.cs) | `--probe` diagnostics |

## Credits

This is a small C# rewrite inspired by
[krisgfx9/Wireless-Device-Battery-Monitor](https://github.com/krisgfx9/Wireless-Device-Battery-Monitor) (GPL-3.0),
whose taskbar widget technique and layout this project follows; that project supports far more devices.
The Logitech, Razer, SteelSeries, Corsair, PlayStation, Xbox, generic HID and Bluetooth readers are C# ports of its
drivers, which in turn build on [pwr-Solaar/Solaar](https://github.com/pwr-Solaar/Solaar) (Logitech HID++),
[openrazer/openrazer](https://github.com/openrazer/openrazer) (Razer),
[flozz/rivalcfg](https://github.com/flozz/rivalcfg) (SteelSeries mice),
[ckb-next/ckb-next](https://github.com/ckb-next/ckb-next) (Corsair Bragi),
[Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) (SteelSeries, Corsair and Logitech headsets)
and the Linux `hid-playstation` driver.
Battery protocols come from public reverse-engineering work:
[Medprj/HyperXWM](https://github.com/Medprj/HyperXWM) and [Sapd/HeadsetControl](https://github.com/Sapd/HeadsetControl) (HyperX),
the Linux `hid-kysona` driver by Lode Willems (ATK / Kysona),
[qwr79/mouse-battery](https://github.com/qwr79/mouse-battery) (ATK BITMOUSE),
and OpenPods / AirPodsDesktop / librepods (AirPods broadcast layout).

## License

[GPL-3.0](LICENSE). Not affiliated with HyperX, HP, ATK, Apple, Logitech, Razer, SteelSeries, Corsair, Sony or Microsoft.

---

## Türkçe

Kablosuz kulaklık, fare, klavye, oyun kolu ve AirPods pil yüzdesini Windows 11 görev çubuğunda, saatin solunda gösterir.
Logitech, Razer, SteelSeries, Corsair, PlayStation, Xbox, standart HID ve Bluetooth cihaz desteği eklendi (henüz gerçek cihazda denenmedi).
Uyuyan cihazın son değeri soluk olarak kalır; AirPods yalnızca bağlıyken görünür.
Derlemek için `build.bat` yeterli, hiçbir şey kurmaya gerek yok.
Akıllı Uygulama Denetimi açıksa imzasız exe engellenir (yukarıdaki *Smart App Control* notuna bakın).
