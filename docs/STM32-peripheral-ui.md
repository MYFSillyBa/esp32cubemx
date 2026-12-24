# STM32 外设配置界面

左侧分类只负责选择外设实例（可折叠、按实例搜索、按编号自然排序）。中间的 **Mode** 是切换普通外设工作模式的唯一入口。右侧封装图显示实际工程所记录的引脚；批量待处理不等于已经分配。

**参数** 页使用本机的器件描述和模式定义。枚举选择直接提交，数字输入按 Enter 提交、Esc 撤销尚未提交的输入。支持按参数名称、内部字段名、分组和说明搜索，鼠标悬停可查看字段标识、说明、范围及不能编辑的原因。提交操作沿用工程的撤销/重做。筛选、所选参数页和正在编辑的列表位置在刷新后保留。此页不会启动 CubeMX 的图形程序或 Java 来查询控件。

**GPIO** 显示分配到所选实例的物理引脚，可跳转到逐脚设置。**DMA** 按给定芯片的 DMA 描述列出当前外设的请求，不推测缺失的通道；已分配条目可删除并配置高级字段。**NVIC** 按该型号的 NVIC 定义列出对应中断（可含明确共享该中断的实例）。能确定优先级分组/范围时才能选择数值；未知的条件不冒充有效设置。三个页签按需加载。

控件是 SECubemx 自身的 C#/Avalonia 实现，交互参考 [ST 的 UM1718，Pinout & Configuration](https://dev.st.com/stm32cube-docs/stm32cubemx/6.19.0/en/docs/markup/CubeMX_UserManual/chapters/04_4_stm32cubemx_user_interface.html)。并非内嵌或复制官方界面。XML 多义条件、计算值和未识别的参数类型保守显示；实际可用功能须以本地引擎支持及导出的工程为准。

验收入口为 ESP32CubeMX.UiSmoke：--peripheral-sheet、--peripheral-workflow-synthetic、--batch-mode-workflow、--pin-resource-synthetic、--system-core-panels。上述测试不启动 CubeMX。

## 原生附加设置（无 Java）

- 已启用的外设参数由当前器件、有效模式、可见字段、枚举条件及数据范围验证，按 IOC 原标识写入；含外部表达式的参数不覆盖。
- NVIC 使用器件中断表限定所属实例或已分配 DMA 通道；根据当前优先级分组读取抢占/子优先级范围。更新既有记录保留其余标志。新建向量仅覆盖已对照、非 RTOS 的 F1 USART、H7 USART/FDCAN、G4 FDCAN 的已验证格式；未知标志、HAL IRQ 生成及 FreeRTOS 标志不猜。
- 经典 DMA：F1/H7 的 UART/USART RX、TX 从当前封装实际引脚、静态 DMA 请求约束、实例数据与已占通道选择；支持添加、移除并重排 IOC 记录、合法通道切换、正确迁移默认 DMA 中断。遇到用户自定义向量、残缺索引或有同步/事件依赖的换流明确拒绝。已分配的其他请求可编辑由该请求明确允许的独立参数（模式、优先级、内存/外设递增），不承诺自动路由。GPDMA/链表、复杂时序和暂未验证的条件不自动处理。
- 参考数据：ST 官方 [G4 FDCAN 通信示例](https://github.com/STMicroelectronics/STM32CubeG4/blob/master/Projects/STM32G474E-EVAL/Examples/FDCAN/FDCAN_Com_IT/FDCAN_Com_IT.ioc)，[旧 F1 UART DMA 工程记录](https://github.com/STMicroelectronics/STM32CubeF1/issues/34)，[H7 显示屏 DMA 工程记录](https://github.com/saurabh-nishad/E-Paper-H7/blob/master/E-Paper-H7.ioc)，[H730 FDCAN/USART 中断记录](https://github.com/HighTorque-Robotics/motor_can_h730/blob/main/CAN_H730.ioc)，以及 F103 6.11.1 版的 [UART 中断记录](https://github.com/CAOShurong/Multi-function-tracking-car-based-on-STM32/blob/main/firmware/Car_1.ioc)。实现只使用 XML 约束与少量可核验字段，没有复制生成器代码。运行 `dotnet run --project tests/ESP32CubeMX.UiSmoke -- --native-aux` 进行无 Java 回归验证。

## 扩展原生 DMA 配置

F103C8、F407VG、G474RE、H723VG 以真实器件 XML、原生新建工程和生产引擎验证：异步 USART1、完整 SPI1 双工（4–8 位）、I2C1 分别支持两个 RX/TX 请求。通道/流从 DMA XML 实际关联和对应 IP 模式的 Semaphore/必需信号共同求出；不完整的模式、另一数据请求占用、未知时钟/字长或安全条件都会拒绝。F4 的 Channel、G4/H7 的 Request 与请求生成器字段按真实 IOC 保存格式由 XML 派生而非额外写入。G4 特定 Die 的通道数量由条件确定。新建且已核验的单核 F103/F407/G474/H72/H74 默认 IRQ/优先级组按原始 IOC 的同版本结构初始化，旧导入工程不补写这些字段。

新增参考：[ST G474 UART DMA](https://github.com/STMicroelectronics/STM32CubeG4/blob/master/Projects/NUCLEO-G474RE/Examples/UART/UART_TwoBoards_ComDMA/UART_TwoBoards_ComDMA.ioc)、[ST G474 循环 DMA](https://github.com/STMicroelectronics/STM32CubeG4/blob/master/Projects/NUCLEO-G474RE/Examples/UART/UART_ReceptionToIdle_CircularDMA/UART_ReceptionToIdle_CircularDMA.ioc)、[ST G474 I2C DMA](https://github.com/STMicroelectronics/STM32CubeG4/blob/master/Projects/NUCLEO-G474RE/Examples/I2C/I2C_TwoBoards_ComDMA/I2C_TwoBoards_ComDMA.ioc)、[F407 UART 示例记录](https://github.com/Leon19960120/STM32F407-FreeRTOS-IoT-Gateway/blob/main/stm32f407.ioc)。运行 --native-aux-expanded 验证原生工程事务；--native-aux 保留原有历史格式回归。仅配置和 IOC 层支持上述动作，不等同于原生 HAL/C 源码生成器已支持 DMA 及外设 IRQ。

DMA 页按实际请求列出通道，选中已分配请求显示同一行的通道/参数下拉。仅列出当前请求确实可以修改的通道（占用或无法安全迁移 IRQ 的通道不可选）；独立参数选择直接提交，其他字段显示实际值并保留只读。不可用请求附上具体原因，不再要求猜测参数名或手工输入通道字符串。--native-dma-ui 在 1100×780 Avalonia 无头窗口验证真实添加、下拉换流、优先级、冲突过滤、删除重排及保存回读。

NVIC 专用全局配置页按 XML 提供可用优先级分组。只保留可兼容全部普通已设中断优先级的分组选择；默认 SysTick 随新分组保持编码的最低紧迫性，不允许修改强制 DMA 或内核异常开关。全局列表逐页显示最多 32 个控件，支持搜索；H723 原 137 个中断标识不用一次创建 137 个控件。系统模块页只在第一次选中一个 Tab 时创建对应面板；同一工程上下文的参数编辑保留外设资源列表、封装控制及相机，只有实际引脚/选择变化才重建焊盘图。切换芯片、工程上下文或页面后清理旧视图关联。--native-nvic-ui、--native-dma-ui、--native-h723-user-path 分别验证真实界面数据提交与容器复用。

DMA 的静态模式、物理能力和中断映射使用与当前器件/描述文件生命周期绑定的缓存；请求编辑投影直接复用实际通道/IRQ 的校验规则，不为每个候选通道复制执行整份 IOC 事务。H723 同一 12 次连续参数更改的单次头部对照，累积分配由约 105894 KiB 降至 91004 KiB、耗时由 698ms 降为 567ms（为测试过程累计托管分配与 elapsed，不是进程驻留内存保证）。更重要的是普通配置中原封装/资源控件保持为同一实例。导入项目存在复杂 DMAMUX event/sync 依赖时不自动删除/换流，防止破坏其他请求。

## ADC1 单通道原生扩展
核验 STM32F103C8（aditf_v2_5F1_Cube）、STM32F407VG（aditf2_v1_1_Cube）独立 ADC1 外部 IN0–IN15 单端单通道：精确封装信号路由，遵循实际 IOC 的 ADCx_INn 共享组和 SH 归属；封装显示具体 ADC1_INn、参数页显示实际 Rank/Channel 并可以修改本器件采样时间。F4 另提供实际静态枚举 Resolution/Data Alignment。分配/关闭普通单通道 ADC DMA 按各自的通道/流和半字数据对齐，ADC DMA 循环与转换控制、硬件触发、多通道扫描、差分、双 ADC、多核代际仍明确受限。已有合法 ADC1/ADC2 共同占用焊盘的导入记录不擅自拆分或改写；单通道专用编辑器保留只读，旧配置仍可打开。修改/移除 ADC 前先处理关联 DMA，直接重设 GPIO 不会丢 ADC 序列。
参考原项目的实际 IOC 结构：[F103 ADC 常规通道](https://github.com/afiskon/stm32-multi-channel-adc/blob/main/main.ioc) 与 [F407 ADC 常规采样及半字 DMA](https://github.com/zhanzr/stm32-radio-key-led/blob/master/Key_LED.ioc)。不包含这些项目的源代码。--native-adc-simple 和 --native-adc-ui 分别验证生产引擎、旧共享导入保护、采样/配置修改、真实可见高亮与正常工程保存回读；不代表 ADC HAL 代码生成的支持。
