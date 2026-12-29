# Specialized passes from PR 21

`BuildPortable.py` uses Unity 6000.3.25f1 and `PackSpecial.py` to build the same
27 filter combinations, zero-radius movie blur, motion blur and 22 decoration
variants for OpenGL Core, Vulkan, Direct3D 11 and Metal. The existing GL packs
still supply the general shaders. Run the player probe `decogpu45` to check
that each decoration group and the specialized filter path actually loaded.

Linux tests used an isolated player with `-force-glcore` and `-force-vulkan`.
The launcher skipped the unused private chart and selected the requested API.
The filter-chain comparison counts RGB and reports alpha separately. Its RGB
check alone does not establish identical alpha or equal frame times.

Both runs passed `decogpu45`, including all 22 decoration variants, 27/27
filter combinations, 2,000 randomized chains with zero RGB mismatches and
400 occlusion frames matching stock. Both reported alpha differences.
OpenGL Core skipped 3,480 of 11,678 filter passes and Vulkan skipped 3,459.
These counts include idle filters and are not a speedup measurement.

The zero-radius movie blur passed on OpenGL Core only. Vulkan used the
optimized motion-blur neighbour pass with stock accumulation. OpenGL Core
kept stock motion blur. Both rejected the full motion-blur replacement.

Windows Direct3D 11, Windows Vulkan and macOS Metal were compiled only. Their
driver self-tests and performance still need verification on those systems.

The managed suite without Seedbean and Quartz fails the zero-allocation pose
check (73,904 bytes). A clean export of `d117698` reproduces the same count.
