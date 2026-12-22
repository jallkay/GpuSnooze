# Contributing

**Trying it on your laptop is the most useful thing you can do.** It's only been tested on one. Please open an issue saying what happened, good or bad, using *Settings > Copy a report for a bug*. Read the report before you post it.

## Code

`powershell -ExecutionPolicy Bypass -File build.ps1` builds it and runs the tests. There's nothing to install. `bin\tests.exe --plans` also tries the power plan code on two unused plans, and deletes them afterwards. GitHub also runs `tests/install-test.ps1` on every change: it installs, updates and uninstalls the app on a throwaway PC. It won't run on yours.

- It has to compile with the C# compiler that comes with Windows, which means C# 5: no `$"..."`, `?.`, `nameof` or `out var`.
- **Never wake the GPU.** No NVML, NVAPI, `nvidia-smi` or DirectX device creation.
- **Never change anything the user didn't press a button for**, and record the old value first so it can be undone.
- No network connections.
- Admin rights only through the fixed jobs in `src/Admin.cs`. If you change `helper/Helper.cs` or `src/Hdmi.cs`, raise `Admin.HelperVersion`, so people who already use the fix are offered the new helper.
- If you claim an effect in the check-up, say whether it was measured or only reported.
- Put logic that doesn't need Windows where `tests/Tests.cs` can reach it.

## Adding a Razer keyboard

Only laptops someone has tested are switched on, in `KeyLights.Tested` in `src/Razer.cs`. To add one, check its product id and transaction id against [OpenRazer](https://github.com/openrazer/openrazer), test reading before writing, and say in the pull request what you tested and on which model. Commands that store anything in the keyboard's flash memory won't be accepted.

## Pictures

`bin\tests.exe --pictures docs\images` redraws them from made-up data. Don't use pictures of your own laptop: they can show more than you'd expect.
