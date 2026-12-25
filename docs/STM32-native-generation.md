# STM32 独立原生工程生成（C#，不启动 CubeMX）

本生成路径使用已经通过 SECubemx 原生配置校验的 IOC，读取 MCU 实际引脚/复用功能与本地 STM32Cube 固件 SDK，生成 HAL、工程文件、启动文件、时钟及用户代码保护信息。不执行 STM32CubeMX、Java、CLI 脚本或网络服务。库文件来源于用户安装的 SDK，应用安装包不附带这些 SDK。

## 当前经构建验收的原生生成配置

| MCU 型号 | GCC/CMake | Keil MDK-ARM 6 | 主 Flash / 主 SRAM |
| --- | --- | --- | --- |
| STM32F103C8Tx | 实际构建 | 实际构建 | 64 KiB / 20 KiB |
| STM32F103RBTx | 实际构建 | 生成配置；尚未单独构建 | 128 KiB / 20 KiB |
| STM32F407VETx | 实际构建 | 生成配置；尚未单独构建 | 512 KiB / 128 KiB |
| STM32F407VGTx | 实际构建 | 实际构建 | 1024 KiB / 128 KiB |
| STM32F407ZGTx | 实际构建 | 生成配置；尚未单独构建 | 1024 KiB / 128 KiB |
| STM32H723VGTx | 实际构建 | 实际构建 | 1024 KiB / 320 KiB AXI SRAM |
| STM32H723ZGTx | 实际构建 | 生成配置；尚未单独构建 | 1024 KiB / 320 KiB AXI SRAM |
| STM32H743VITx | 实际构建 | 生成配置；尚未单独构建 | 2048 KiB / 512 KiB AXI SRAM |
| STM32H743ZITx | 实际构建 | 实际构建 | 2048 KiB / 512 KiB AXI SRAM |

这里“生成配置”表示对应 Keil 设备/内存模板存在，不等于实际编译验收。STM32 全系列器件数据库或时钟树支持范围不等于独立 HAL 工程生成范围。

当前原生生成支持上述 MCU 的：
- 已验证 HSI/HSE、F103 PLL、F407 PLL、H7 单主 PLL/分数 PLL 及规定的总线分频和 Flash 等待周期。H7 生成限制到单核 LDO/Scale1 CPU≤400MHz、HCLK≤200MHz、APB≤100MHz，不擅自生成其它电压/供电及二、三级 PLL 配置。
- GPIO 输入、推挽/开漏输出和模拟模式、初始电平、速度、上下拉和标签；异步 USART/UART 的真实 TX/RX 复用 AF、时钟使能、波特率、字长、停止位、校验，默认 SysTick 时基及标准调试。
- CMake/GCC，与 Keil MDK-ARM + Arm Compiler 6。支持只复制已使用的 HAL 模块或引用本地 SDK。保留源文件和头文件的许可通知。
- 每个项目的已确认 IOC 原文和 .stmx 保存，管理清单、原生 USER CODE 区域再生成保护和未托管文件拒绝。
- F103 冷建原生 SYS 模式已区分：明确的 No Debug（默认虚拟 SYS_VS_ND / NoJTAGConfig）生成 F1 HAL 的 JTAG/SWD 全禁用操作，并在代码、README、生成日志中提醒；明确的 Serial Wire 保留 SWD、仅禁 JTAG。冲突的虚拟/物理调试配置拒绝。参考 ST 官方 [UM1850](https://www.st.com/resource/en/user_manual/um1850-description-of-stm32f1-hal-and-lowlayer-drivers-stmicroelectronics.pdf) GPIOEx SWJ 宏及 [RM0008](https://www.st.com/resource/en/reference_manual/rm0008-stm32f101xx-stm32f102xx-stm32f103xx-stm32f105xx-and-stm32f107xx-advanced-arm-based-32-bit-mcus-stmicroelectronics.pdf) AFIO_MAPR SWJ_CFG。没有连接或烧录 MCU。

对于上述范围以外的 MCU、尚未实现的 SPI/I2C 高级模式、ADC/TIM/FDCAN/DMA/NVIC 自定义中断、LL/中间件、TrustZone/多上下文、非默认 H7 外设时钟、复杂电压/供电/RTC/MCO 配置，以及不一致或未确认的 IOC，明确停止生成，提供错误信息；没有 Java 或其他生成器作为隐蔽后备。之后需补齐对应 HAL 渲染器和真实编译验证。

旧 format-1 F407 兼容工作流保留，新增外设时钟使能和同样的文件保护机制。原先没有生成清单的目录应使用新目录重新生成，再自行迁移应用代码。

## 基础 SPI / I2C 原生扩展

当前对上述 F103、F407、H723/H743 生成配置新增：
- SPI 全双工主机、软件 NSS（由用户 GPIO 控制片选）、真实 SCK/MISO/MOSI AF、时钟极性/相位、分频、位序/数据宽度：F103/F407 8/16 位；H7 4–16 位。没有硬件 NSS、从机、CRC、TI 帧、DMA/中断传输初始化的自动生成。
- I2C 标准/快速主机、7 位寻址、SCL/SDA 开漏、默认无从机地址。F1/F407 使用 ClockSpeed/DutyCycle，固定滤波（自定义滤波拒绝）；H7 使用已确认的 TIMINGR，支持原生 HAL 的模拟/数字滤波，并验证选择的时钟和速度。H7 需要实际 Timing 字段，不捏造时序计算结果。物理 I2C 上升/下降沿、外部上拉、电缆和负载需另行电气验证。
- F1 严格使用已验证默认 AFIO 引脚映射，未实现的重映射拒绝。H7 SPI1/2/3 仅确认主 PLL1Q，SPI6 支持 D3PCLK1；SPI4/5 的历史 XML D2PCLK1 与 HAL D2PCLK2 命名/语义不一致，目前不猜测。H7 I2C 默认已确认 APB 时钟，其他 PLL/内核 Mux 不支持。
- 实际 ARM GNU 14.3.1 构建 F103C8、F407VG、H723VG 的 SPI+I2C 组合，并通过 F407 冷建 NativeEngine→SPI1 Full_Duplex_Master、I2C1 I2C →GenerateAsync →GCC 的完整路径；F407/H723 的 Keil Arm Compiler 6.19 编译均 0 error。测试含用户代码再生成、错误模式、未确认 H7 Timing 与错误内核频率的拒绝。未烧录 MCU。
## G4/G0/L4 初始原生支持

新增三个严格限定的器件：

| MCU | 内核 | 主 Flash / 连续 SRAM | 已实测 |
| --- | --- | --- | --- |
| STM32G474RETx | Cortex-M4F | 512 KiB / 128 KiB（CCM 的系统地址别名） | GNU ARM 14.3.1 链接 |
| STM32G071RBTx | Cortex-M0+ | 128 KiB / 36 KiB | GNU ARM 14.3.1 链接 |
| STM32L476RGTx | Cortex-M4F | 1024 KiB / 96 KiB SRAM1（不含独立 SRAM2） | GNU ARM 14.3.1 链接 |

具体型号、CMSIS 编译宏、CPU/FPU 及 Flash/SRAM 取自现有 Keil STM32G4xx/G0xx/L4xx DFP PDSC 中对应器件的 compile、processor 和 memory 节点及 ST 官方数据手册：[G474RE](https://www.st.com/resource/en/datasheet/stm32g474re.pdf)、[G071RB](https://www.st.com/resource/en/datasheet/stm32g071rb.pdf)、[L476RG](https://www.st.com/resource/en/datasheet/stm32l476rg.pdf)。本阶段不以家族名猜测其他封装/密度；需后续逐个建立可审计的器件和 HAL 配置。

使用 ST 官方 CubeG4 v1.6.2、CubeG0 v1.6.2、CubeL4 v1.18.2 本地 SDK 真正冷建、GPIO PB0、USART1 异步、原生生成、CMake/Ninja/GCC 链接，45 项断言。G4 生成官方默认 UCPD dead-battery 禁用动作；G0 Cortex-M0+ 使用 2 位 NVIC 优先级及独立 HSI 分频、单 APB；L476 使用 MSI 4 MHz、实际该器件的 UART 布局。只接受经实际 readback 核实的内部默认 HSI/MSI 时钟及总线分频，电压 Scale1、Flash 延迟0，UART 默认 kernel clock。尚未实现/验收现代三系列 PLL、外部时钟、I2C、ADC、DMA 等额外组合；不允许把旧系列的 HAL 参数猜填到这些器件。现代三款暂仅允许 GCC/CMake，Keil 要待专项实际编译验收后才开放。

这三个型号可在 CMake/GCC 工程中同时启用 GPIO、USART1 异步与 SPI1 全双工主机（软件 NSS，不生成片选控制）。选择 `SPI1 → Full_Duplex_Master`，在参数页选择 `BaudRatePrescaler` 和 `CLKPhase`，生成代码会使用对应值。G474、L476 的 SPI1 挂 APB2，G071 挂单 APB；默认源分别为 HSI 16 MHz、MSI 4 MHz、HSI 16 MHz。三种实际生成工程均由 ARM GNU 14.3.1 编译链接，本轮核对 77 项。G071 默认 PA11/PA12 即使焊盘标签包含方括号别名也可使用，启用 SYSCFG 引脚重映射仍会明确拒绝。未验证硬件通信；SPI 从机、硬件 NSS、现代系列 I2C、DMA/IRQ、PLL 工程生成和 Keil 不在本轮范围内。

独立现代系列验证（需用户安装官方 SDK；不会联网下载 SDK）：
~~~powershell
dotnet run --project tests/ESP32CubeMX.NativeModernSmoke -c Release -- D:\SDK-root D:\new-modern-test-output
~~~
生成项目按各自 README/CMake 工具链进行离线实际编译。不启动 Java、不连接目标板、不烧录。

## 验证

使用安装好的 STM32Cube 固件和本地官方数据：

~~~powershell
dotnet run --project tests/ESP32CubeMX.NativeGenerationSmoke -c Release -- D:\some-new-test-output
~~~

该独立测试不调用 Java。构建输出可使用各目录 README 的 CMake 或 Keil 说明，测试程序不烧录、不与板卡通信。已验证构建环境：ARM GNU 14.3.1、Ninja、Keil Arm Compiler 6.19。个别编译器会报告所用官方 HAL 的转换/填充或裸机 libc/linker 警告；不声称零警告。未实板运行，不能等同于具体 PCB/时钟硬件的功能验证。
