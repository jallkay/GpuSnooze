<h1><img src="docs/images/icon.png" width="36" alt=""> GpuSnooze</h1>

**Find out what keeps waking your laptop's NVIDIA GPU, and stop it.**

On most gaming laptops the NVIDIA GPU is meant to sleep on battery while the built-in graphics do the work. In practice something keeps waking it, and Windows doesn't tell you what. GpuSnooze sits in the tray, catches every wake, and works out the cause.

![The main page: the GPU is asleep, with the number of wakes since unplugging and Zoom named as a cause](docs/images/now.png)

*All pictures here use made-up data.*

## Download

**[Get GpuSnooze.exe from the latest release](../../releases/latest)**. It's one small file (about 0.2 MB) with nothing else to install.

1. Run it and choose **Install**, or **Just run it** to try it first. Neither needs admin rights.
2. Unplug and use the laptop as normal for an hour or so.
3. Open it from the tray and look at **What wakes it** and **Check-up**.

**Windows will probably warn you the first time.** The exe isn't signed, because certificates cost money and this is free. If "Windows protected your PC" appears, choose *More info*, then *Run anyway*. If you'd rather not trust a stranger's exe, [build it yourself](#build-it-yourself): it takes one command, and the compiler is already part of Windows.

You need Windows 10 or 11 (64-bit) and a laptop with an NVIDIA GPU plus Intel or AMD graphics. Any make, not just Razer.

## What it does

- **Shows whether the GPU is asleep.** The tray icon is a green **z** when it's asleep and a red **!** when it's awake on battery.
- **Names what wakes it.** It notes what happened just before each wake and counts how often the same thing happens without one. It only calls something a likely cause when luck is a poor explanation.
- **Measures the cost.** Energy per wake, average draw, and how long a full charge would last at that rate.
- **Runs a check-up** for the common causes, with a button for each fix:
  - NVIDIA's HDMI sound device, which can power up the whole GPU when Bluetooth headphones connect
  - Steam, Epic and other launchers starting with Windows
  - the NVIDIA App's background service
  - tools that read the GPU's temperature
  - a screen wired to the NVIDIA GPU
  - a high refresh rate on battery
  - a worn battery
- **Battery saver.** Turns CPU boost off, dims the screen and shortens the sleep timers, on battery only.
- **Points out apps that cost you battery.** A small pop-up when one works hard in the background, or when several have gone unused for an hour, with a button to close them politely.
- **Keyboard lights** on the Razer Blade 14 (2021), so you can do without Synapse. Off unless you turn it on.

![What wakes it: Zoom started 6 times and the GPU woke every time](docs/images/wakes.png)

![The check-up, with a button for each fix](docs/images/checkup.png)

## What it won't do

- **It changes nothing by itself.** Every change is a button you press, is written down first, and can be undone. Uninstalling puts everything back.
- **It never goes online.** No account, no telemetry, no update check. Its logs stay in `%LOCALAPPDATA%\GpuSnooze`.
- **It asks for admin rights for one fix only**: switching NVIDIA's HDMI sound device off on battery. [What that does](docs/how-it-works.md#the-one-fix-that-needs-admin-rights).

## What to expect

This was built on one laptop: a Razer Blade 14 (2021) with a Ryzen 9 5900HX, an RTX 3070 and a slightly worn battery. What was measured there:

| | |
|---|---|
| Steam and Epic left open | GPU awake all the time, about 11 W |
| NVIDIA App running | 4 wakes in 140 seconds; none with it paused |
| One short wake | about 0.07 Wh, or 0.1% of the battery |
| A bad afternoon | 114 wakes in under 4 hours, about 15% of the energy used |
| After the fixes, light use, saver on | 8.3 W average, about 7 hours from full |
| After the fixes, normal use | 10 to 11 W, about 5½ hours from full |

Your numbers will differ. If your laptop already gets the battery life it should, this won't add much.

**It hasn't been tested on other laptops yet.** If you try it on yours, please [say how it went](../../issues/new/choose), good or bad.

## Questions

**How does it know the GPU is awake without waking it?** It reads the device's power state from Windows' Plug and Play manager. It never talks to the NVIDIA driver, because that wakes the GPU. (So does `nvidia-smi`, and so do most monitoring tools.) [More on how it works](docs/how-it-works.md).

**Can I do this by hand?** Yes. [The guide](docs/guide.md) covers every fix without the app.

**Does it work on desktops?** It runs, but a desktop's GPU drives the screen, so it can't sleep.

**Can it limit how far the battery charges?** No. On a Razer, that's in Synapse.

**Is there something that puts a stuck GPU back to sleep?** [EcoGPU](https://github.com/zorrobyte/EcoGPU) restarts the GPU when it's been awake and idle for a while. GpuSnooze looks for the cause instead. They do different jobs.

## Build it yourself

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

That compiles `bin\GpuSnooze.exe` and runs the tests, using the C# compiler that comes with Windows. Released files are built by GitHub from the tagged source, with checksums and a [build attestation](docs/how-it-works.md#checking-a-download).

## How it was made

It started as one person trying to get more than an hour out of a gaming laptop, working with [Claude Code](https://claude.com/claude-code) (Claude Opus), which wrote the code. The keyboard lighting relies on protocol work by [OpenRazer](https://github.com/openrazer/openrazer) and [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB).

Free to use, under the [MIT licence](LICENSE). Not connected with NVIDIA or Razer.
