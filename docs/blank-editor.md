# Untitled editor verification

`POTATO_PROBE=blank` opens the editor directly without loading a chart. With Virtual Tiles on, it checks the ten steps plus the start tile, adds a tile, and saves the document for the first time. With Virtual Tiles off, it checks the stock floor list.

The Linux Release build passed the enabled probe under Xvfb on OpenGL Core (Mesa llvmpipe) and Vulkan. Windows (D3D11/Vulkan) and macOS (Metal) were neither built nor run. No shaders changed.
