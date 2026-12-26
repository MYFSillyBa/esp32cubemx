# SECubemx

**STM32 与 ESP32 统一的可视化芯片配置与工程生成工具。** 使用 C# / .NET 10 + Avalonia 实现原生桌面工作台，集中处理芯片选型、引脚复用、外设模式、时钟树及工程配置。

- **STM32：** 原生 C# 配置引擎读取本机官方 STM32 全系列静态器件数据，按精确型号显示引脚、外设和时钟。可导入 IOC；仅在已支持的型号、模式、时钟及工具链组合上生成 CMake 或 Keil 工程。完整的数据目录不等于所有外设组合都可生成。
- **ESP32：** 面向 Espressif 多系列目标，配置 GPIO、IO MUX / GPIO Matrix、外设、时钟、DMA 与中断，生成 ESP-IDF / PlatformIO 工程。
- **统一工作流：** 支持原理图导入、配置校验、工程生成、现有用户代码保留及相应的软件验证。具体功能范围和实际通过的测试见各版发行说明。

SECubemx 由 ESP32CubeMX 演进而来，既有工程格式、安装位置、更新资产名和嘉立创连接器协议继续兼容。开源交付：中文安装、运行与复现说明见本页；验收目标、验证方法和结果见 [目标验收表](docs/目标验收表.md)。

## 配置 STM32 芯片（v1.5.0）

1. 从正式版发布页下载 Windows x64 安装器 `ESP32CubeMX-Setup.exe` 和同名 SHA-256 文件，用 PowerShell 的 `Get-FileHash` 核对。已安装正式版也可从「设置 → 检查更新」升级，无需卸载或删除已有工程。
2. 点 **新建 STM32 工程**，搜索芯片型号或订货号，确认封装。所有 STM32 芯片从同一入口打开；软件根据型号匹配数据，不需要选择配置引擎。默认沿用 `.stmx`。经典型号也可把已校验的配置保存为真正的 `.ioc`；已有 `.stmx` 工程和经典 `.ioc` 导入继续可用。
3. 安装包新增 **STM32C5、STM32G5、STM32H7P**：383 个封装型号、941 个订货号。新型号的封装、引脚、外设和时钟资料已随软件安装，无需另装 CubeMX2。界面只给出该封装和订货号可证实的引脚选项；时钟图显示基于官方默认控制值的名义频率，不回写未验证的时钟配置。
4. 需要固件时，在软件中按当前项目生成。新增型号中，[55 个订货号（24 个封装型号）](src/ESP32CubeMX.Core/Database/hal2-gpio-targets.json)支持普通 GPIO 输入或推挽输出，其中包括 STM32C531CBT6、STM32G553CBT6 和 STM32H7P4VGT6：程序随工程提供用到的驱动源码，不用自己下载 SDK。将源码编译为固件仍需 Arm GCC、CMake 与 Ninja。其他型号和组合以界面说明为准，不会用近似模板代替。经典型号继续使用本机相应数据包和原有生成路径。

**支持包怎么用？** 在芯片选择或设置中打开「STM32 支持包管理」，按系列查看已安装与可用版本。可以从列表安装、导入完整本地 ZIP / 受支持的 DFP .pack，或粘贴受支持的 ST 官方 HTTPS 下载地址。不用先导入：软件会从常见 STM32Cube、CMSIS-Pack / Keil 位置和已配置的包目录识别已有支持包。通过核对的器件描述或完整 SDK 可直接复用，不再下载。仅有发布索引或下载缓存不算已安装；识别到中间件也不等于能为该芯片生成固件。外部安装和内置数据均只读，卸载只移除 SECubemx 自己安装的该版本。安装固件包只提供驱动文件，不会让尚不支持的外设配置自动变为可生成。新型号支持的普通 GPIO 工程默认已自带所需源码。

**该选哪种工程格式？** 想保留 SECubemx 的编辑状态，用统一的 `.stmx`。要交给经典 STM32CubeMX，可以为兼容型号选择 `.ioc`，程序只写入已经校验的配置。C5/G5/H7P 对应的 [ST 官方工程格式](https://dev.st.com/stm32cube-docs/stm32cubemx2/1.2.0/en/docs/markup/STM32CubeMX2_How_To_Quickly_Start.html) 是 `.ioc2` 而不是 `.ioc`；本版这些型号用 `.stmx`，不把文件改个后缀冒充转换。

[新增器件数据的来源和许可](data/stm32-hal2/README.md) · [发行说明及验证范围](ReleaseNotes.md)

<details>
<summary>v1.4.5 至 v1.4.0 历史开发记录（旧 Java 后端已被替换）</summary>

## 历史版本 v1.4.5：SECubemx · STM32 联动时钟与系统配置

- **时钟树：** 原厂器件专属 XML、图层和模式条件；输入合法的时钟源、频率、PLL 或预分频等后自动由本机官方引擎重新计算，显示完整确认快照；失败保留原配置。派生频率缺失时不猜测，安全锁、未确认的特殊复合参数及多配置 LPBAM 按实际上下文只读。
- **系统配置：** RCC、SYS、DEBUG 等按当前设备官方独立模式组重做，HSE/LSE、时钟输出、Debug、Timebase Source 及配置参数可直接定位；不把不同芯片模式强制套成同一名单。
- **交互与性能：** 后台真实校验期间保留引脚图查看、滚动和缩放；连续配置多个普通外设可选择批量模式，集中一次原厂校验，全部确认才修改工程。单次操作仍受官方数据库载入时间影响。
- **覆盖：** 本机安装官方数据的 2,781 个型号全部执行结构审计，65 个时钟模板、254 种拓扑与参数签名、644 个上下文投影；实际写入/重载另按跨系列代表进行，不将数据审计宣称为逐型号实窗或硬件验证。

## v1.4.4：STM32 外设模式与自动引脚分配

- 在左侧按功能分类或搜索定位外设实例，选择实际工作模式后直接启动本机 STM32CubeMX 分配；无需先手动寻找每个默认引脚。
- 右侧封装使用官方返回的真实引脚映射显示信号与高亮；未确认的分配不会标记为已配置。

## v1.4.3：STM32 交互与更新检查修复

- 修复时钟 Esc 取消后无法立即重编辑及 MHz/kHz 转整数时的精度问题。
- 多配置 LPBAM 时钟可按官方 IOC 快照选主工程或命名应用，只读预览。
- 修正双排封装顶视脚序，核对普通 GPIO 参数的官方回读，修复切换外设时的旧内容残留。
- 更新检查仅在两源均提供有效版本信息且没有新版本时确认最新版；单源可提供新版本。

## v1.4.2：STM32 配置交互

- **引脚**：像 ESP32 工作台一样，从左侧选外设，或直接单击右侧封装的焊盘。在中间选择实际功能、填写标签和 GPIO 参数，再点「应用引脚配置」。右击焊盘可快速分配；按住左键或右键拖动可平移，滚轮以指针所在位置为中心缩放。锁定防止在本工具中误改功能，不写芯片选项字节。
- **时钟**：使用本机 STM32CubeMX 安装中的器件 XML、底图和条件图层。直接在图上点击数值框、分频或时钟源；数值按回车提交，不能写入的固定值/未启用项不会假装可写。派生频率能否达到由官方引擎核对。程序不打包或在线复制原厂图像。
- **工程上下文**：需要 TrustZone 选择时，直接在当前工作区选择，未选择不会启动后端；已明确配置的工程沿用原来的上下文。N6 按其自己的 SecureNSecure / FullSecure 选项显示，不按普通开关处理。这里只创建软件工程，不配置设备安全状态。
- **范围**：全型号工作台依赖本机安装的 STM32CubeMX 及其数据库；安装包不包含 ST 的数据/工具。没有安装时仍提供既有 F407 快速兼容入口，不将离线简化图宣称为原厂时钟图。回归方法见 [STM32 工作区验证](docs/STM32工作区验证.md)。

## v1.4.1

v1.4.1 修复 H743 官方校验被 CubeMX Cortex-M7 MPU 弹窗卡住的问题（透传 `-DMX_SKIP_POPUP=true`），按设备条件过滤 H7 双核/DSI 专属时钟节点，并把 TFBGA/WLCSP 封装改为圆形球位矩阵。

v1.4.0 修复官方 STM32 工作台的封装图：BGA/WLCSP 改为按官方球位行列显示可点击的球位矩阵；LQFP 等四周封装的上下边引脚名称改为竖排，避免文字相互覆盖。

本版本把 STM32 工作台接入本机 STM32CubeMX 官方数据库（2,781 条型号记录），默认“新建 STM32 工程”进入官方全型号工作台，可打开 `.stmx`（format 2）或 `.ioc`。

- **官方全型号数据**：读取本机 CubeMX 的芯片、引脚、GPIO 复用、外设模式和时钟树 XML；完整的时钟节点、标签、连接和 `x/y` 坐标直接来自官方文件。
- **时钟树对齐**：时钟页按 CubeMX 官方时钟树绘制，节点偏移、控件尺寸、字体字号和标签位置对齐本机 CubeMX 的界面参数；不再由程序自行生成时钟节点布局。
- **官方引擎**：通过本机 CubeMX 脚本接口校验并生成 CMake、MDK-ARM 工程；支持保存/加载官方 `.stmx` v2 工程和 I/O 配置文件。原有 F407 快速工作台保留为旧工程/未安装 CubeMX 时的兼容入口。
- **验证**：`--stm32-official` 用真实 CubeMX 校验 F407、F103、G474，并生成、重新生成 F407 的 CMake 和 MDK-ARM 工程；v1.4.1 的本机基础回归为 486 项，启用官方引擎的回归为 494 项。F103、G474 和 H743 通过官方校验；完整 CMake、MDK-ARM 生成与再次生成测试针对 F407，不能据此推断每款器件都已完整生成。

### 使用与验证

新建 STM32 工程后在型号列表选择具体器件，例如搜索 `STM32F407VGTx`。需要校验/生成时，本机应安装对应系列的 STM32CubeMX 固件包；可使用 `dotnet run --project tests/ESP32CubeMX.Smoke -c Release -- artifacts/smoke --stm32-official` 复跑官方引擎测试。旧版 `--stm32` 仍用于 F407 轻量工作台的自生成代码验证。

</details>

## 历史兼容工作区

旧版的原生快速兼容工作区仍保留用于相应历史工程和未安装官方软件时的有限配置。它不代表当前 SECubemx 的 STM32 适用范围；当前默认使用官方全系列器件库。详细的旧版范围、工程生成及使用限制见[历史兼容工作区文档](docs/历史兼容工作区.md)。

## v1.1.0 功能

本版本集中于软件侧的嵌入式开发辅助，从原理图、器件手册与需求生成业务固件，再通过编译、静态检查和软件仿真验证。

- **AI 业务固件**：在“开发与验证 → AI 业务固件”输入业务需求。模型生成状态变量、条件、循环、周期任务、寄存器读写和故障恢复场景；支持独立的可移植 C 扩展。候选工程经过配置校验、仿真、实际 ESP-IDF 构建及可选静态检查后提交，失败诊断可反馈模型迭代修复。
- **器件手册与驱动**：支持文本 PDF、扫描图像 PDF、中英文 OCR、寄存器表和页码证据。扫描件中的寄存器数值需人工核对后用于生成驱动。I²C/SPI 命名寄存器支持 1–4 字节、大小端和访问权限；AI 可组合寄存器读写、条件控制与重试。
- **软件仿真**：在“软件仿真”运行虚拟器件、NACK、超时、忙、数据损坏与延迟事件，断言状态和输出、统计周期任务响应时间。还可用本机 gcc、clang 或 tcc 实际运行同一份生成的 C 逻辑与虚拟器件测试入口，导出报告。任意 C 扩展参与目标编译与静态检查，结构化业务覆盖模型与 C 仿真。
- **主控及器件换型**：ESP32 系列间重新分配 GPIO、外设、时钟、DMA/中断及核亲和性，并按 CPU 频率估算执行预算、验证迁移后的场景。I²C/SPI 器件可从新手册匹配等价寄存器，预览地址、速率、访问权限和代码影响。
- **跨架构**：STM32F407VG 输出相同的可移植业务 C 源码、HAL 接口、DMA Stream/NVIC/EXTI 初始化、标准 FreeRTOS 任务及 CMake 工程；支持原有业务动作的可移植转换。ESP32 源工程迁移保留 USER CODE 与用户源码，精确标识的 GPIO/外设引用可跟随换型。STM32 专用 API、无法映射的信号和资源在迁移报告中列明。
- 软件测试覆盖虚拟器件及编译工具链。旧工程可关闭此前版本的板卡测试代理；当前工作区使用软件仿真入口。

### 使用与验证

先在设置配置兼容 AI API 与模型，导入原理图和器件手册，再进入“AI 业务固件”输入需求、启用实际编译，并选择已安装的 Cppcheck 或 clang-tidy 进行闭环检查。迁移 STM32F407VG 需要 ARM GCC/CMake/Ninja、STM32CubeF4，以及有 RTOS 任务时的 FreeRTOS-Kernel 源码目录。主控、外设和寄存器迁移报告可在迁移页预览。

CLI 支持 `simulate <project.espmx>`、`native-sim <project.espmx> <compiler> <staging>` 与 `datasheet-import <file> <part> [cache]`。

## v1.0.1 功能

- 修复组件管理页面切换组件、重新搜索及刷新版本列表时可能因空选中项而闪退的问题。
- 组件列表默认选择、版本下拉框、组件名称和版本约束保持同步。
- 在线组件请求补充应用标识，改善 Registry 拒绝匿名客户端请求的情况。

## v1.0.0 功能

在配置工作区新增 **开发与验证**，将原理图识别、设备配置、工程生成及验证连接起来。

- **器件手册**：导入可搜索 PDF、TXT、Markdown、CSV，保留文档 SHA-256、页码和原文。使用本地检索及已配置 AI 提取候选参数，可人工确认，扫描版手册需先进行 OCR。
- **BSP 与业务**：从已识别引脚及外设自动推导 LED、按键、ADC、74HC4051、I²C、SPI、UART 板级设备；支持编辑驱动和生成周期业务动作，生成代码包含主程序调用及用户代码区块。
- **编译与静态检查**：调用本机官方 ESP-IDF 构建，记录错误位置、编译日志及产物；支持安装后的 Cppcheck 和 clang-tidy，使用编译数据库检查 C 源码。
- **硬件在环**：启用测试固件后可指定串口烧录，核对工程身份，执行通信、GPIO 回环、ADC 范围、I²C NACK 恢复、RTOS 采样、复位原因及可选复位恢复，导出结构化结果。
- **迁移**：支持 ESP32 系列间外设与引脚迁移；提供 STM32F407VG LQFP100 的 GPIO、UART、I²C、SPI、ADC、PWM 一组 HAL 适配，生成 CMake 工程及迁移报告，显示待处理项目。
- **时序与可靠性**：提供固定优先级周期任务响应时间估算、运行时任务时序记录、波形 CSV 的频率和抖动分析以及故障恢复 CSV 的达标统计。物理总线干扰、硬实时性能和电磁兼容验证需接入实际板卡与仪器。
- 配置 AI 可检索关联手册、配置板级设备及业务动作、分析周期任务、调用实际编译与静态检查。复杂器件和业务逻辑仍需要用户确认数据手册及应用需求。

### 使用方式

导入原理图或新建工程后，进入“开发与验证”。依次选择器件手册、BSP 与业务、编译与静态检查。要开展测试，先在硬件在环页面启用测试代理并确认 UART 与测试引脚，然后重新生成编译，再选择目标板串口烧录。STM32 迁移需安装 ARM GCC/CMake/Ninja 并提供官方 STM32CubeF4 固件包。

## v0.7.1 功能

- 时钟配置改为可交互的 ESP32 专用时钟树：可选择 CPU 频率、主晶振与 RTC 时钟源，实时显示 PLL、CPU、总线、RTC 的输出频率和倍频/分频关系；各外设分支可选择自己的时钟源，并显示来源频率、目标频率与分频关系。
- 完善 USB 差分识别：支持更多 D+/D− 网络别名，并通过 USB 连接器的差分引脚和网络拓扑确认主控 USB 专用焊盘；反极性标签不会被误认，AI 与本地规则都会校验 D+/D− 成对配置。
- AI 辅助识别现在只分析待确认项和未确认外设，允许引用网络与相关器件作为证据；全部无效时带原因自动重试一次，相同建议计为“未变化”。导入/更新预览可展开查看每条未采用建议的具体原因，并会拦截 USB、32 kHz 晶振等专用信号的残缺成对建议。
- 新增 RS-485 收发器（DI/RO/DE/RE，自动选择 UART RTS 或 GPIO 方向控制并启用半双工）、NTC/电位器等分压 ADC、传感器中断/复位/使能和晶体管控制电路的识别规则。仅有外部上下拉的未知网络会保留待确认并注明依据。
- SPI 主机在 ESP-IDF 5.5 及以上可选择真实 SPI 时钟源并写入代码；SPI 从机拒绝无效内部时钟源，RTC 时钟源列表排除仅用于启用高风险振荡器的 Kconfig 开关。

## v0.7.0 功能

- 原理图识别增加具体模组订货型号及 Flash/PSRAM 规格，结合网络标签、器件管脚与连接关系识别多路 UART、I²C、SPI、USB、RTC 晶振、模拟选择器、LED 极性、ADC 与数字控制。
- 在导入/更新预览中可使用已经设置的 AI 服务辅助分析复杂连接。AI 建议经过硬件与工程校验后供确认；成组外设的增量同步保护锁定引脚、手工参数及原理图来源。
- 配置工作区显示 IO MUX、GPIO Matrix、专用及驱动路由，支持 CSV 和工程报告导出。新增 UART FIFO、SPI DMA、RMT DMA 与中断优先级、GDMA 资源联合检查。
- 代码生成优化共享 RMT 中断初始化、DMA 通道顺序、LEDC 共享定时器及网络标签宏；生成的初始化文件和主程序提供 USER CODE 区块，重新生成保留区块内容并检查标记完整性。
- 组件管理提供离线精选、Espressif 官方 Registry 在线搜索、目标芯片筛选和版本查询，仍支持自定义版本依赖。硬件数据库页和工程报告显示官方资料链接及 SDK 数据文件的 SHA-256 校验值。

## v0.6.0 功能

- 新增嘉立创EDA专业版扩展插件 **ESP32CubeMX Connector**（`plugins/jlceda-esp32cubemx`）：在嘉立创EDA绘制完原理图后，可以从 ESP32CubeMX 的“从嘉立创EDA导入”直接读取，再通过“从嘉立创更新配置”随时同步后续修改。
- 软件只在用户点击导入/更新时临时监听 `127.0.0.1` 的回环端口，由用户已开启的插件接入读取；不会自动启动嘉立创EDA、不会常驻端口，也不依赖云端。插件读取当前编辑器中的最新原理图，无需先手动保存或导出。
- 本地识别 ESP32 主控与封装，将引脚网络映射为 GPIO，并识别 UART（含 CH340 等 USB 转串口桥连接）、I²C、SPI、按键、LED 和 ADC 的常见连接。每条建议显示“确定 / 推测 / 冲突”及依据，默认只勾选确定项。
- 再次更新时只显示真实差异；软件中手动修改或锁定的字段不会被自动覆盖，标为冲突供选择。应用更新可撤销，取消或读取失败不修改工程。
- 保留相同快照格式的 JSON 文件导入作为离线兜底；插件源码、构建说明和详情页位于 [插件目录](plugins/jlceda-esp32cubemx/README.md)。

## v0.5.1 功能

- AI 配置根据兼容地址和 API 密钥自动请求模型列表，支持下拉选择及键盘搜索，也可手动填写模型 ID。
- 关闭 AI 窗口后可随时重新打开，当前应用运行期间保留对话、输入内容、上下文及缓存统计；点击清空对话时重置。
- 各外设的参数、DMA、中断及引脚配置集中在引脚与配置工作台的外设配置页。支持 UHCI 的芯片使用 ESP-IDF 5.5 或更新版本时，UART 可以选择 TX、RX 或双向 DMA，配置缓冲区、事务队列和接收结束条件，生成 DMA 句柄、接口与中断回调。
- 退出软件或立即安装更新时，如果工程尚未保存，提供保存、不保存及取消三个选项。

## v0.5.0 功能

- 新增 AI 自动配置助手。在设置中的 AI 配置页填写 OpenAI 兼容 API 地址、模型 ID 和密钥，测试模型的工具调用，再保存配置。密钥由 Windows 当前用户加密保存。
- 点击顶部紫色“AI自动配置”按钮即可开启独立的聊天窗口；工程创建、引脚分配、外设参数等操作会立即同步到主窗口，并可通过工程历史撤销和重做。
- 助手使用 ESP32CubeMX 的硬件数据库和配置校验接口，支持工程、引脚、外设、时钟、DMA、中断、低功耗、无线、RTOS、分区、组件、SDK 参数、代码生成和工程文件操作。遇到型号或需求歧义时会询问用户。
- 聊天底部显示 API 返回的实际缓存命中率，支持 OpenAI 与 DeepSeek 统计格式。所用模型需支持 Chat Completions 工具调用。

## v0.4.2 功能

- 手动检查更新直接在设置窗口内展开进度条，按 GitHub 与 Gitee 的实际检查进度显示百分比和结果，检测到新版本可继续查看更新详情。
- 新增居中显示约 1 秒的 ESP32CubeMX 启动界面。
- 安装和升级使用版本对应的独立快捷方式图标，重建桌面及开始菜单快捷方式并通知 Windows 刷新显示。

## v0.4.1 功能

- 新建工程使用芯片系列、具体型号和型号预览三栏布局。选择型号后立即显示实际封装图，联网时按匹配型号加载乐鑫官方网站的产品图片。
- 工作台取消重复型号选择框，六个主导航等宽排列，顶部增加 GitHub / Gitee 仓库入口，应用与安装图标使用黄底 E 标识。
- 代码预览和工程生成包含完整应用入口 `main/main.c`，C 源码、头文件、ULP 程序及构建配置添加中英文文件说明；保留已有用户代码。

## v0.4.0 功能

- 新增 SDIO 从机、模拟比较器、RMII 以太网、低功耗协处理器及 LP UART/I²C、USB CDC Device、Thread、Zigbee 和 DVP/MIPI/ISP/H.264 初始化模板，按芯片和 SDK 提供相应配置。
- 导入固定外设信号与 RTC IO 数据，增加可选外设时钟源、IOMUX 优先的自动引脚匹配、RTC GPIO、Deep Sleep GPIO/ULP 唤醒及 FreeRTOS 软件定时器。
- 新增 DMA 与中断资源页、中断优先级、DMA 缓冲配置、看门狗参数及工程报告的资源需求表。具体通道由 ESP-IDF 驱动分配。
- 外部 PHY、摄像头传感器、显示面板、无线入网和业务回调仍需结合具体硬件开发。各 SDK 的实际兼容性仍在分阶段完善。

## v0.3.0 功能

- 硬件数据库覆盖 13 个 ESP-IDF SoC 系列，包含 ESP32-S31，以及 ESP32-H4 / H21 预览系列。集成官方 SoC 能力、ADC / Touch 通道、GPIO Matrix、IOMUX 和时钟源定义。
- 新增 36 套可导入的官方 KiCad 符号与封装配对、35 个具体芯片订货型号及 H4 / H21 官方 QFN 封装预览。型号选择可自动设置已知内置 Flash / PSRAM 容量及 Octal 引脚保护。
- 新增统一外设配置、引脚匹配算法、全局重新分配、撤销和重做。外设树按芯片硬件和 SDK 支持情况展示。
- 已开放更多驱动初始化，包括 UART / RS485、I2C / SPI 主从机及多设备、ADC 连续采样和校准、DAC、温度、LEDC、GPTimer、PCNT、RMT、MCPWM、I2S、TWAI、SDMMC、Touch、SDM、PARLIO、GPIO ETM、部分 USB、RGB LCD、PPA、JPEG 及 IEEE 802.15.4。
- 新增时钟源及资源浏览、电源配置、功耗计算、FreeRTOS 对象、Wi-Fi STA/AP/APSTA、BLE 广播/GATT 和经典蓝牙 SPP 初始配置、组件依赖、OTA 双分区模板、SDK 参数浏览器及工程报告。
- H4 / H21 的物理引脚功能表尚需官方资料核对，软件开放封装预览。菜单中标记为资料或 SDK 适配待完善的外设仅供查看硬件能力。高级外设和各 SDK 版本仍需进一步实机及固件兼容性验证。

## v0.2.0 功能

- **全新新建流程**：启动先显示欢迎页，可新建工程或打开已有 `.espmx`；新建后依次搜索芯片、选择对应封装、选择本次配置使用的开发框架和 ESP-IDF 版本，再进入配置工作台。工程管理中的“新建”也会回到这个流程。
- **开发框架可选**：ESP-IDF 与 PlatformIO 二选一；PlatformIO 生成 `platformio.ini`，固定 `platformio/espressif32@6.12.0`（内置 ESP-IDF 5.5.0）。官方平台暂无开发板映射的芯片会禁用 PlatformIO 并说明原因。
- **ESP-IDF 版本适配**：支持 ESP-IDF 5.2–6.1。软件读取当前工程所选 SDK 的版本并按版本生成不同配置和源码：
  - 5.2 使用合并的 `driver` 组件依赖；5.3–5.5 使用拆分后的 `esp_driver_*` 组件；
  - 6.0–6.1 额外适配已弃用的 LEDC 配置项、FreeRTOS 附加接口头文件与编译器严格警告设置；
  - 按版本与芯片校验目标支持矩阵（例如 5.2 不支持 ESP32-P4 / C5 / C61，5.3 起支持 P4，5.5 起支持 C5 / C61），不兼容时在选择页和配置检查中明确提示并阻止生成。
- **自动安装 ESP-IDF**：未检测到 SDK 时提供“下载并安装 ESP-IDF”入口，也可在工程设置中安装或切换版本。安装窗口默认使用 `<软件目录>\sdks\esp-idf`，安装目录与 ESP-IDF 版本均可选择；需勾选同意后才会开始。安装使用 Espressif 官方 EIM CLI，显示下载/安装状态和日志，完成后自动检测并将新版本写回当前工程。
- **下载源自动选择**：下载时先 ping `www.google.com`，连通使用官方源，不通时自动使用国内镜像（`dl.espressif.cn` / `git.espressif.com.cn` / 清华 PyPI 镜像）；窗口展示官方与国内镜像下载地址，但不再要求用户选择。若一条源失败，会自动切换到另一条源重试。
- **自动更新**：每 1 分钟检查一次更新；发现新版本后，在没有其他模态窗口时弹窗提示。同一版本每次运行只自动提示一次，手动检查仍可随时使用。设置窗口集中显示软件更新、当前芯片资料、项目仓库和开发者主页。
- 已有能力：10 个 ESP32 目标的 GPIO 资料、12 种芯片物理封装、5 种 WROOM 模组图形、引脚映射与资源检查、外设初始化、Flash 分区、FreeRTOS 任务、Wi-Fi/BLE 基础初始化、附加 Kconfig、代码生成及自动更新。
- 修复：打开“代码预览”时可能因选择事件冒泡触发刷新重入而导致应用崩溃的问题。

## 安装与本地运行

从 [GitHub Releases](https://github.com/MYFSillyBa/esp32cubemx/releases/latest) 或 [Gitee Releases](https://gitee.com/myfsillyb/esp32cubemx/releases/latest) 下载 `ESP32CubeMX-Setup.exe` 并按安装向导完成安装。也可以从源码运行：

1. 安装 .NET 10 SDK。已有 ESP-IDF SDK 时可自动发现；没有时可在新建工程流程中下载安装。只有 PlatformIO 框架不需要本机 ESP-IDF。
2. 执行以下命令。

~~~powershell
dotnet run --project src/ESP32CubeMX.Desktop
~~~

软件内选择目标芯片、封装、开发框架与可用 SDK 版本，配置引脚、外设及参数，保存 `.espmx` 文件，点击生成代码选择目标目录。生成后的 `main/main.c` 留给业务逻辑，自动生成的组件文件若被修改，下一次生成会提示冲突并保留修改。切换 SDK 或开发框架后，生成器会自动更新对应的依赖与配置；用户修改过的文件不会被覆盖。

PlatformIO 工程使用 `[platformio] src_dir = main`，可直接由 PlatformIO 打开。ESP-IDF 工程可切换到其他已安装且受支持的 ESP-IDF 版本重新生成并构建。

Windows 安装程序默认勾选创建桌面快捷方式，并在安装完成页提供打开 ESP32CubeMX 的选项。顶栏提供 GitHub、Gitee 和设置入口；软件采用浅色 Fluent 风格，更新下载窗口显示进度条、百分比、已下载大小和总大小，并支持取消。应用、窗口、安装程序和快捷方式统一使用黄底 E 图标。发布输出为包含完整运行文件的多文件目录，安装包仍打包为一个 Setup.exe。

### 嘉立创EDA插件

插件源码、构建产物和使用说明位于 [plugins/jlceda-esp32cubemx](plugins/jlceda-esp32cubemx/README.md)。使用前须在嘉立创EDA专业版扩展管理中导入 `.eext` 并开启 **允许外部交互**；插件只读取当前原理图，通过本机回环 HTTP 将快照传给 ESP32CubeMX。插件工程用 `npm install && npm run build` 构建。

## CLI

~~~powershell
dotnet run --project src/ESP32CubeMX.Cli -- chips
dotnet run --project src/ESP32CubeMX.Cli -- validate project.espmx
dotnet run --project src/ESP32CubeMX.Cli -- generate project.espmx output-directory
dotnet run --project src/ESP32CubeMX.Cli -- pinout project.espmx pinout.csv
~~~

ESP-IDF 工程的 `.espmx` 需要包含可读取版本的 `SdkPath`；PlatformIO 工程使用固定 IDE 配置，无需本机 SDK 路径。

## 测试与发布

~~~powershell
dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/smoke
dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/idf-smoke --idf
.\scripts\Build-Installer.ps1 -Makensis 'C:\Program Files (x86)\NSIS\makensis.exe'
~~~

冒烟测试覆盖 SDK 版本解析、目标支持矩阵、按版本生成的依赖与源码差异；`--idf` 会调用真实 ESP-IDF 编译生成的混合外设工程。发布前另用本地已安装的 ESP-IDF 5.2.7、5.5.4 验证生成工程（含 Wi-Fi/BLE）的构建。

更新器检查 GitHub Release 和 Gitee `updates/latest.json`，校验安装包大小和 SHA-256 后安装。发布资产使用固定文件名 `ESP32CubeMX-Setup.exe`，支持 `v主.次.修订` 三段版本。Gitee 更新清单使用 `tag`、`size`、`sha256`、`notes`、`force_update` 字段。

### 可运行验证案例

以下命令在仓库根目录执行；普通回归只需 .NET 10 SDK。ESP-IDF 真实编译案例需要本机已安装受支持的 ESP-IDF；STM32 真实编译案例需要 STM32CubeF4 与 Arm GNU 工具链。若没有自动检测到 SDK，可把实际 SDK 路径写入 `.espmx` 的 `SdkPath` 后使用。

| 案例 | 运行命令 | 预期结果 |
|---|---|---|
| 核心与工程验证回归 | `dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/smoke` | 检查既有功能以及 PDF、BSP、在环协议模拟、时序、波形和迁移 |
| BSP 与在环固件实际编译 | `dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/smoke-idf --engineering-idf` | 使用本机 ESP-IDF 完成新功能测试固件构建 |
| STM32F407 CMake/GCC 真实编译 | `dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/smoke-stm32 --stm32` | 退出码为 0，包含 `PASS: CMake configures the generated STM32F407VGT6 project with ARM GCC`、`PASS: ARM GCC compiles and links the generated STM32 HAL project` 与 `473 checks passed` |
| ESP-IDF 混合外设真实编译 | `dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/idf-smoke --idf` | 退出码为 0，包含 `PASS: ESP-IDF real firmware compile` 与 `471 checks passed` |
| UART UHCI DMA 真实编译 | `dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/idf-uart-dma --idf-uart-dma` | 退出码为 0，包含 `PASS: ESP32-S3 generated UART DMA firmware compile` 与 `471 checks passed` |

只复现 v0.7.1 的时钟树逻辑，可在一次冒烟测试的输出中查找 `clock tree` 开头的 `PASS:` 项（例如 `PASS: clock tree reports the current CPU frequency and its divider`）。

## 数据资料

- [ESP-IDF SoC 源码](https://github.com/espressif/esp-idf/tree/v5.5.4/components/soc)
- [Espressif 官方 KiCad 符号数据](https://github.com/espressif/kicad-libraries/tree/d5b68fd9269c639b3a60681e00b91df33b4db4a3/symbols)
- [Espressif SoC 产品图片](https://www.espressif.com/en/products/socs/) 与 [模组产品图片](https://www.espressif.com/en/products/modules)
- [STM32CubeMX 工作流参考](https://dev.st.com/stm32cube-docs/stm32cubemx/6.19.0/en/docs/markup/CubeMX_UserManual/chapters/04_4_stm32cubemx_user_interface.html)
- [ESP-IDF GPIO 官方手册](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-reference/peripherals/gpio.html)
- [ESP-IDF 工程构建系统](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-guides/build-system.html)
- [ESP-IDF 6.0 迁移指南](https://docs.espressif.com/projects/esp-idf/en/v6.1.1/esp32/migration-guides/release-6.x/6.0/index.html)
- [ESP-IDF Installation Manager](https://docs.espressif.com/projects/idf-im-ui/en/latest/)

## 仓库

- [GitHub](https://github.com/MYFSillyBa/esp32cubemx)
- [Gitee](https://gitee.com/myfsillyb/esp32cubemx)
