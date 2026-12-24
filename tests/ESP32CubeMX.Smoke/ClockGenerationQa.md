# H743 real clock-to-CMake generation verification (opt-in)

This test runs the installed STM32CubeMX engine against a user-provided, already verified `.stmx` fixture and installed STM32CubeH7 package. It creates a unique generation folder under the supplied output directory. It does not modify the input project, download a firmware package, build or flash a target. The fixture and all CubeMX-generated files/logs must stay outside this repository. No vendor fixture or installation is distributed here.

For a reproducible fixture, use STM32H743VIHx and CMake, without pending actions. Configure HSI 64 MHz (DIV1), set PLL1 M=8, N=50, P=2, Q=4, R=8 and fractional numerator=4096, SYSCLK source=PLL, CPU/SYSCLK prescaler=1, HCLK=SYSCLK/2, APB1=HCLK/2, APB2=HCLK/4, APB3/APB4=HCLK/1. Keep the default peripheral clock source selections (USART16 from APB2, USART234578 from APB1, SPI123 from PLL1 Q, SPI45 from APB2). Apply and save the officially confirmed project; the `.stmx` must have an empty action list and its verification fingerprint must match the current revision.

Example (PowerShell, substitute your installed firmware and verified fixture paths):

```powershell
$out = Join-Path $env:TEMP 'esp32-clock-generation-qa'
dotnet run --project tests/ESP32CubeMX.Smoke -c Release -- $out `
  '--clock-generate-official=C:\QA\ClockLinkH7.stmx' `
  '--clock-generate-firmware=C:\STM32Cube_FW\STM32Cube_FW_H7_V1.13.0'
```

Expected: 79 assertions pass. The saved and revalidated IOC agree (input 8 MHz, VCO 404 MHz, PLL1 P/Q/R 202/101/50.5 MHz, SYS/CPU 202 MHz, HCLK 101 MHz, APB1 50.5 MHz, APB2 25.25 MHz, corresponding timer/USART/SPI clocks). The test checks the actual generated application `SystemClock_Config` body, not a simulated source file: HSI divide-by-one, PLL enabled from HSI, M/N/P/Q/R/FRACN exactly as selected, SYS/HCLK/APB divider assignments and HAL configuration calls. It also verifies CMake, exported IOC, generated `.stmx` fingerprint and unchanged source fixture. Logs and generated sources are preserved only in the unique local output directory for diagnosis. The official transaction is time-bounded and requests cancellation if a firmware download is reported; use an already installed package.
