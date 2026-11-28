# Production tools in T-Rex

Open **Tools > Production tools** to discover the native executables. T-Rex reuses an existing detected installation. On Windows x64, verified portable OpenSCAD, Blender and FreeCAD releases can be installed from Tools or the Team checklist. The Download Manager shows the release, verification and extraction under one product job. Use the card to remove a T-Rex-managed installation. External installations are managed by their vendor.

Open a project and select **Offer to agents in this project** for each tool you want to make available. Select a Production Team and submit a Build request. T-Rex supplies the detected executable and workflow to agents that can read and write the project and run commands, subject to the existing request approval. The selected Team narrows which production tools are offered. These settings authorize T-Rex to recommend a local executable. They do not create an operating-system sandbox for native scripts.

The six Production Teams provide editable output formats, roles, review gates and handoff fields. Keep source and exports separate. For CAD-to-video work, save editable CAD, verify units, exchange a mesh or STEP file as appropriate, save the Blender scene, render, then verify the encoded video with ffprobe. Use **Files > Preview** for interactive STL wireframe inspection and **Save copy** to export a copy. Open other native formats in the originating application.

## License and integration scope

- [OpenSCAD](https://openscad.org/downloads.html) is GPL-2.0-or-later. [Blender](https://www.blender.org/about/license/) is GPL-3.0-or-later. [FreeCAD](https://www.freecad.org/downloads.php), [GIMP](https://www.gimp.org/downloads/), and [Inkscape](https://inkscape.org/release/) retain their upstream software and dependency notices. [FFmpeg](https://ffmpeg.org/legal.html) may be LGPL or GPL depending on the build.

The CLI can install a reviewed release without downloading it again. Use `trex production-tools install <id> --archive <path>`. T-Rex checks the exact size and checksum against the bundled pin before extraction. For offline FreeCAD setup, place the pinned `7zr-26.05.exe` decoder next to the archive.
