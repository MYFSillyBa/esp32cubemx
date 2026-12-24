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

对于上述范围以外的 MCU、SPI/I2C/ADC/TIM/FDCAN/DMA/NVIC 自定义中断、LL/中间件、TrustZone/多上下文、非默认 H7 外设时钟、复杂电压/供电/RTC/MCO 配置，以及不一致或未确认的 IOC，明确停止生成，提供错误信息；没有 Java 或其他生成器作为隐蔽后备。之后需补齐对应 HAL 渲染器和真实编译验证。

旧 format-1 F407 兼容工作流保留，新增外设时钟使能和同样的文件保护机制。原先没有生成清单的目录应使用新目录重新生成，再自行迁移应用代码。

## 验证

使用安装好的 STM32Cube 固件和本地官方数据：

~~~powershell
dotnet run --project tests/ESP32CubeMX.NativeGenerationSmoke -c Release -- D:\some-new-test-output
~~~

该独立测试不调用 Java。构建输出可使用各目录 README 的 CMake 或 Keil 说明，测试程序不烧录、不与板卡通信。已验证构建环境：ARM GNU 14.3.1、Ninja、Keil Arm Compiler 6.19。个别编译器会报告所用官方 HAL 的转换/填充或裸机 libc/linker 警告；不声称零警告。未实板运行，不能等同于具体 PCB/时钟硬件的功能验证。
