<p align="center"><img src="assets/banner.svg" width="100%" alt="Headroom"></p>

<p align="center">
Real virtual 7.1 for any headphones, game chat that stays in full stereo, and an audio setup that repairs itself.
</p>

<p align="center"><a href="../../releases/latest"><b>⬇ Download HeadroomSetup.exe</b></a></p>

---

### What it does
- **7.1 surround**: games see a real 7.1 device, and Headroom renders it on your headphones with built-in HRTF models.
- **Game Chat Fix**: Discord and in-game voice never drop your Bluetooth headset to phone-call quality again.
- **Made for your headphones**: detects the exact model and applies a tuned profile. UGREEN, JBL, Sony and AirPods are tuned; every other model gets universal tuning.
- **Doctor**: finds and fixes mic, VB-CABLE, driver and Windows audio problems in one click.
- **Mixer**: volume, mute and live meters for every app and every mic.

### Install
1. Download **HeadroomSetup.exe** from [Releases](../../releases/latest).
2. Run it. Setup installs VB-CABLE, tunes Windows audio and detects your headphones.
3. Press **Start 7.1** and set your game's audio to **7.1 / Home Theater**.

<p align="center"><img src="docs/screenshots/app-home.png" width="49%"> <img src="docs/screenshots/app-surround.png" width="49%"></p>

### Build
```powershell
./build.ps1    # needs .NET 9 SDK -> dist/HeadroomSetup.exe
```

<p align="center">Made by <b>AMO</b></p>

<sub>Uses <a href="https://github.com/naudio/NAudio">NAudio</a> (MIT). <a href="https://vb-audio.com/Cable/">VB-CABLE</a> © VB-Audio Software is downloaded from vb-audio.com during setup, not redistributed.</sub>
