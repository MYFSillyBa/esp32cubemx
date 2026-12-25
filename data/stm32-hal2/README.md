# STM32 HAL2 device data provenance

These are the original public STMicroelectronics Device Family Pack
static descriptors and CMSIS-PACK identity metadata, included under their
BSD-3-Clause licenses. Each upstream LICENSE.md, copyright notice, JSON
and PDSC is retained unmodified. Pinned Git source revisions and SHA-256
of every imported upstream file are recorded in source-manifest.json.

The data directories contain no CubeMX2 executable, runtime, Java
archive, HAL SDK, debugger program, flash algorithm or copied firmware.
The PDSC may refer to development-kit files not present here; this is
a **device data catalog**, not an installable complete device pack.

The application interprets these static descriptors with its own
HAL2-specific implementation. The ST product names identify the data
source and target devices; they do not imply endorsement or that every
mode, clock constraint, pin-sharing condition or firmware generator has
been implemented. In particular unavailable operations must remain
read-only/rejected.

The source-manifest and each upstream license remain distributed with
both the source tree and binary application.
