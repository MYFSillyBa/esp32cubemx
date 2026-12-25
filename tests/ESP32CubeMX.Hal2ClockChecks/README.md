# HAL2 descriptor clock checks

This parser operates locally on user-supplied ST HAL2 DFP clock JSON. It does not launch CubeMX/CubeMX2, Java, a driver, or a tool chain. It does not create an IOC or modify existing project configuration.

The supported schema is tree.elements and tree.transitions with schema version 1.x. The electrical topology is parsed from the actual outputTargets and possible_Input connections. The mux default is the exact selector token, not the value index. Divider/multiplier and inline FRACN paths are evaluated from their raw controls. Input/output positions and routing points are retained separately. C# calculations represent **nominal arithmetic candidates**, not active clocks or electrical validation. The original DFP declared and recorded values remain separately available. Enable/set conditions are preserved as uninterpreted data; applicable instances, context requirements, limits, unresolved nodes and contradictory defaults are reported, not guessed. No HAL2 clock edit or HAL2 code generation is authorized by this parser.

Run synthetic and data checks (ordinary C# SDK; optional arguments point at locally available licensed DFPs):

```
dotnet run --project tests/ESP32CubeMX.Hal2ClockChecks -c Release
dotnet run --project tests/ESP32CubeMX.Hal2ClockChecks -c Release -- <dfp-directory> <coverage-output.json>
```

The test enumerates matching clock files only. On the initial ST C5/G5/H7P dataset, 33 clock files were scanned (21 C5, 10 G5, 2 H7P). 3,181 elements include 22 decorations; 3,159 electrical nodes have a nominal calculated frequency (inline fractional nodes carry input frequency, with the multiplier fraction retained separately). All 1,413 editable-value output nodes were calculated, 1,311 agreed with the descriptor defaults to within 1 Hz, 102 differed and were explicitly flagged, 19 nominal bound conflicts and 15 default/value control conflicts were exposed. All system/main/HCLK readouts checked agreed; C5 system 48 MHz, G5 and H7P system 64 MHz. Zero parsing exceptions, structural errors, unresolved outputs, or sampled main-frequency discrepancies. This describes only the supplied clock graphs, not exhaustive physical or configuration support for every part or context. No vendor data is committed by these tests. Actual DFP filenames and diagnostics are written to the optional local coverage output.