## v0.4.0

- 继续完善 13 个 ESP32 SoC 系列数据库，导入官方 RTC IO、固定 SDIO / 模拟比较器 / RMII 信号及时钟源资料，改进自动分配时的 IOMUX 优先级和动态外设信号约束。
- 新增模拟比较器、SDIO 从机、RMII Ethernet、USB Device CDC ACM、Thread 和 Zigbee HA On/Off 初始化配置，关联所需 SDK 组件和分区模板。
- 新增 ULP/LP Core 协处理器子工程、LP UART/I²C、RTC GPIO、Deep Sleep GPIO 与 ULP 唤醒等低功耗配置，生成可保留的低功耗用户代码。
- 新增 DVP Camera、MIPI CSI/DSI、ISP、H.264 硬件编码初始化模板及 MIPI LDO 供电配置，提供控制器句柄供具体面板和传感器的业务代码使用。
- 支持外设时钟源选择，增加 ADC、I²S、RMT 等 DMA 缓冲参数、GPIO 中断优先级、FreeRTOS 软件定时器、看门狗配置及 DMA/中断资源页和工程报告。
- 保留 Windows 桌面快捷方式与安装后启动选项，支持 GitHub/Gitee 自动更新。

本版本为分阶段完善版本。H4 / H21 的具体物理引脚功能待官方资料核实，部分专用外设仍待开放生成。外部 PHY、图像传感器、面板及无线协议应用需结合具体硬件和业务逻辑继续开发，额外 SDK 版本与实机功能仍需验证。

本轮冒烟测试通过 251 项检查，并使用 ESP-IDF v5.5.4 成功编译包含 LP Core、LP UART/I²C、SDIO、Thread、RTC GPIO、FreeRTOS 软件定时器及 GPIO 中断的 ESP32-C6 示例固件。
