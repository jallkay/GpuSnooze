# The guide: longer battery life on an NVIDIA laptop, by hand

Most of what BladeBattery helps with, without BladeBattery. Do one step at a time, and check whether it helped before moving on.

## 1. See whether the GPU is asleep

Unplug, close everything, wait a minute, then paste this into PowerShell. It doesn't wake the GPU.

```powershell
Get-PnpDevice -Class Display | Where-Object InstanceId -like 'PCI\VEN_10DE*' | ForEach-Object { $d = (Get-PnpDeviceProperty -InstanceId $_.InstanceId -KeyName DEVPKEY_Device_PowerData).Data; "{0}: {1}" -f $_.FriendlyName, $(if ($d[4] -eq 1) {'awake'} else {'asleep'}) }
```

**Don't use `nvidia-smi` for this.** It wakes the GPU, so it always says it's awake.

- **Always awake:** something is holding it. Go to step 2.
- **Asleep now, but the battery still drains fast:** it may be waking for a few seconds at a time. Run the command every few seconds for a while, or let BladeBattery watch.
- **Always asleep:** the GPU isn't your problem. Go to step 7.

## 2. Check what your screen is plugged into

A screen on the NVIDIA GPU keeps it awake.

- **External monitors:** the HDMI port often belongs to the NVIDIA GPU. A USB-C port may not. Try the other one.
- **The laptop's own screen:** newer laptops can switch it over. Look for *Optimus*, *hybrid* or *iGPU* in the maker's software, or in the NVIDIA Control Panel under *Manage Display Mode*.

## 3. Stop launchers starting with Windows

Steam and Epic held the GPU awake all the time on the test laptop, at about 11 W.

*Settings > Apps > Startup*: turn off Steam, Epic, and any other launcher or overlay. You can still open them when you want them. Quit them properly afterwards; closing the window usually leaves them in the tray.

## 4. Remove the NVIDIA App, if you don't use it

Its background service woke the GPU every 30 to 60 seconds on the test laptop.

*Settings > Apps > Installed apps*: uninstall **NVIDIA App** (or GeForce Experience). **Leave the graphics driver, PhysX and the rest.** You'll lose its overlay, recording and automatic driver updates, so check for drivers yourself now and then.

## 5. Turn off NVIDIA's HDMI sound

If connecting Bluetooth headphones wakes the GPU, this is probably why.

*Device Manager > Sound, video and game controllers*: right-click **NVIDIA High Definition Audio**, then **Disable device**. To undo it, choose **Enable device**.

If you later start the laptop on battery with it disabled, plug in for 15 seconds. Otherwise part of the card can stay powered, which used 35 W instead of 9 W on the test laptop.

You'll lose sound through the NVIDIA HDMI port. The picture still works. Don't disable your laptop's own sound (usually Realtek).

## 6. Close anything that reads the GPU

HWiNFO, GPU-Z, MSI Afterburner, fan-control tools and some widgets ask the GPU for its temperature every second or two. Close them on battery. HWiNFO has a setting that leaves sleeping GPUs alone.

## 7. Cut the rest of the drain

**Refresh rate.** *Settings > System > Display > Advanced display*: choose 60 Hz on battery. Some laptops offer *Dynamic*, which does this for you.

**CPU boost.** This makes the laptop slower in heavy work. On a Ryzen 9 5900HX it cost 20% of single-core speed; on some processors it costs more. It changes battery use only:

```powershell
powercfg /setdcvalueindex scheme_current 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 0; powercfg /setactive scheme_current
```

Write down your current value first, so you can put it back. It's the *Current DC* line here:

```powershell
powercfg /qh scheme_current 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7
```

**Brightness.** Usually the biggest single drain in light use. 40% is comfortable indoors.

**Things that keep restarting.** In Task Manager, sort by CPU and watch for a minute. A printer tool on the test laptop started a new process every 30 seconds, all day.

## 8. Check the battery itself

```powershell
powercfg /batteryreport /output "$env:USERPROFILE\battery-report.html"
```

Open the file and compare *Full charge capacity* with *Design capacity*. Under about 80%, a new battery will do more than any setting.

## 9. Measure, don't guess

Note the percentage, use the laptop normally for an hour on battery, and note it again. Change one thing. Repeat. Judge it on an hour or more: a few minutes of watching the battery percentage tells you very little.
