## v0.7.0

- 大幅增强嘉立创EDA原理图识别，支持具体 ESP32-S3 WROOM-1、WROOM-1U、WROOM-2 订货型号和内置 Flash、PSRAM 规格。通过网络标签、器件管脚及连接关系识别多组 UART、I²C、SPI、USB、32.768 kHz 晶振、405x 模拟选择器、按键、LED 极性和 ADC。
- 原理图导入与增量同步预览新增 AI 辅助识别，可使用设置中的兼容 API 服务分析复杂电路，建议经过芯片能力和工程校验后供用户确认。未知用途的网络保留待确认状态，批量更新保护锁定引脚与手动配置。
- GPIO 封装图、物理引脚表和工程报告增加 IO MUX、GPIO Matrix、固定及驱动路由信息。自动分配优先使用原生路由。
- 新增 UART FIFO 缓冲、SPI 无 DMA 最大传输、RMT 同组中断和 DMA 通道、GDMA 需求联合检查，优化 RMT 初始化顺序和 LEDC 共享定时器生成。
- 生成的 C 配置文件和主程序支持 USER CODE 区块合并，检查标记完整性并保护已修改文件。网络标签可生成 GPIO 宏，便于在主程序引用。
- ESP-IDF 组件管理新增离线精选、官方 Registry 在线查询、目标筛选和可选版本列表；硬件数据库增加官方源码链接、来源版本和 SHA-256 校验值。
- 配套嘉立创EDA专业版插件升级至 **ESP32CubeMX Connector v0.2.0**，读取真实原理图 UUID 并检查同步期间的工程切换。

安装包 `ESP32CubeMX-Setup.exe` 与插件 `esp32cubemx-connector_v0.2.0.eext` 均随本次发布提供。AI 建议与硬件不能直接确定的业务参数仍需核对，实际 DMA 通道与中断由 ESP-IDF 驱动分配。
