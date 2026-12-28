The blank editor probe checks a half-transparent error meter image across a Unity UI mesh rebuild.
Before the fix, Linux OpenGL Core produced vertex alpha 128 with renderer alpha 0.5 (effective alpha 64).
The fixed Release build passed on Linux OpenGL Core and Vulkan. Windows D3D11/Vulkan and macOS Metal remain untested.
Managed tests passed with QuartzFixture=none; the local Sapphire fixture was missing.
