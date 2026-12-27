# Potato 9de6d8c — Linux verification

Release build and full `tests/run.sh` passed with Seedbean and Quartz. A temporary game directory linked the archived Sapphire DLL because the live installation lacked it. Mono reported a runtime/library mismatch.

The initial isolated player ran from `~/.cache`, which `PlayerCheck.Load` rejects. The launcher now creates its copy under `/tmp`. Both Xvfb runs from `/tmp/opencode` logged `VT31 loaded`. The `decogpu45` probe stopped at the `Overlay46` text check on both `-force-glcore` (Mesa, preferred width 707) and `-force-vulkan` (preferred width 689). The remaining GPU checks are unverified.

Windows (D3D11/Vulkan) and macOS (Metal) were neither built nor run. No shader sources changed.

## Dynamic overlay width follow-up

Release built with no warnings. The Linux Xvfb `decogpu45` runs passed the overlay checks with `-force-glcore` and `-force-vulkan`, including expansion and return to 680 px. Both recorded 12 writes in three seconds and zero allocations in 2,000 idle updates.

Vulkan passed the full probe. OpenGL Core (Mesa 26.3.3) skipped fused filter pairs and later failed the decoration comparison: 11 pixels differed from stock across 48 frames, maximum channel difference 1, zero differences from v4.4. The cause remains unverified.
