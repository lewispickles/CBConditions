# CB Conditions

A small desktop widget for Windows that tells you whether 11m CB (27 MHz) skip is open right now and
whether it's a good time to get on the air. It covers SSB (USB/LSB), EU CEPT FM/AM and UK 27/81 FM.

It sits on your desktop behind your windows, has no taskbar button, and refreshes every 10 minutes.

## Install

Download `CBConditions-Setup-x.y.z.exe` from [Releases](https://github.com/lewispickles/CBConditions/releases)
and run it. You don't need admin rights or a separate .NET install. The widget checks for a new release
each time it starts and shows an **Update** button when one is available.

* **Move it:** drag it anywhere. Lock it from the ⋯ menu.
* **Right-click or ⋯ menu:** refresh, lock position, start with Windows, check for updates, exit.
* **Location:** defaults to central UK. To change it, edit `Latitude`/`Longitude` in
  `%APPDATA%\CBConditions\settings.json` (⋯ → Open settings file), then restart the widget.

## How the verdict is worked out

| Input | Source | Why it matters for 27 MHz |
|---|---|---|
| F2 MUF(3000) | Nearest live ionosondes (Dourbes, Fairford, Chilton…) via [KC2G](https://prop.kc2g.com) / GIRO | Must reach about 27 MHz for F2 skip at 2500–4000 km |
| foEs → Es MUF (≈5×foEs) | Same ionosondes | Sporadic-E short skip at 800–2000 km, the big summer mode |
| E-skip reports, noise | [hamqsl.com](https://www.hamqsl.com/solar.html) (N0NBH) | Confirms Es openings in Europe |
| Kp index | NOAA SWPC | Geomagnetic storms weaken F2 skip |
| X-ray flux | NOAA GOES | Big flares black out the daylit side |
| Solar flux | hamqsl / NOAA | Used to estimate MUF when no ionosonde is reporting |

The **skip score** (0–100) is the better of F2 and sporadic-E, minus penalties for storms and flares.
Bands: Closed < 20 ≤ Poor < 40 ≤ Fair < 60 ≤ Good < 80 ≤ Excellent. SSB gets a small bonus because weak
openings show up there first. UK FM is shown as the local band, since few stations abroad use it.

## Build

Needs the .NET 8 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).

```powershell
.\build.ps1            # -> dist\CBConditions-Setup-<version>.exe
```

## Releasing an update

1. Bump `<Version>` in `src/CBConditions/CBConditions.csproj`.
2. Commit, then `git tag v1.0.1` and `git push --follow-tags`.
3. GitHub Actions builds the installer and publishes the release. Installed widgets offer the update
   on their next launch.
