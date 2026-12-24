# How it works

BladeBattery was called GpuSnooze until version 0.16. Its file, folders and scheduled task still use the old name.

## Seeing a wake without causing one

Every device in Windows has a power state: D0 is fully on, D3 is off. The Plug and Play manager keeps track of it, and reading it (`DEVPKEY_Device_PowerData`, through `CM_Get_DevNode_Property`) doesn't touch the device. BladeBattery reads it four times a second. All its watching together takes about half a percent of one processor core.

It never uses NVML, `nvidia-smi`, NVAPI or DirectX to look at the GPU. Asking the driver anything wakes the GPU.

Which apps are using the GPU comes from Windows' own `GPU Process Memory` counters (the ones Task Manager uses), and is only read while the GPU is already awake.

## Naming the cause

Windows doesn't record what woke a device, and by the time you look, the culprit has often gone. So BladeBattery counts. While the GPU is asleep it notes:

- programs and Windows services starting
- you switching to another window
- sound, Bluetooth and USB devices connecting or disconnecting
- waking from sleep, unlocking, and plugging in or out

For each, it counts how often it happened and how often the GPU woke within the next few seconds. It also works out how often *any* random moment is followed by a wake. Then it asks how likely that many matches would be by luck.

Two things would fool a plain count, so it allows for them:

- **Things that come as a set.** An updater may start a crash handler and a security check every time, and all three match every wake. A program launched by another that has only just started counts as part of it. Anything else that only shows up alongside a stronger suspect is listed under that one, not accused separately.
- **Things a wake sets off.** A program that starts *because* the GPU woke also matches every time. So a likely cause must have been clearly seen before the wake, not in the same quarter of a second.

| Shown as | Needs |
|---|---|
| Likely cause | at least 3 matches, on at least 30% of occasions, with odds of luck under 1 in 1,000, and at least a quarter of them clearly before the wake |
| Possible cause | at least 2 matches, on at least 20% of occasions, with odds of luck under 1 in 50 |

Counts are kept for 7 days. Things that happen while the GPU is already awake aren't counted. Nor are programs starting in the half-minute after you unlock, plug in or unplug, or in the minute and a half after waking the laptop or starting BladeBattery. A lot starts then, and the GPU wakes anyway.

**Limits.** This is evidence, not proof. When two things always happen together, it can only guess which one matters, so it shows both. A wake that starts inside Windows or the driver leaves nothing to count. A program that comes and goes in under a quarter of a second (up to a second on older versions of Windows) is usually missed, and something else that ran at the same moment can be named instead. Catching those takes admin rights, so BladeBattery doesn't. If a laptop has two NVIDIA GPUs, only the first is watched.

## Measuring the cost

Power comes from the battery's own gauge, so it only works on battery. For each wake BladeBattery adds up the draw above the level just before it. The gauge is slow: a 2-second wake shows up as about 12 seconds of higher draw, but the total comes out right.

## Keeping apps off the NVIDIA GPU

An app has to load NVIDIA's driver files before it can open the GPU. On battery, a small helper holds those files open for itself, so Windows tells the app the GPU isn't supported. The app uses the built-in graphics and the GPU never wakes. Nothing on disk is changed.

What was tried first, on a Razer Blade 14 (2021):

- **Windows' "power saving" graphics choice** only changes which GPU an app prefers. An app that opens the NVIDIA GPU anyway still wakes it.
- **Disabling the GPU in Device Manager** used 24 W more than leaving it asleep. Its driver is what lets the power be cut.

With the block on, DirectX 11 and 12, Vulkan and CUDA were all refused and the GPU stayed asleep. OpenCL, and programs that ask Windows for a list of video cards, still wake it.

The helper runs as SYSTEM, because Windows ignores an ordinary program's hold on system files. It takes one yes-or-no from BladeBattery and nothing else. It lets go when you plug in, when an approved app starts, when a screen needs the GPU, and whenever BladeBattery isn't running. It lives in `C:\Program Files\BladeBattery GPU block`, a folder only administrators can change. **Remove the helper** on the Battery saver page deletes it and its scheduled task.

## The pop-ups about apps

Every ten seconds BladeBattery adds up the processor time of each app, all its processes together, and notes which app is in front. It asks only on battery, only when someone's at the laptop, never over a full-screen window, and at most once an hour.

The watts come from your own laptop. For each minute on battery with the GPU asleep it compares the processor's work with the battery's draw. After 45 minutes of that it can say what a busy core costs. Until then it gives a share of a core instead.

If you choose *Close*, the app's windows are asked to close, as if you'd pressed the X, so it can still ask about saving. If it then only carries on out of sight, Windows' Restart Manager asks it to finish, as installers do. Nothing is ever forced.

What it has learnt is in `apps.csv` in the data folder: app names, how busy each usually is in the background, and until when to leave it alone.

## What used power above the base

The base is the average of the quietest tenth of minutes on battery with the GPU asleep: the screen, Wi-Fi, memory and whatever else is always on. Anything above it is divided between programs by how much more processor time each used than in those quiet minutes. What's left goes to the NVIDIA GPU if it was awake, and otherwise to "everything else". The parts are scaled to add up to what the battery's gauge measured. Minutes with the screen off are left out, because the laptop draws less then than it ever could with it on. It's an estimate, and it needs 15 minutes on battery first.

## The battery saver

It copies your current power plan, changes only the copy's battery values, and switches Windows to it. Turning it off switches back and deletes the copy. If you, or your laptop maker's software, choose another plan, BladeBattery takes that as "off" and doesn't fight it. Power settings you change in Windows while the saver is on are carried over to your own plan.

Screen brightness is the exception. Windows keeps it as it is when you plug in or unplug, by copying it from one setting to the other. So the saver dims the screen each time you unplug, remembers what it was, and puts that back when you plug in. If you change it by hand while on battery, it's left alone until you next plug in.

Windows' *Power mode* (Settings > System > Power) has its own processor preference, which can override the saver's. Choose *Best power efficiency* there as well.

On the Ryzen 9 5900HX it was tested on, CPU boost was the only processor limit that did anything. Maximum processor state, maximum frequency and core parking were ignored.

## The HDMI sound fix

When Windows audio opens NVIDIA's HDMI sound device, the whole GPU powers up. It opens it whenever sound devices change. On the test laptop this woke the GPU 3 times out of 3, against 0 out of 3 for the laptop's own sound chip.

The fix turns that device off on battery and on when plugged in. Only an administrator can do that, so pressing the button:

1. asks for permission in the usual Windows prompt
2. puts a small helper program in `C:\Program Files\GpuSnooze`, a folder only administrators can change
3. adds a scheduled task, *GpuSnooze HDMI sound*, which runs the helper as SYSTEM at start-up, on plugging in or out, and on waking

All the helper does is run Windows' own `pnputil` on that one device ([source](../helper/Helper.cs)). It keeps a note of what it turned off, and never turns on a device you had disabled yourself.

Starting the laptop on battery with that device already off left the card's sound controller on, and the whole card powered: 35 W instead of 9 W. So at start-up on battery the helper checks, and if that has happened it turns the device on for a moment and off again.

**Undo** on the Check-up page turns the device back on, then removes the task and the folder.

BladeBattery has to be installed for this fix, not just run from your downloads. It needs Windows 10 version 2004 or later.

## Files

Everything is plain text in `%LOCALAPPDATA%\GpuSnooze`.

| File | What's in it |
|---|---|
| `settings.ini` | your settings |
| `wakes.csv` | every wake: when, how long, its cost, what came before, what was using the GPU |
| `signals.csv` | the counts behind the verdicts |
| `apps.csv` | how busy each app usually is in the background, and what a busy core costs |
| `history.csv` | one line a minute: battery, watts, seconds awake |
| `usage.csv` | one line a minute on battery: watts, and how busy each app was |
| `sleeps.csv` | battery used while asleep |
| `battery-health.csv` | battery wear, once a week |
| `changes.csv` | changes made with the buttons, and their old values |
| `gpusnooze.log` | what BladeBattery itself did |

## Uninstalling

Use *Settings > Apps > Installed apps*, like any other program. It lists what it's about to put back, then asks whether to keep your history. If something can't be put back, it says so instead of leaving quietly. Windows can't delete a program while it's running, so the exe is moved to your temp folder, where Windows clears it out in time.

If you used the keyboard lights, the keyboard goes back to its own colours the next time it rests. Nothing is stored in the keyboard.

## Checking a download

Each release has a `SHA256SUMS.txt`. Compare it with:

```powershell
Get-FileHash .\GpuSnooze.exe
```

To confirm the exe was built by GitHub from this source, use the [GitHub CLI](https://cli.github.com):

```powershell
gh attestation verify GpuSnooze.exe --repo jallkay/GpuSnooze
```
