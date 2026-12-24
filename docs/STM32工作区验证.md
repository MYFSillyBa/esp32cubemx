# STM32 工作区验证

在 Windows 本机安装 .NET 10 SDK 和 STM32CubeMX，并安装要生成代码的系列固件包。以下测试只操作新建的测试工程；UI 鼠标和键盘事件送入测试进程自己的 Avalonia 窗口，不向系统桌面发送输入，也不连接开发板。

## 复跑

在仓库根目录的 PowerShell 中执行：

~~~powershell
dotnet build ESP32CubeMX.sln -c Release
$smoke = Join-Path $env:TEMP ("esp32cubemx-smoke-" + [guid]::NewGuid())
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- $smoke --stm32-official
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/aliases" --pin-alias-official
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/pin-catalog" --pin-catalog
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --output "$env:TEMP"
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --trustzone --output "$env:TEMP"
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/clock-number" --stm32-clock-number-only
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/contexts" --stm32-context-only
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/pin-workflow" --pin-workflow-only
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --package-layout
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --pin-resource-synthetic
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --peripheral-workflow-synthetic
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --system-core-panels
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --batch-mode-workflow
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/batch" --batch-mode-official
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/system" --system-group-official
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --h723-vnext-perf-qa
dotnet run -c Release --project tests/ESP32CubeMX.ClockTopologyAudit -- "$smoke/clock-topology"
dotnet run -c Release --project tests/ESP32CubeMX.ClockTopologyAudit -- --locks-only
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --auto-peripheral-ui --output "$smoke"
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --auto-peripheral-conflict-only --output "$smoke"
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/peripheral-mode" --peripheral-mode-only
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/peripheral-official" --peripheral-mode-only --stm32-pin-official
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/peripheral-chain" --peripheral-mode-only --stm32-pin-official --peripheral-mode-chain
dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/peripheral-pwm" --peripheral-pwm-official
~~~

官方 `--auto-peripheral-ui` 生成测试项目 `AutoPeripheralUI.stmx`；可用 `dotnet run --no-build -c Release --project tests/ESP32CubeMX.Smoke -- "$smoke/reload" "--peripheral-disabled-reload=<该测试 .stmx 的实际路径>"` 在新输出目录单独核对禁用后的官方重开与生成。

UI 测试会打印本次新目录。四种默认型号是 F407VGTx、H743VIHx、G474RETx、F103C8Tx；可用 <code>--devices STM32F407VGTx,STM32H743VIHx</code> 指定子集。可用 <code>--capture-only</code> 只记录界面截图。输出包括项目文件和各型号的引脚/时钟 PNG；只截本软件本身。

带原厂真实 H743 时钟参考 IOC 的联动专项（STM32H743VIHx，PLLFRACN=0、SYSCLK=200 MHz、HCLK=100 MHz、APB1=50 MHz、APB2=25 MHz）：

~~~powershell
dotnet run --no-build -c Release --project tests/ESP32CubeMX.UiSmoke -- --clock-link-real-qa --seed "<原厂 H743 已导出的有效标准参考 IOC>"
~~~

批量真实测试、H723 性能专项以及完整原厂校验使用独立临时工程，需要等待原厂引擎串行执行。批量待处理项目不会保存到工程中，先统一应用或清空后再保存、切页、导出或退出；失败时保留原配置和队列。

## 怎么验收

| 检查 | 观察项目 |
| --- | --- |
| 外设自动分配 | 左侧选 USART1，再选 Asynchronous，不需要重复点击应用；确认后封装显示真实分配的 TX/RX。再选 USART2 或其他外设，已有资源保持；禁用、冲突、已锁或取消时以真实原厂回读为准，并通过保存和重新加载确认。 |
| 引脚流程 | 在 PA9 上短点，选 GPIO 输出，填标签、应用、保存。官方 .ioc 应回读所选信号及标签；不能只看界面变色。 |
| 芯片图 | 分别从焊盘按住左键和右键拖动；不应误选引脚或弹菜单。把鼠标放在焊盘上滚动，放大后同一焊盘仍在光标下。 |
| 时钟操作 | 直接点 HSE 数值输入 12 MHz 并回车，等待本机官方自动求解，不需要另外点击校验；未启用的 F103 可直接点灰色 HSE 框选择官方外部晶振或旁路模式；官方工程应读回 12000000 Hz。固定、停用或无可靠映射的项目不应错误写入。 |
| 时钟外观 | 对照本机 CubeMX 的同一器件、同一工作模式。底图与条件图层的原始像素使用同一 75% 逻辑坐标基准，复用器圆点落在原图轮廓内；不同晶粒的遮罩、外设和节点不应混用。 |
| 工程上下文 | 对支持 TrustZone 的新工程分别选择两种布局，保存的 .stmx 与官方 .ioc 必须一致；未选时不启动后端。N6 等不能被当成普通“启用或关闭 TrustZone”。 |
| 多型号覆盖 | 数据测试逐器件加载当前安装的 ST 资源，检查节点、焊盘、信号及可定位的图像。数据扫描不等于所有型号都做过逐像素对比或上板验证。 |

## 1.4.5 关键实测

- **官方时钟结构：** 全部 2,781 个型号逐一与本机官方定义核对。核对原始时钟模板、条件投影、节点/连线、标签坐标、安全锁及安全资源属性，结构差异为 0。审计另保留 419 类条件过滤、官方非节点别名等提示；30 个原始参数名没有完全同名的 profile 字段，其中包括复合分数和替代参数，不为未知字段伪造可写映射。数据覆盖不等同于所有芯片逐项实窗测试。
- **实际联动：** H743 的 PLLFRACN 从 0 改为 4096 后，实际原厂回读 SYS/CPU 202 MHz、HCLK 101 MHz、APB1 50.5 MHz、APB2 25.25 MHz；同时验证 PLL、VCO、外设分支、与不相关 RTC 分支保持不变。F407 使用 HSE 24.001 MHz 时实际下游更新，LSE 保持 32.768 kHz。H743 保存后的同一实际确认快照再次通过官方 CMake 生成：核对原厂 IOC、生成的 PLL/分频/HAL 初始化 C 源码和输出项目一致（79 项），未做 ARM 编译或上板。
- **正确的器件差异：** F407 原厂 HSE 旁路模式的 XML 明确需要 OSC_IN、OSC_OUT 两个信号，因此实际确认两脚合法；H7 的同名模式定义仅需 OSC_IN，不应按一套固定脚数处理。禁用或切换均以对应器件真实活动表和原厂模式为准。
- **后台等待：** H723 单项官方事务实际约 22–25 秒，主要成本是原厂重新载入模型；等待中引脚图仍可缩放/查看。可选批量模式实测 FDCAN1/FDCAN2 两项合并为单一官方加载约 22.3 秒，同时验证真实四条信号、保存重开、锁/标签保持及冲突整批回滚。耗时受本机环境影响，不承诺固定秒数。

## 1.4.2 本机实测范围

- 以安装的 STM32CubeMX 6.17.0 数据库为准：2,781 个型号全部加载，合计 272,988 个时钟节点、476,505 个标签；所需底图和条件图层未发现缺失。至少两个型号共六处原始图像锚点逐项核对，分别覆盖 F407 和 H743；并未做 2,781 款实窗逐像素对比。
- 完整引脚扫描对照了 315,611 条焊盘记录、1,525,941 条外设复用关系和 1,069,343 条 GPIO 模式关系。209 个型号各有两条物理位置不唯一的别名（共 418 条），保护为只读，详见下节。
- F407VGTx、H743VIHx、G474RETx、F103C8Tx 的生产窗口控件回归共 75 项：引脚点击、拖动、光标锚定缩放、引脚属性与时钟图直接输入均经检查。四款芯片对应的官方工程都读回了 12 MHz 以及设置的 GPIO 功能和标签。
- 独立 Windows 进程的后端排队共 5 项：即使同时打开多个本软件实例也不会并发启动原厂脚本；等待可取消、可超时，前一实例释放后可继续。测试未启动或接管用户自己的 CubeMX 窗口。
- L552、U535 和 N6 的工作区工程上下文共 11 项：不预选、选择后官方回读、保存后重新打开。N6 的 FullSecure 是官方工程布局，不是变更设备安全状态。
- 使用真实后端生成与再次生成 F407 的 CMake、MDK-ARM 工程，并检查保留用户代码；没有把这项结果外推到每款芯片，也未进行硬件烧录。

### 同名焊盘的保护

有的封装确实有两个位置都能对应同一个短 GPIO 名。以 STM32C031C4Tx 为例，29 脚是 `PA9`，33 脚有 `PA9 [PA11]` 这一别名。在独立空工程中，CubeMX 6.17.0 拒绝该器件的 SYS 重映射命令；使用带引号的完整别名返回 OK，但重新保存后改变的是 29 脚，不是 33 脚。工作台在这种情况下只读显示歧义别名；不影响同芯片其他可确认的焊盘。相反，C011 小封装有正式重映射选项，分别验证后可编辑其两种名称。`--pin-catalog` 会把当前安装数据库的只读例外写入输出目录下的 `pin-catalog-readonly.csv`。
