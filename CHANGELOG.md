# Changelog

## 0.16.2

**What used power above the base** now leaves out time with the screen off. The laptop draws less then (about 2 W less on the test laptop), so a long spell with the screen off made the base read too low, and the screen itself showed up under "Everything else". What a busy processor core costs, which the pop-ups use too, is no longer worked out from those minutes either.

Minutes that 0.16.1 recorded with the screen off can't be told apart, so they stay in the base until enough new ones have been added.

## 0.16.1

**GpuSnooze is now called BladeBattery.** Its settings, history and folders stay where they were.

**A battery graph** on the Now page: charge and power draw since you unplugged, or the last time you did. Point at it for the figures at any minute.

**What used power above the base**, on the Now page: the least your laptop draws, and what the rest went on, app by app, with the GPU and Windows' own work alongside. Pointing at the graph also names what stood out in that minute.

**Keep apps off the NVIDIA GPU on battery.** Optional, on the Battery saver page. Apps that try to open it are told it isn't supported, so they use the built-in graphics and the GPU stays asleep. You choose which apps are allowed, and you're asked when you open a game. Needs admin rights once, for a small helper that only works while BladeBattery is running.

**The check-up spots an old Wi-Fi driver**, more than two years old, and opens the right place to get a newer one. Windows Update often doesn't offer it.

**App updates can wait until you plug in.** One tick on the Battery saver page. Updaters such as Zoom's still run, just not on battery. Security software and Windows' own updates aren't affected.

**Chrome's Energy Saver** can come on whenever you're unplugged, not only below 20%. It's in the check-up. Chrome has to restart once for it, so you're asked first, and your windows and tabs come back.

**Two small pop-ups about apps**, on battery only and at most once an hour. Both can be turned off in Settings.

- **"Edge is using a lot of power"**: when an app you're not using has worked hard in the background for ten minutes.
- **"You haven't used these 4 apps for a while"**: apps still running that you haven't used for an hour, if together they cost enough to matter.
- They say roughly what closing would save, worked out from your own laptop's battery once there's enough to go on.
- Nothing closes unless you say so, and nothing is ever forced: an app that asks about saving, or won't close, is left alone.
- Apps playing sound, or using the camera or microphone, count as being used. Security, VPN, syncing, password, remote desktop and laptop makers' apps are never offered for closing.

**The HDMI sound fix no longer keeps the card powered after starting up on battery.** If the laptop was started while unplugged with NVIDIA's HDMI sound already off, the card's sound controller stayed on, and the whole card with it: 35 W instead of 9 W on the test laptop. If you have the fix from 0.9.x, the check-up offers the update. Until then, plugging in for 15 seconds clears it.

**It now watches the whole NVIDIA card, not only the GPU**, and says so if another part of the card is keeping it powered.

**Going to sleep no longer looks like a minute of heavy use.** The last few seconds before a sleep were logged as a whole minute, which put a false peak in the averages. Ones already logged are left out too.

## 0.9.1

Fixes the battery saver's screen brightness. Windows keeps the brightness as it is when you plug in or unplug, and 0.9.0 didn't allow for that.

- The screen dims each time you unplug, and your own brightness comes back when you plug in. In 0.9.0 it could stay dimmed when plugged in, or stay bright on battery.
- Turning the saver off, or uninstalling, no longer leaves the dimmed brightness in your own power plan. If 0.9.0 did that to you, set the brightness by hand once and Windows will keep it.
- The saver never makes the screen brighter than you had it.
- The HDMI sound fix has now been used on a real NVIDIA sound device, switching off on battery and back on when plugged in.

## 0.9.0

First public version. Tested on one laptop (Razer Blade 14, 2021), so it isn't called 1.0 yet.

- Catches every GPU wake and names likely causes
- Check-up with reversible fixes
- Battery saver, and automatic refresh rate
- Battery history, cost per wake, sleep drain and battery wear
- Keyboard lights for the Razer Blade 14 (2021)
