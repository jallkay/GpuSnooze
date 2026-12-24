# Security

Please report security problems privately, with *Report a vulnerability* on this repository's Security tab, not in a public issue.

The parts that matter most are `src/Admin.cs`, the only code in the app that runs with admin rights, and `helper/Helper.cs` with `src/Hdmi.cs` and `src/Block.cs`, which two scheduled tasks run as SYSTEM. Anything that lets an ordinary user or program change what those tasks run is a serious bug.

Only the latest release gets fixes.
