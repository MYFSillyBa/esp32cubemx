# Hardware database sources

The embedded data includes SoC capability definitions, GPIO directions, ADC and touch mappings, matrix index names, IOMUX function names, and a list of clock sources. The importer uses ESP-IDF v5.5.4 for the established target families and v6.1.1 for ESP32-S31, H4 and H21. See `sources.json` and the per-file SHA-256 values in `soc.json`.

The package data is derived from the [Espressif KiCad library](https://github.com/espressif/kicad-libraries/tree/d5b68fd9269c639b3a60681e00b91df33b4db4a3), licensed under CC-BY-SA 4.0 with the KiCad electronic design exception. Where a library symbol omits a pad, its function is marked unknown. Multiple land areas sharing a pin number are retained. `variants.json` records verified ordering codes with a shared physical layout and the integrated memory capacity from the [Espressif product portfolio](https://www.espressif.com/en/products/socs/).

The H4 and H21 preview packages use the manufacturer's published PADS ASC QFN56 and QFN36 land patterns. Editable pin mappings remain unavailable until the pin function tables are verified.

Run the importer from the repository root using Node.js. Arguments point to the SoC folders of ESP-IDF v5.5.4 and v6.1.1 and a checked-out Espressif KiCad library. The ordering-code records are reviewed separately.

```powershell
node scripts/Import-HardwareDatabase.mjs <idf-5.5.4-components-soc> <idf-6.1.1-components-soc> <espressif-kicad-libraries>
```

The hardware database is independent from driver generation eligibility. Unsupported or incomplete driver configurations are surfaced by the peripheral catalog and validation rules.
