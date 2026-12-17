# Visual recognition: review of related projects (2026-12-02)

Facts below were read from the projects' GitHub pages on 2026-12-02. No code from these projects was copied into
LinuXSplit; only general, well-known techniques are compared.

| Project | Licence | Language / platforms | Comparison methods | Notes |
|---|---|---|---|---|
| [AutoSplit](https://github.com/Toufool/AutoSplit) | GPL-3.0 | Python; Windows 10/11, Linux (Ubuntu 24.04+, **Wayland not supported**), limited Wine | L2 norm, histograms, perceptual hash (per image or global); masks by transparent pixels; experimental OCR via Tesseract | Capture: Windows Graphics Capture, BitBlt, Desktop Duplication; X11/Scrot on Linux; video capture devices everywhere. Split images are configured by file-name flags (threshold, pause, delay, loops, "split when below"); profiles in TOML. |
| [Pilgrim Autosplitter](https://github.com/pilgrimtabby/pilgrim-autosplitter) | MIT | Python (PyQt5); Windows, macOS, Linux (Linux must run as root for hotkeys) | not stated on the page | Uses screenshots taken in the app to trigger splits. |
| [OpenCV](https://github.com/opencv/opencv) | Apache-2.0 | C++ | general computer vision | .NET wrapper [OpenCvSharp](https://github.com/shimat/opencvsharp) (Apache-2.0); its full Linux package statically links FFmpeg (LGPL-2.1) and Tesseract. |

## Conclusions for LinuXSplit

- **No OpenCV dependency.** LinuXSplit needs region crops, area resampling, per-pixel differences, histograms,
  HSV conversion and brightness statistics. These are a few hundred lines of portable C#. OpenCvSharp would add a
  large native package per platform, plus its bundled FFmpeg and Tesseract builds, for no practical gain. This can be
  revisited if feature matching (rotation or scale-invariant search) is ever needed.
- **Methods.** Our pixel comparison (mean absolute difference, compared at 96, 48 and 24 px) corresponds to AutoSplit's L2 approach.
  Phase 10 adds a **colour histogram** method as a second option, which tolerates small misalignment and emulator filters.
  Perceptual hashing is not added: AutoSplit itself advises against it with masks, and the pyramid already covers
  scaling.
- **Masks by transparency**, as in AutoSplit, are supported (transparent reference pixels are ignored), as well as separate
  mask images.
- **Configuration.** LinuXSplit keeps rules in versioned JSON with a graphical editor instead of file-name flags.
  Thresholds, delays, pauses and "below threshold" (NOT) map onto rule fields.
- **Wayland.** AutoSplit does not support Wayland; LinuXSplit uses the XDG Desktop Portal with PipeWire.
- **OCR.** Both AutoSplit and LinuXSplit call a locally installed Tesseract; LinuXSplit runs it as a separate process
  and does not link it.
- **Licensing.** AutoSplit is GPL-3.0, so its code must not be copied into LinuXSplit. Pilgrim (MIT) and OpenCV (Apache-2.0) would be
  compatible, but neither is used.
