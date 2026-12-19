## v0.1.0

- 创建桌面配置工作台，支持 ESP-IDF 5.5.4 十个正式 SoC 目标。
- 增加十二种真实芯片封装、五种 WROOM 模组引脚图，按官方尺寸和焊盘间距绘制，支持联动外设参数、缩放拖动及物理引脚 CSV 导出。
- 支持基础 GPIO、UART、I²C、SPI、ADC、LEDC、GPTimer 配置和引脚冲突检查。
- 支持 CPU 频率、Flash 分区、FreeRTOS 任务、Wi-Fi/BLE 基础初始化及附加 Kconfig 配置。
- 生成标准 ESP-IDF 工程并保护已创建的业务代码，供外部开发环境打开。
- 接入 GitHub / Gitee 更新检查、下载校验与下次启动安装流程。
