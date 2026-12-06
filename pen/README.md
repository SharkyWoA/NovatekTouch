# Active pen port (work in progress)

This directory builds the user-mode decoder/probe and protocol tests; it is
**not** an installable pen driver. Do not
compile the floating-point decoder into the existing kernel minidriver.
The existing touch HID collection and the default finger-only scan mode are unchanged.

- `ShengPen.hpp`: decode transport-validated NT36532E stylus frames into
  screen coordinates and tilt. Distinguishes ordinary finger frames, pen out
  of range, and pen in range. A position by itself is not contact.
- `pressure_win.cpp`: locate the pen HID collection with a 16-bit input value
  in report 5 on a Focus Pen (`0022:4d80`) or Pro (`0022:5081`). With no
  arguments it only enumerates; `--listen` prints pressure samples until
  disconnected or interrupted. No pairing, keyboard reading, or input injection.
- `../src/NvtProtocol.c` now implements selecting Off/M80p/P81c, bounded
  firmware acknowledgement, rollback on error, and restoring the selected
  profile after scan restart. The control sequence follows protocol facts from
  `ianchb/sm8550-mainline` commit `dad79b2aad08bfda4c18be5e1252d493ca58c5f7`,
  `drivers/input/touchscreen/nt36532e/nt36xxx.c`. The SPI mailbox tests use
  a simulated controller; they do not enable scanning on a real device.
- The two transports are not yet connected to a Windows pen input collection.
  Remaining work includes selecting the mode from a live device session, authenticated frame
  transport, pairing/pressure timing and release handling, installation and
  real pen/finger coexistence tests. Coordinate tests are synthetic.

Build with CMake and a Windows C++20 toolchain (`-A ARM64` for a native
build with Visual Studio's ARM64 tools installed):

```
cmake -S pen -B build-pen -A ARM64
cmake --build build-pen --config Release
ctest --test-dir build-pen -C Release --output-on-failure
```

## Source and licensing

`upstream/nvt_stylus.{hpp,cpp}` are unmodified from `ianchb/xiaomi-sheng-thp`
commit `34046210932d654a4c0df0121ecc31c008f8148c`, `src/`. They retain
their Apache-2.0 notices and `upstream/LICENSE`. The coordinate mapping and
pressure packet format follow the same revision's `xiaomi_sheng_thp.cpp` and
`nvt_focus_pen_pressure.hpp`. No extracted device firmware is included.
