# STM32 外设配置界面

左侧分类只负责选择外设实例（可折叠、按实例搜索、按编号自然排序）。中间的 **Mode** 是切换普通外设工作模式的唯一入口。右侧封装图显示实际工程所记录的引脚；批量待处理不等于已经分配。

**参数** 页使用本机的器件描述和模式定义。枚举选择直接提交，数字输入按 Enter 提交、Esc 撤销尚未提交的输入。支持按参数名称、内部字段名、分组和说明搜索，鼠标悬停可查看字段标识、说明、范围及不能编辑的原因。提交操作沿用工程的撤销/重做。筛选、所选参数页和正在编辑的列表位置在刷新后保留。此页不会启动 CubeMX 的图形程序或 Java 来查询控件。

**GPIO** 显示分配到所选实例的物理引脚，可跳转到逐脚设置。**DMA** 按给定芯片的 DMA 描述列出当前外设的请求，不推测缺失的通道；已分配条目可删除并配置高级字段。**NVIC** 按该型号的 NVIC 定义列出对应中断（可含明确共享该中断的实例）。能确定优先级分组/范围时才能选择数值；未知的条件不冒充有效设置。三个页签按需加载。

控件是 SECubemx 自身的 C#/Avalonia 实现，交互参考 [ST 的 UM1718，Pinout & Configuration](https://dev.st.com/stm32cube-docs/stm32cubemx/6.19.0/en/docs/markup/CubeMX_UserManual/chapters/04_4_stm32cubemx_user_interface.html)。并非内嵌或复制官方界面。XML 多义条件、计算值和未识别的参数类型保守显示；实际可用功能须以本地引擎支持及导出的工程为准。

验收入口为 ESP32CubeMX.UiSmoke：--peripheral-sheet、--peripheral-workflow-synthetic、--batch-mode-workflow、--pin-resource-synthetic、--system-core-panels。上述测试不启动 CubeMX。
