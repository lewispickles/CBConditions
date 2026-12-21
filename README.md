# Widget Master

Sleek desktop widgets for Windows. They sit on your desktop behind your windows, with no taskbar button,
and you can arrange them however you like.

| Component | What it shows |
|---|---|
| **CB Conditions** | Whether 11m CB (27 MHz) skip is open and if it's a good time to get on air, with advice for SSB (USB/LSB), EU CEPT FM/AM and UK 27/81 FM. Updates every 30 s. |
| **PC Stats** | CPU usage & temperature, GPU usage & temperature, RAM usage, with live 60-second graphs. Updates every second. |
| **Weather** | Today's weather for your postcode: temperature, wind and gusts in mph, chance of rain / snow / storms, humidity, the hours ahead, and a warning strip for bad weather. Updates every 5 minutes. |

**Bin reminders (Leeds):** add your postcode in Settings and a panel appears the day before a bin collection,
showing which bin and its colour. It gets louder on the day, with a Windows notification each time, until you
click **Hide reminder**.

## Install

Download `WidgetMaster-Setup-x.y.z.exe` from [Releases](https://github.com/lewispickles/CBConditions/releases)
and run it. You don't need admin rights or a separate .NET install. If you had **CB Conditions**, it upgrades in
place and keeps your settings.

Widget Master checks for a new release each time it starts and shows an **Update** button when there is one.

## Using it

* **Move:** drag any card. **Resize:** drag a bottom corner, or hold Ctrl and scroll. Everything scales together.
* **⋯ menu** on any card: Settings, refresh, lock position & size, check for updates, exit.
* **Settings → Components & layout:** tick the components you want, then drag tiles to reorder them, move them
  between columns, or drop one on **+ New column** to sit it side by side.
* **Settings → PC Stats:** choose which stats to show, and °C or °F.
* **Settings → CB Conditions:** your latitude and longitude (default: central UK).
* **Settings → Weather:** your postcode.

## PC Stats: how compatible is it?

| Stat | Source | Needs |
|---|---|---|
| CPU usage | Windows performance counters (same as Task Manager) | nothing |
| GPU usage | Windows "GPU Engine" counters, any vendor | Windows 10 1709+ |
| RAM | Windows memory API | nothing |
| GPU temperature | Windows graphics kernel (as in Task Manager), then vendor APIs | a recent GPU driver |
| CPU temperature | see below | usually a driver |

Most desktop CPUs (AMD Ryzen, Intel Core) only report their temperature through a kernel driver. Widget Master
tries, in order:

1. Its own **sensor helper**: Settings → PC Stats → **Enable**. This installs the signed
   [PawnIO](https://pawnio.eu) driver (the one LibreHardwareMonitor uses) and a small helper in Program Files
   that starts at logon. Windows asks for admin permission once. **Remove helper** undoes it.
2. **LibreHardwareMonitor** / **OpenHardwareMonitor**, if running.
3. **HWiNFO**, if running with *Shared Memory Support* turned on.
4. The ACPI thermal zone. Only used when it gives a believable value, which is mostly on laptops.

## How the CB verdict is worked out

| Input | Source | Why it matters for 27 MHz |
|---|---|---|
| F2 MUF(3000) | Nearest live ionosondes via [KC2G](https://prop.kc2g.com) / GIRO | Must reach about 27 MHz for F2 skip at 2500–4000 km |
| foEs → Es MUF (≈5×foEs) | Same ionosondes | Sporadic-E short skip at 800–2000 km |
| E-skip reports, noise, solar flux | [hamqsl.com](https://www.hamqsl.com/solar.html), NOAA backup | Confirms Es openings, estimates MUF |
| Kp index, X-ray flux | NOAA SWPC | Storms and flares weaken or black out skip |

The skip score (0–100) is the better of F2 and sporadic-E, minus penalties for storms and flares.

## Weather: where it comes from

[Open-Meteo](https://open-meteo.com) (weather data licensed under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/); the free service is for non-commercial use). Your postcode
is looked up once with [postcodes.io](https://postcodes.io), then only the location rounded to about 1 km is sent.

## Bin reminders: where the dates come from

Leeds City Council's [household waste collections](https://datamillnorth.org/dataset/household-waste-collections)
open data. Contains data © Leeds City Council, licensed under the
[Open Government Licence v3.0](https://www.nationalarchives.gov.uk/doc/open-government-licence/version/3/).

The files cover the whole city, so they're filtered on your PC: your postcode is never sent anywhere. New dates are
checked for daily and downloaded (about 150 MB) at most every 3 days.

## Adding a component

1. Create a `WidgetCard` subclass (XAML + code) under `src/WidgetMaster/Components/<Name>/`, using the `Card`
   style for its root border.
2. Register it in `ComponentRegistry` (`Components/WidgetCard.cs`) with an id, name, description and icon.

Settings, layout, scaling and the menu then work for it automatically.

## Build & release

Needs the .NET 8 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1            # -> dist\WidgetMaster-Setup-<version>.exe
```

To release: bump `<Version>` in `src/WidgetMaster/WidgetMaster.csproj`, commit, `git tag vX.Y.Z`, and push the
tag. GitHub Actions builds the installer and publishes the release.
