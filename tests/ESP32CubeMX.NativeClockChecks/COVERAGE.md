# Native clock evaluation coverage

This is a data-only default-state coverage check, not hardware validation or a claim that every optional peripheral or inverse target is supported. No vendor executable is started. The installed MCU XML catalog contains 2781 part entries partitioned into 65 clock templates; the table uses one representative from each. Counts are graph nodes and output nodes, not distinct RCC parameter names.

## Inverse target and electrical-constraint regression

An additional \`--targets target-report.json\` sweep exercises 76 requested frequencies on 20 representative devices (and reports the missing generic MP2 main-target entry without guessing a writable domain). 70 requests succeeded with exact native recomputation; six refused for the documented scope: F103 72MHz without an enabled external source; H723 550MHz requiring the confirmed physical CPU_FREQ_BOOST option byte; WBA23 100MHz beyond the actual product limit; and three N6 protected-domain requests. No protected hardware fields are written.

The separate assertions cover F103 64MHz Flash wait states, F446 180MHz overdrive and low-supply rejection, H743 revision-Y refusal of 480MHz, G474 170MHz BOOST, H723 520MHz VOS0 and 260MHz HCLK, U575 explicit non-TrustZone 160MHz, WBA23 64/32MHz bus divider from same-version official schema, and F407 168MHz with an existing active USB clock held at exactly 48MHz by the legal independent PLLQ divider. The actual desktop Enter-path and persistence regression still passes. This is software constraint verification against documented data, not physical on-board validation.

WBA2 prefix evidence: ST STM32CubeWBA NUCLEO-WBA25CE1 UART_Printf example IOC with DB.6.0.170 and the same RCC profile, plus official WBAX HAL RCC divider declarations. Existing explicit old-format divider selections are retained. New secure and wide composite fields are not opened by this change.

## Full catalog and historical evidence

Latest all-entry default sweep: 2,781 entries; 272,988 graph nodes, 272,592 calculated; 108,632 output nodes, 108,412 calculated; 220 output nodes proved inapplicable by actual device IP lists (184 L0 USB/RNG and 36 F0 USB); zero applicable output nodes unresolved. All device models loaded, zero evaluator exceptions (12.15 s on the Windows development workstation). The final WB SAI selector default is verified from ST RM0434 Rev 16 section 6.4.29 (CCIPR reset and SAI1SEL) and official WB HAL naming; only the missing legacy default is translated. A calculated display frequency alone is not proof an optional peripheral is enabled or that an arbitrary frequency assignment is electrically legal.

Separately, 65 saved official initialization IOC witnesses, one per graph template, were replayed **from their raw input controls**: 1,878/1,878 direct numeric frequency fields agreed within 1 Hz, no mismatches or missing fields. This comparison used InspectFields, not returned IOC strings, so it could not pass by retaining archived derived frequencies. The witnesses were created before the no-Java requirement; the replay never starts the vendor engine.

Reproduce: \`dotnet run --project tests/ESP32CubeMX.NativeClockChecks -c Release -- --catalog all-parts.json\`; for independent historical evidence run with \`--witness <directory-of-authorized-historical-ioc-files> witness.json\`. Also \`--coverage coverage.json\` lists missing nodes/outputs by template. These diagnostics do not test every inverse target, all legal peripheral modes, secure domains, or generated firmware.

The following table is the earlier 65-template baseline (before deep corrections); use the reproduction commands for current detailed totals.

| Template | Representative | Catalog parts | Computed / nodes | Computed / outputs |
|---|---|---:|---:|---:|
| STM32C0 | STM32C011D6Yx | 19 | 39/41 | 16/17 |
| STM32C0_128 | STM32C071C8Tx | 30 | 42/44 | 17/18 |
| STM32C0_64 | STM32C051C6Tx | 44 | 39/41 | 16/17 |
| STM32F0 | STM32F030C6Tx | 91 | 39/40 | 16/17 |
| STM32F091 | STM32F030CCTx | 20 | 38/38 | 16/16 |
| STM32F100 | STM32F100C4Tx | 23 | 35/35 | 15/15 |
| STM32F102 | STM32F101C4Tx | 89 | 35/35 | 15/15 |
| STM32F105 | STM32F105R8Tx | 13 | 49/54 | 22/23 |
| STM32F2_F205-F207-F215-F217 | STM32F205RBTx | 47 | 42/42 | 16/16 |
| STM32F3 | STM32F301C6Tx | 58 | 65/68 | 28/30 |
| STM32F303 | STM32F302RDTx | 18 | 75/75 | 34/34 |
| STM32F373 | STM32F373C8Tx | 17 | 53/53 | 24/24 |
| STM32F410 | STM32F410C8Tx | 10 | 43/45 | 17/18 |
| STM32F411 | STM32F411CCUx | 10 | 43/43 | 16/16 |
| STM32F412 | STM32F412CEUx | 16 | 48/62 | 20/25 |
| STM32F413 | STM32F413CGUx | 21 | 57/72 | 25/30 |
| STM32F446 | STM32F446MCYx | 12 | 70/70 | 25/25 |
| STM32F4_F401 | STM32F401CBUx | 21 | 41/41 | 15/15 |
| STM32F4_F405-F407-F415-F417 | STM32F405OEYx | 25 | 42/42 | 16/16 |
| STM32F4_F427-F437 | STM32F427AGHx | 56 | 54/54 | 19/19 |
| STM32F4_F469-F479 | STM32F469AEHx | 40 | 72/72 | 25/25 |
| STM32F7 | STM32F750N8Hx | 37 | 93/93 | 39/39 |
| STM32F722 | STM32F730I8Kx | 39 | 84/84 | 35/35 |
| STM32F777 | STM32F765BGTx | 49 | 100/100 | 42/42 |
| STM32G0 | STM32G050C6Tx | 71 | 43/45 | 18/19 |
| STM32G0-512 | STM32G0B0CETx | 76 | 56/60 | 24/26 |
| STM32G0_64 | STM32G030C6Tx | 41 | 40/42 | 17/18 |
| STM32G4 | STM32G471CCTx | 97 | 74/76 | 35/36 |
| STM32G4-479 | STM32G411CCTx | 31 | 72/74 | 34/35 |
| STM32G454 | STM32G411C6Tx | 54 | 67/69 | 31/32 |
| STM32H5 | STM32H562AIIx | 49 | 154/154 | 66/66 |
| STM32H5_128 | STM32H503CBTx | 5 | 94/94 | 39/39 |
| STM32H5_4M | STM32H5E4AJIx | 45 | 174/178 | 73/75 |
| STM32H5_512 | STM32H523CCTx | 23 | 124/124 | 51/51 |
| STM32H7 | STM32H742AGIx | 74 | 130/130 | 58/58 |
| STM32H723 | STM32H723VEHx | 42 | 127/129 | 56/57 |
| STM32H7AB | STM32H7A3AGIxQ | 50 | 127/131 | 58/60 |
| STM32H7RS | STM32H7R3A8Ix | 34 | 151/151 | 66/66 |
| STM32L0 | STM32L010C6Tx | 179 | 45/48 | 20/22 |
| STM32L1 | STM32L100C6Ux | 132 | 37/37 | 17/17 |
| STM32L4 | STM32L471QEIx | 42 | 85/90 | 38/41 |
| STM32L43 | STM32L431CBTx | 43 | 74/76 | 33/34 |
| STM32L46 | STM32L451CCUx | 36 | 78/80 | 35/36 |
| STM32L4RS | STM32L4P5AGIx | 82 | 103/103 | 46/46 |
| STM32L4x2 | STM32L412C8Tx | 26 | 62/62 | 29/29 |
| STM32L4x6 | STM32L496AEIx | 31 | 89/93 | 40/42 |
| STM32L5 | STM32L552CCTx | 38 | 85/101 | 36/44 |
| STM32MP | STM32MP151AAAx | 48 | 180/181 | 77/77 |
| STM32MP13 | STM32MP131AAEx | 36 | 162/162 | 69/69 |
| STM32MP2 | STM32MP231AAJx | 100 | 293/374 | 79/97 |
| STM32MP21 | STM32MP211AALx | 48 | 243/324 | 65/84 |
| STM32N6 | STM32N645A0HxQ | 28 | 152/236 | 67/93 |
| STM32U0_256 | STM32U073C8Tx | 32 | 68/70 | 30/31 |
| STM32U0_64 | STM32U031C6Tx | 16 | 63/64 | 27/28 |
| STM32U3 | STM32U375CETx | 93 | 86/97 | 38/43 |
| STM32U5 | STM32U575AGIx | 94 | 116/124 | 48/52 |
| STM32U5_9_A | STM32U595ZJTx | 68 | 125/133 | 51/55 |
| STM32W | STM32WB30CEUxA | 18 | 69/74 | 29/31 |
| STM32WB0 | STM32WB05KZVx | 10 | 41/41 | 13/13 |
| STM32WB1 | STM32WB10CCUx | 5 | 69/71 | 29/30 |
| STM32WBA | STM32WBA50KGUx | 16 | 60/68 | 24/28 |
| STM32WBA2 | STM32WBA23CEUx | 4 | 69/77 | 29/33 |
| STM32WBA6 | STM32WBA62CGUx | 19 | 86/95 | 35/39 |
| STM32WL | STM32WL54CCUx | 18 | 73/75 | 33/34 |
| STM32WL33 | STM32WL3RK8Vx | 22 | 36/36 | 10/10 |
