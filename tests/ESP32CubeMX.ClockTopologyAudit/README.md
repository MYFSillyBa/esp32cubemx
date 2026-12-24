# Official STM32 clock topology audit

Run on a machine that has STM32CubeMX installed:

    dotnet run --project tests/ESP32CubeMX.ClockTopologyAudit -c Release -- <temporary-output-directory>

The test enumerates every official device descriptor from the installed database. It separately projects official XML node IDs, coordinates, parameter and lock references, edges, labels, buttons, and artwork counts; the current application's condition evaluator selects relevant variants. Full output includes per-device topology and RCC parameter signatures, context projections, and advisory rows for raw parameter references and edges to condition-filtered or non-node targets. Refers to the installed database only; no official files, pictures or generated project material are included. This does not prove per-device CLI writes, visual pixel parity, or all context/security semantics. The process exits nonzero when a model fails structural checks or the official database is unavailable.

The same executable first checks security locks using real U575/N6/H743 model metadata and exclusively synthetic readback dictionaries (no clock writes or secure-mode changes). To run only this part:

    dotnet run --project tests/ESP32CubeMX.ClockTopologyAudit -c Release -- --locks-only
