<h1><img src="docs/images/icon.png" width="36" alt=""> BladeBattery</h1>

**Find out what's draining your gaming laptop's battery, and stop it.**

On most gaming laptops the NVIDIA GPU is meant to sleep on battery while the built-in graphics do the work. In practice apps keep waking it, and Windows doesn't tell you which. BladeBattery sits in the tray, catches every wake, works out the cause, and can keep apps off the GPU until you plug in. It also shows what used the rest of your battery, app by app.

*It was called GpuSnooze until version 0.16. The download and its folders still use that name, so updating keeps your settings and history.*

![The main page: the GPU is asleep, with a graph of charge and power draw since unplugging, and which apps used the power](docs/images/now.png)

*All pictures here use made-up data.*

## Download

**[Get GpuSnooze.exe from the latest release](../../releases/latest)**. It's one small file (about 0.3 MB) with nothing else to install.

1. Run it and choose **Install**, or **Just run it** to try it first. Neither needs admin rights.
2. Unplug and use the laptop as normal for an hour or so.
3. Open it from the tray and look at **What wakes it** and **Check-up**.
4. If apps keep waking the GPU, turn on **Keep apps off the NVIDIA GPU** on the **Battery saver** page.

**Windows will probably warn you the first time.** The exe isn't signed, because certificates cost money and this is free. If "Windows protected your PC" appears, choose *More info*, then *Run anyway*. If you'd rather not trust a stranger's exe, [build it yourself](#build-it-yourself): it takes one command, and the compiler is already part of Windows.

You need Windows 10 or 11 (64-bit) and a laptop with an NVIDIA GPU plus Intel or AMD graphics. Any make, not just Razer.

## What it does

- **Shows whether the GPU is asleep.** The tray icon is a green **z** when it's asleep and a red **!** when it's awake on battery.
- **Names what wakes it.** It notes what happened just before each wake and counts how often the same thing happens without one. It only calls something a likely cause when luck is a poor explanation.
- **Keeps apps off the GPU on battery.** Optional. Apps that try to open it are told it isn't supported, so they use the built-in graphics. You choose which apps are allowed, and you're asked when you open a game. Plugged in, nothing changes.
- **Shows where the battery went.** A graph of charge and power draw since you unplugged, the least your laptop uses, and what each app added to that.
- **Runs a check-up** for the common causes, with a button for each fix:
  - NVIDIA's HDMI sound device, which can power up the whole GPU when Bluetooth headphones connect
  - Steam, Epic and other launchers starting with Windows
  - the NVIDIA App's background service
  - tools that read the GPU's temperature
  - a screen wired to the NVIDIA GPU
  - a high refresh rate on battery
  - an old Wi-Fi driver
  - a worn battery
- **Battery saver.** Turns CPU boost off, dims the screen and shortens the sleep timers, on battery only. It can also drop the refresh rate, hold apps' updaters until you plug in, and turn on Chrome's Energy Saver.
- **Points out apps that cost you battery.** A small pop-up when one works hard in the background, or when several have gone unused for an hour, with a button to close them politely.
- **Keyboard lights** on the Razer Blade 14 (2021), so you can do without Synapse. Off unless you turn it on.

![What wakes it: Zoom started 6 times and the GPU woke every time](docs/images/wakes.png)

![The Battery saver page, with apps being kept off the NVIDIA GPU](docs/images/saver.png)

![The check-up, with a button for each fix](docs/images/checkup.png)

![A pop-up listing four apps that haven't been used for a while, with a button to close them](docs/images/popup-unused.png)

## What it won't do

- **It changes nothing by itself.** Every change is a button you press, is written down first, and can be undone. Uninstalling puts everything back.
- **It never goes online.** No account, no telemetry, no update check. Its logs stay in `%LOCALAPPDATA%\GpuSnooze`.
- **It asks for admin rights for two things only**, each with its own Windows prompt: [keeping apps off the GPU](docs/how-it-works.md#keeping-apps-off-the-nvidia-gpu), and [switching NVIDIA's HDMI sound off on battery](docs/how-it-works.md#the-hdmi-sound-fix). Both are optional.

## What to expect

This was built on one laptop: a Razer Blade 14 (2021) with a Ryzen 9 5900HX, an RTX 3070 and a slightly worn battery. What was measured there:

| | |
|---|---|
| Before anything was changed | about 28 W at idle, and about 1 hour of real use |
| Steam and Epic left open | GPU awake all the time, about 11 W |
| NVIDIA App running | 4 wakes in 140 seconds; none with it paused |
| One short wake | about 0.07 Wh, or 0.1% of the battery |
| Wakes an hour, before keeping apps off the GPU | about 15 |
| Wakes an hour, with apps kept off it | about 4, including a graphics driver update |
| Light use, everything on | 6 to 6.5 W, about 9 hours from full |
| All 7 hours of screen-on battery time measured with everything on | 7.7 W average, about 7½ hours from full |
| Screen, at 40% brightness and 60 Hz | about 2 W |
| Asleep overnight | 0.09 W |

The hours are worked out from measured watts and a 58 Wh battery, not from running it flat. The two wake counts come from two days of ordinary use and testing, so treat them as a guide.

**What still wakes the GPU:** the screen turning off or on, waking from sleep, plugging in or out, and programs that ask Windows for a list of video cards. Windows does these itself, and each usually costs about a minute of battery.

Your numbers will differ. If your laptop already gets the battery life it should, this won't add much.

**It hasn't been tested on other laptops yet.** If you try it on yours, please [say how it went](../../issues/new/choose), good or bad.

## Questions

**How does it know the GPU is awake without waking it?** It reads the device's power state from Windows' Plug and Play manager. It never talks to the NVIDIA driver, because that wakes the GPU. (So does `nvidia-smi`, and so do most monitoring tools.) [More on how it works](docs/how-it-works.md).

**Can I do this by hand?** Yes. [The guide](docs/guide.md) covers every fix without the app.

**Will games still work?** Yes. Plugged in, nothing is different. On battery you're asked the first time you open one, and you can allow it from then on. An app that was already open when you plugged in may need restarting to use the NVIDIA GPU.

**Does it work on desktops?** It runs, but a desktop's GPU drives the screen, so it can't sleep.

**Can it limit how far the battery charges?** No. On a Razer, that's in Synapse.

**Is there something that puts a stuck GPU back to sleep?** [EcoGPU](https://github.com/zorrobyte/EcoGPU) restarts the GPU when it's been awake and idle for a while. BladeBattery looks for the cause instead. They do different jobs.

## Build it yourself

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

That compiles `bin\GpuSnooze.exe` and runs the tests, using the C# compiler that comes with Windows. Released files are built by GitHub from the tagged source, with checksums and a [build attestation](docs/how-it-works.md#checking-a-download).

## How it was made

It started as one person trying to get more than an hour out of a gaming laptop, working with [Claude Code](https://claude.com/claude-code) (Claude Opus), which wrote the code. The keyboard lighting relies on protocol work by [OpenRazer](https://github.com/openrazer/openrazer) and [OpenRGB](https://gitlab.com/CalcProgrammer1/OpenRGB).

Free to use, under the [MIT licence](LICENSE). Not connected with NVIDIA or Razer.
