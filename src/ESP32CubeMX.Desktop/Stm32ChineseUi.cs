using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using ESP32CubeMX.Core;

namespace ESP32CubeMX.Desktop;

/// <summary>
/// Chinese display vocabulary only; never translates or replaces the official
/// mode, IOC key, enum value or signal used by a native editor transaction.
/// Unknown official text remains verbatim and is always searchable.
/// </summary>
internal static class Stm32ChineseUi
{
    private static Dictionary<string,string> Map(string text)=>text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(s=>s.Split('=',2)).ToDictionary(x=>x[0],x=>x[1],StringComparer.OrdinalIgnoreCase);
    private static string Fallback(string token,string? label)=>string.IsNullOrWhiteSpace(label)?token:label.Trim();
    private static readonly Dictionary<string,string> Fields=Map("""
        Basic Parameters=基本参数
        General Parameters=通用参数
        General=通用
        Bit Timings Parameters=位时序参数
        Bit Timing Parameters=位时序参数
        Advanced Parameters=高级参数
        GPIO Settings=GPIO 设置
        GPIO Parameters=GPIO 参数
        Regular channel / 单通道=常规转换通道（单通道）
        ADC_Regular_ConversionMode=ADC 常规转换
        ADC_Injected_ConversionMode=ADC 注入转换
        ADCgroup=ADC 设置
        ADCs_Common_Settings=ADC 公共设置
        ADCsgroup=ADC 公共设置
        Clock Parameters=时钟参数
        Advanced Features=高级功能
        Timing configuration=时序配置
        Timeout configuration=超时配置
        Master Features=主机功能
        Slave Features=从机功能
        msgRam=消息 RAM
        Counter Settings=计数器配置
        Trigger Output (TRGO) Parameters=触发输出 (TRGO) 参数
        Break And Dead Time management=刹车及死区配置
        ADCChannel=ADC 通道
        Regular Conversion=常规转换
        Injected Conversion=注入转换
        Channel Settings=通道设置
        GPIO_Label=用户标签
        PinState=GPIO 输出初始电平
        GPIO_AF=复用功能
        GPIO_Pin=引脚掩码
        GPIOx=GPIO 端口
        PriorityGroup=优先级分组
        PreemptionPriority=抢占优先级
        SubPriority=子优先级
        ForceEnableDMAVector=自动启用 DMA 中断
        Direction=数据方向
        PeriphInc=外设地址递增
        MemInc=存储器地址递增
        PeriphDataAlignment=外设数据宽度
        MemDataAlignment=存储器数据宽度
        Mode=工作模式
        Priority=优先级
        MemBurst=存储器突发传输
        PeriphBurst=外设突发传输
        Request=请求
        RequestNumber=请求数量
        SignalID=触发信号
        Polarity=极性
        SyncSignalID=同步信号
        SyncPolarity=同步极性
        SyncEnable=使能同步
        SyncRequestNumber=同步请求数量
        EventEnable=使能事件
        BaudRate=波特率
        UsartWordLength=数据字长度
        UartWordLength=数据字长度
        UsartMode=收发方向
        UartMode=收发方向
        CalculateBaudRate=波特率
        NSSPolarity=NSS 极性
        FifoThreshold=FIFO 阈值
        ConversionDataManagement=转换数据管理
        WordLength=数据字长度
        StopBits=停止位
        Parity=奇偶校验
        HwFlowCtl=硬件流控制
        OverSampling=过采样
        OneBitSampling=单比特采样
        ClockPrescaler=时钟预分频
        FifoMode=FIFO 模式
        TXFIFOThreshold=TX FIFO 阈值
        RXFIFOThreshold=RX FIFO 阈值
        AutoBaudRateEnable=自动波特率检测
        AutoBaudRateMode=自动波特率检测模式
        DataSize=数据位宽
        CLKPolarity=时钟极性 (CPOL)
        CLKPhase=时钟相位 (CPHA)
        NSS=NSS 管理方式
        NSSPMode=NSS 脉冲模式
        BaudRatePrescaler=波特率分频
        FirstBit=位传输顺序
        TIMode=帧格式
        CRCCalculation=CRC 计算
        CRCPolynomial=CRC 多项式
        CRCLength=CRC 长度
        MasterKeepIOState=主机保持 I/O 状态
        MasterSSIdleness=主机 SS 空闲时间
        MasterInterDataIdleness=主机数据间空闲时间
        MasterReceiverAutoSusp=主机接收自动暂停
        IOSwap=交换输入输出引脚
        ReadyMasterManagement=主机 READY 管理
        ReadyPolarity=READY 极性
        Timing=时序寄存器值
        ClockSpeed=SCL 时钟速度
        I2CSpeed=I2C 总线速率
        I2C_Speed_Mode=总线速度模式
        I2C_Mode=总线速度模式
        Speed=速度
        CustomTiming=自定义时序
        Analog_Filter=模拟滤波器
        I2C_Coeff_DF=数字滤波系数
        I2C_Rise_Time=上升时间
        I2C_Fall_Time=下降时间
        OwnAddress=自身地址
        OwnAddress2Masks=地址 2 掩码
        DutyCycle=占空比
        OwnAddress1=自身地址 1
        OwnAddress2=自身地址 2
        AddressingMode=地址位数
        DualAddressMode=双地址模式
        GeneralCallMode=广播呼叫模式
        NoStretchMode=禁止时钟延展
        OA2Mask=地址 2 掩码
        AnalogFilter=模拟滤波
        DigitalFilter=数字滤波
        RiseTime=上升时间
        FallTime=下降时间
        Resolution=分辨率
        DataAlign=数据对齐
        ScanConvMode=扫描转换模式
        ContinuousConvMode=连续转换模式
        DiscontinuousConvMode=间断转换模式
        NbrOfConversion=转换通道数
        NbrOfDiscConversion=每次间断转换数
        ExternalTrigConv=外部转换触发源
        ExternalTrigConvEdge=外部触发边沿
        SamplingTime=采样时间
        InjectedSamplingTime=注入采样时间
        Channel=通道
        InjectedChannel=注入通道
        Rank=转换位次
        InjectedRank=注入位次
        EOCSelection=转换完成事件选择
        DMAContinuousRequests=DMA 连续请求
        EnableRegularConversion=使能常规转换
        EnableInjectedConversion=使能注入转换
        InjNumberOfConversion=注入转换通道数
        LowPowerAutoWait=低功耗自动等待
        Overrun=过载处理
        OversamplingMode=过采样模式
        OffsetNumber=偏移编号
        Offset=偏移值
        FrameFormat=帧格式
        AutoRetransmission=自动重传
        TransmitPause=发送暂停
        ProtocolException=协议异常处理
        NominalPrescaler=仲裁段预分频
        NominalSyncJumpWidth=仲裁段同步跳转宽度 (SJW)
        NominalTimeSeg1=仲裁段时间段 1
        NominalTimeSeg2=仲裁段时间段 2
        DataPrescaler=数据段预分频
        DataSyncJumpWidth=数据段同步跳转宽度 (SJW)
        DataTimeSeg1=数据段时间段 1
        DataTimeSeg2=数据段时间段 2
        CalculateBaudRateNominal=仲裁段波特率
        CalculateBaudRateData=数据段波特率
        ClockDivider=时钟分频
        StdFiltersNbr=标准 ID 滤波器数量
        ExtFiltersNbr=扩展 ID 滤波器数量
        RxFifo0ElmtsNbr=接收 FIFO 0 元素数量
        RxFifo1ElmtsNbr=接收 FIFO 1 元素数量
        RxFifo0ElmtSize=接收 FIFO 0 元素大小
        RxFifo1ElmtSize=接收 FIFO 1 元素大小
        RxBuffersNbr=接收缓冲区数量
        RxBufferSize=接收缓冲区大小
        TxEventsNbr=发送事件 FIFO 元素数量
        TxBuffersNbr=专用发送缓冲区数量
        TxFifoQueueElmtsNbr=发送 FIFO/队列元素数量
        TxFifoQueueMode=发送 FIFO/队列模式
        TxElmtSize=发送元素大小
        MessageRAMOffset=消息 RAM 偏移
        Prescaler=预分频器 (PSC)
        PrescalerArg=预分频器 (PSC)
        ClockSource=时钟源
        ClockFilter=时钟滤波
        EncoderMode=编码器模式
        TIM_MasterOutputTrigger=主触发输出 (TRGO)
        TIM_MasterSlaveMode=主从模式 (MSM)
        CounterMode=计数模式
        Period=自动重装载值 (ARR)
        ClockDivision=时钟分频
        RepetitionCounter=重复计数器
        AutoReloadPreload=自动重装载预装载
        Pulse=比较值 (CCR)
        OCMode=输出比较模式
        OCPolarity=输出比较极性
        OCFastMode=快速模式
        ICPolarity=输入捕获极性
        ICSelection=输入捕获选择
        ICPrescaler=输入捕获预分频
        ICFilter=输入捕获滤波
        DeadTime=死区时间
        TriggerOutput=触发输出 (TRGO)
        MasterOutputTrigger=主触发输出 (TRGO)
        MasterSlaveMode=主从模式
        HSEState=HSE 状态
        LSEState=LSE 状态
        HSIState=HSI 状态
        LSIState=LSI 状态
        HSE_VALUE=HSE 频率
        LSE_VALUE=LSE 频率
        OSC=高速外部时钟 (HSE)
        OSC32=低速外部时钟 (LSE)
        TimeBase=时基来源
        Debug=调试接口
        """);
    private static readonly Dictionary<string,string> Values=Map("""
        ENABLE=启用
        DISABLE=禁用
        Enabled=启用
        Disabled=禁用
        true=是
        false=否
        GPIO_PIN_RESET=低电平
        GPIO_PIN_SET=高电平
        GPIO_MODE_INPUT=输入模式
        GPIO_MODE_OUTPUT_PP=推挽输出
        GPIO_MODE_OUTPUT_OD=开漏输出
        GPIO_MODE_AF_PP=复用推挽
        GPIO_MODE_AF_OD=复用开漏
        GPIO_MODE_ANALOG=模拟模式
        GPIO_MODE_ANALOG_ADC_CONTROL=ADC 转换模拟模式
        GPIO_MODE_IT_RISING=外部中断（上升沿）
        GPIO_MODE_IT_FALLING=外部中断（下降沿）
        GPIO_MODE_IT_RISING_FALLING=外部中断（双边沿）
        GPIO_MODE_EVT_RISING=外部事件（上升沿）
        GPIO_MODE_EVT_FALLING=外部事件（下降沿）
        GPIO_MODE_EVT_RISING_FALLING=外部事件（双边沿）
        GPIO_NOPULL=无上拉/下拉
        GPIO_PULLUP=内部上拉
        GPIO_PULLDOWN=内部下拉
        GPIO_SPEED_FREQ_LOW=低速
        GPIO_SPEED_FREQ_MEDIUM=中速
        GPIO_SPEED_FREQ_HIGH=高速
        GPIO_SPEED_FREQ_VERY_HIGH=超高速
        GPIO_SPEED_FREQ_2MHz=2 MHz
        GPIO_SPEED_FREQ_10MHz=10 MHz
        GPIO_SPEED_FREQ_50MHz=50 MHz
        DMA_PERIPH_TO_MEMORY=外设到存储器
        DMA_MEMORY_TO_PERIPH=存储器到外设
        DMA_MEMORY_TO_MEMORY=存储器到存储器
        DMA_NORMAL=普通模式
        DMA_CIRCULAR=循环模式
        DMA_PINC_ENABLE=启用
        DMA_PINC_DISABLE=禁用
        DMA_MINC_ENABLE=启用
        DMA_MINC_DISABLE=禁用
        DMA_PRIORITY_LOW=低优先级
        DMA_PRIORITY_MEDIUM=中优先级
        DMA_PRIORITY_HIGH=高优先级
        DMA_PRIORITY_VERY_HIGH=最高优先级
        DMA_FIFOMODE_ENABLE=启用 FIFO
        DMA_FIFOMODE_DISABLE=禁用 FIFO
        DMA_PDATAALIGN_BYTE=字节（8 位）
        DMA_PDATAALIGN_HALFWORD=半字（16 位）
        DMA_PDATAALIGN_WORD=字（32 位）
        DMA_MDATAALIGN_BYTE=字节（8 位）
        DMA_MDATAALIGN_HALFWORD=半字（16 位）
        DMA_MDATAALIGN_WORD=字（32 位）
        UART_PARITY_NONE=无校验
        UART_PARITY_EVEN=偶校验
        UART_PARITY_ODD=奇校验
        USART_PARITY_NONE=无校验
        USART_PARITY_EVEN=偶校验
        USART_PARITY_ODD=奇校验
        UART_MODE_TX=仅发送
        UART_MODE_RX=仅接收
        UART_MODE_TX_RX=发送与接收
        USART_MODE_TX=仅发送
        USART_MODE_RX=仅接收
        USART_MODE_TX_RX=发送与接收
        UART_HWCONTROL_NONE=无流控制
        UART_HWCONTROL_RTS=RTS
        UART_HWCONTROL_CTS=CTS
        UART_HWCONTROL_RTS_CTS=RTS/CTS
        UART_ONE_BIT_SAMPLE_ENABLE=启用单比特采样
        UART_ONE_BIT_SAMPLE_DISABLE=禁用单比特采样
        UART_FIFOMODE_ENABLE=启用 FIFO
        UART_FIFOMODE_DISABLE=禁用 FIFO
        SPI_MODE_MASTER=主机
        SPI_MODE_SLAVE=从机
        SPI_DIRECTION_2LINES=双线全双工
        SPI_DIRECTION_2LINES_RXONLY=双线仅接收
        SPI_DIRECTION_1LINE=单线半双工
        SPI_DIRECTION_2LINES_TXONLY=双线仅发送
        SPI_POLARITY_LOW=空闲低电平
        SPI_POLARITY_HIGH=空闲高电平
        SPI_PHASE_1EDGE=第一个时钟边沿
        SPI_PHASE_2EDGE=第二个时钟边沿
        SPI_NSS_SOFT=软件管理
        SPI_NSS_HARD_INPUT=硬件输入
        SPI_NSS_HARD_OUTPUT=硬件输出
        SPI_FIRSTBIT_MSB=高位先传 (MSB)
        SPI_FIRSTBIT_LSB=低位先传 (LSB)
        SPI_CRCCALCULATION_ENABLE=启用
        SPI_CRCCALCULATION_DISABLE=禁用
        SPI_TIMODE_ENABLE=TI 格式
        SPI_TIMODE_DISABLE=Motorola 格式
        SPI_NSS_PULSE_ENABLE=启用
        SPI_NSS_PULSE_DISABLE=禁用
        I2C_ADDRESSINGMODE_7BIT=7 位地址
        I2C_ADDRESSINGMODE_10BIT=10 位地址
        I2C_DUALADDRESS_ENABLE=启用
        I2C_DUALADDRESS_DISABLE=禁用
        I2C_GENERALCALL_ENABLE=启用
        I2C_GENERALCALL_DISABLE=禁用
        I2C_NOSTRETCH_ENABLE=禁止时钟延展
        I2C_NOSTRETCH_DISABLE=允许时钟延展
        I2C_ANALOGFILTER_ENABLE=启用
        I2C_ANALOGFILTER_DISABLE=禁用
        I2C_DUTYCYCLE_2=低电平/高电平时间比 2
        I2C_DUTYCYCLE_16_9=低电平/高电平时间比 16:9
        I2C_Standard=标准模式
        I2C_Fast=快速模式
        I2C_Fast_Plus=快速增强模式
        ADC_CONVERSIONDATA_DR=存入 DR 寄存器
        ADC_CONVERSIONDATA_DFSDM=DFSDM 模式
        ADC_CONVERSIONDATA_DMA_ONESHOT=DMA 单次传输
        ADC_CONVERSIONDATA_DMA_CIRCULAR=DMA 循环传输
        PARITY_NONE=无校验
        PARITY_ODD=奇校验
        PARITY_EVEN=偶校验
        MODE_TX=仅发送
        MODE_RX=仅接收
        MODE_TX_RX=发送与接收
        ADC_DATAALIGN_RIGHT=右对齐
        ADC_DATAALIGN_LEFT=左对齐
        ADC3_DATAALIGN_RIGHT=右对齐
        ADC3_DATAALIGN_LEFT=左对齐
        FIFOMODE_ENABLE=启用 FIFO
        FIFOMODE_DISABLE=禁用 FIFO
        ADC_SCAN_ENABLE=启用扫描
        ADC_SCAN_DISABLE=禁用扫描
        ADC_EOC_SINGLE_CONV=单次转换完成
        ADC_EOC_SEQ_CONV=序列转换完成
        ADC_SOFTWARE_START=软件触发
        ADC_EXTERNALTRIGCONVEDGE_NONE=无外部触发
        ADC_EXTERNALTRIGCONVEDGE_RISING=上升沿
        ADC_EXTERNALTRIGCONVEDGE_FALLING=下降沿
        ADC_EXTERNALTRIGCONVEDGE_RISINGFALLING=双边沿
        ADC_OVR_DATA_PRESERVED=保留旧数据
        ADC_OVR_DATA_OVERWRITTEN=覆盖旧数据
        ADC_MODE_INDEPENDENT=独立模式
        FDCAN_FRAME_CLASSIC=经典 CAN
        FDCAN_FRAME_FD_NO_BRS=CAN FD（不切换位速率）
        FDCAN_FRAME_FD_BRS=CAN FD（切换位速率）
        FDCAN_MODE_NORMAL=正常模式
        FDCAN_MODE_RESTRICTED_OPERATION=受限运行模式
        FDCAN_MODE_BUS_MONITORING=总线监视模式
        FDCAN_MODE_INTERNAL_LOOPBACK=内部回环
        FDCAN_MODE_EXTERNAL_LOOPBACK=外部回环
        FDCAN_FIFOMODE=FIFO 模式
        FDCAN_QUEUEMODE=队列模式
        FDCAN_TX_FIFO_OPERATION=先进先出 (FIFO)
        FDCAN_TX_QUEUE_OPERATION=队列模式
        TIM_COUNTERMODE_UP=向上计数
        TIM_COUNTERMODE_DOWN=向下计数
        TIM_COUNTERMODE_CENTERALIGNED1=中心对齐模式 1
        TIM_COUNTERMODE_CENTERALIGNED2=中心对齐模式 2
        TIM_COUNTERMODE_CENTERALIGNED3=中心对齐模式 3
        TIM_AUTORELOAD_PRELOAD_ENABLE=启用
        TIM_AUTORELOAD_PRELOAD_DISABLE=禁用
        TIM_OCMODE_PWM1=PWM 模式 1
        TIM_OCMODE_PWM2=PWM 模式 2
        TIM_OCPOLARITY_HIGH=高有效
        TIM_OCPOLARITY_LOW=低有效
        TIM_ICPOLARITY_RISING=上升沿
        TIM_ICPOLARITY_FALLING=下降沿
        TIM_ICPOLARITY_BOTHEDGE=双边沿
        TIM_ICSELECTION_DIRECTTI=直接输入
        TIM_ICSELECTION_INDIRECTTI=间接输入
        TIM_ICSELECTION_TRC=触发控制输入 (TRC)
        RCC_HSE_OFF=关闭 HSE
        RCC_HSE_ON=启用外部晶振
        RCC_HSE_BYPASS=外部时钟旁路输入
        RCC_LSE_OFF=关闭 LSE
        RCC_LSE_ON=启用外部晶振
        RCC_LSE_BYPASS=外部时钟旁路输入
        """);
    private static readonly Dictionary<string,string> Labels=Map("""
        Input=输入
        Output=输出
        Analog=模拟
        Input mode=输入模式
        Analog mode=模拟模式
        Output Push Pull=推挽输出
        Output Open Drain=开漏输出
        Alternate Function Push Pull=复用推挽
        Alternate Function Open Drain=复用开漏
        Rising edge trigger detection=上升沿触发
        Falling edge trigger detection=下降沿触发
        Rising/Falling edge trigger detection=双边沿触发
        Low=低
        Medium=中
        High=高
        Very High=很高
        No pull-up and no pull-down=无上拉/下拉
        Pull-up=上拉
        Pull-down=下拉
        Normal=普通模式
        Circular=循环模式
        Master=主机
        Slave=从机
        Asynchronous=异步
        Synchronous=同步
        Half-Duplex=半双工
        Full-Duplex=全双工
        Transmit Only=仅发送
        Receive Only=仅接收
        Crystal/Ceramic Resonator=晶体/陶瓷谐振器
        Bypass Clock Source=旁路时钟源
        Serial Wire=串行线调试 (SWD)
        Disable=禁用
        Enable=启用
        Internal Clock=内部时钟
        External Clock=外部时钟
        """);
    private static readonly Dictionary<string,string> Modes=Map("""
        Asynchronous=异步串口
        Synchronous=同步串口
        Half_duplex=半双工
        Half_duplex(single_wire_mode)=半双工（单线模式）
        Synchronous Slave=同步从机
        CTS_Only=仅 CTS
        RTS_Only=仅 RTS
        CTS_RTS=CTS/RTS 硬件流控制
        RX_Only_Simplex_Unidirect_Master=单向仅接收主机
        RX_Only_Simplex_Unidirect_Slave=单向仅接收从机
        TX_Only_Simplex_Unidirect_Master=单向仅发送主机
        TX_Only_Simplex_Unidirect_Slave=单向仅发送从机
        Simplex_Bidirectional_Master=双向单线主机
        Simplex_Bidirectional_Slave=双向单线从机
        NSS_Signal_Hard_Input=NSS 硬件输入
        NSS_Signal_Hard_Output=NSS 硬件输出
        IN-TempSens=内部温度传感器
        IN-Vbat=电池电压
        IN-Vrefint=内部参考电压
        SMBus-Alert-mode=SMBus 告警模式
        SMBus-two-wire-Interface=SMBus 双线接口
        Half-Duplex=半双工
        Full_Duplex_Master=全双工主机
        Full_Duplex_Slave=全双工从机
        Half_Duplex_Master=半双工主机
        Half_Duplex_Slave=半双工从机
        Receive_Only_Master=仅接收主机
        Receive_Only_Slave=仅接收从机
        Transmit_Only_Master=仅发送主机
        Transmit_Only_Slave=仅发送从机
        I2C=I2C 模式
        SMBus_Host=SMBus 主机
        SMBus_Device=SMBus 设备
        FDCAN_Activate=启用 FDCAN
        CAN_Activate=启用 CAN
        HSE-External-Oscillator=HSE 外部晶振
        HSE-External-Clock-Source=HSE 外部时钟源（旁路）
        LSE-External-Oscillator=LSE 外部晶振
        LSE-External-Clock-Source=LSE 外部时钟源（旁路）
        Serial_Wire=串行线调试 (SWD)
        SysTick=系统滴答定时器 (SysTick)
        InternalClock=内部时钟
        """);
    public static string Field(string name,string? label=null)
    {
        if(name=="Mode"&&string.Equals(label?.Trim(),"Data Direction",StringComparison.OrdinalIgnoreCase))return "收发方向";
        if(Regex.Match(name,@"^(?<field>OCMode|OCPolarity|ICPolarity|ICSelection|ICFilter|ICPrescaler|Pulse|OCFastMode)(?:_(?:CH)?(?<num>\d+)|_PWM)$") is {Success:true} timer)
            return Field(timer.Groups["field"].Value)+(timer.Groups["num"].Success?" (CH"+timer.Groups["num"].Value+")":"");
        if(name.StartsWith("GPIO_Mode",StringComparison.Ordinal))return "GPIO 模式";
        if(name.StartsWith("GPIO_Speed",StringComparison.Ordinal))return "输出速度";
        if(name.StartsWith("GPIO_Pu",StringComparison.Ordinal))return "上下拉配置";
        return Fields.GetValueOrDefault(name)??Fields.GetValueOrDefault(label?.Trim()??"")??Fallback(name,label);
    }
    public static string Group(string name)=>string.IsNullOrWhiteSpace(name)?"通用参数":Field(name);
    public static string Value(string value,string? label=null)
    {
        if(Values.TryGetValue(value,out var mapped))return mapped;
        if(Regex.Match(value,@"^(?:(?:UART|USART)_)?WORDLENGTH_(\d+)B$") is {Success:true} word)return word.Groups[1].Value+" 位（启用校验时含校验位）";
        if(Regex.Match(value,@"^(?:(?:UART|USART)_)?STOPBITS_(1|2|0_5|1_5)$") is {Success:true} stop)return stop.Groups[1].Value.Replace('_','.')+" 位停止位";
        if(Regex.Match(value,@"^(?:UART|USART)_OVERSAMPLING_(\d+)$") is {Success:true} over)return over.Groups[1].Value+" 倍过采样";
        if(Regex.Match(value,@"^SPI_DATASIZE_(\d+)BIT$") is {Success:true} bits)return bits.Groups[1].Value+" 位";
        if(Regex.Match(value,@"^SPI_BAUDRATEPRESCALER_(\d+)$") is {Success:true} div)return "÷"+div.Groups[1].Value;
        if(Regex.Match(value,@"^ADC(?:3)?_RESOLUTION_(\d+)B$") is {Success:true} res)return res.Groups[1].Value+" 位";
        if(Regex.Match(value,@"^ADC(?:3)?_SAMPLETIME_(\d+)CYCLES?(?:_(\d+))?$") is {Success:true} sam)return sam.Groups[1].Value+(sam.Groups[2].Success?"."+sam.Groups[2].Value:"")+" 个 ADC 时钟周期";
        if(Regex.Match(value,@"^ADC_CHANNEL_(\d+)$") is {Success:true} ch)return "通道 "+ch.Groups[1].Value;
        if(Regex.Match(value,@"^FDCAN_DATA_BYTES_(\d+)$") is {Success:true} len)return len.Groups[1].Value+" 字节";
        if(Regex.Match(value,@"^FDCAN_CLOCK_DIV(\d+)$") is {Success:true} canDiv)return "内核时钟 ÷"+canDiv.Groups[1].Value;
        if(value.StartsWith("NVIC_PRIORITYGROUP_",StringComparison.Ordinal)&&Regex.Match(label??"",@"^(\d+) bits? for pre-emption priority\s+(\d+) bits? for subpriority$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) is {Success:true} g)
            return g.Groups[1].Value+" 位抢占 / "+g.Groups[2].Value+" 位子优先级";
        return Labels.GetValueOrDefault(label?.Trim()??"")??Labels.GetValueOrDefault(value)??Fallback(value,label);
    }
    public static string Mode(string name,string? label=null)
    {
        if(Modes.TryGetValue(name,out var mapped))return mapped;
        if(Regex.Match(name,@"^IN(\d+)(?:-(Single-Ended|Differential))?$") is {Success:true} m)
            return "输入通道 "+m.Groups[1].Value+(m.Groups[2].Value switch{"Single-Ended"=>"（单端）","Differential"=>"（差分）",_=>""});
        return Labels.GetValueOrDefault(label?.Trim()??"")??Fallback(name,label);
    }
    public static string WithToken(string caption,string token)=>caption==token||token.Length==0?caption:caption+" · "+token;
    public static string Signal(string name)
    {
        if(name.Length==0)return "未分配";
        string? caption=name switch{"GPIO_Input"=>"GPIO 输入","GPIO_Output"=>"GPIO 输出","GPIO_Analog"=>"GPIO 模拟模式",
            "LPGPIO_Input"=>"低功耗 GPIO 输入","LPGPIO_Output"=>"低功耗 GPIO 输出","EVENTOUT"=>"事件输出",_=>null};
        if(caption is not null)return WithToken(caption,name);
        if(name.StartsWith("GPIO_EXTI",StringComparison.Ordinal))return WithToken("外部中断",name);
        return name; // alternate-function signal IDs (e.g. USART1_TX, PA9) never renamed
    }
    public static string Pin(Stm32PinChoice pin)=>pin.Value.StartsWith("GPIO_",StringComparison.Ordinal)||pin.Value.StartsWith("LPGPIO_",StringComparison.Ordinal)||pin.Value=="EVENTOUT"
        ?Signal(pin.Value):pin.Caption;

    public static bool Matches(string query,Stm32OfficialParameter p,string value="")=>query.Length==0||
        new[]{p.Name,p.Label,p.Group,p.Description,Field(p.Name,p.Label),Group(p.Group),value,Value(value)}
            .Any(s=>s.Contains(query,StringComparison.OrdinalIgnoreCase))||
        p.Choices.Any(c=>c.Value.Contains(query,StringComparison.OrdinalIgnoreCase)||c.Label.Contains(query,StringComparison.OrdinalIgnoreCase)||
            Value(c.Value,c.Label).Contains(query,StringComparison.OrdinalIgnoreCase));
    public static string Interrupt(string id,string? label)
    {
        // Only well-known, unambiguous English suffixes are translated; the IRQ identifier remains visible.
        if(label is not null&&Regex.Match(label,@"^(?<peripheral>[A-Za-z0-9_ /+,-]+) global interrupt$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)is{Success:true} m)
            return m.Groups["peripheral"].Value+" 全局中断";
        if(label is not null&&Regex.Match(label,@"^(?<peripheral>[A-Za-z0-9_ /+,-]+) interrupt(?: (?<number>\d+))?$",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant)is{Success:true} n)
            return n.Groups["peripheral"].Value+" 中断"+(n.Groups["number"].Success?" "+n.Groups["number"].Value:"");
        return Fallback(id,label);
    }
    public static TextBlock Caption(string text,string token,string? original=null)
    {
        var t=new TextBlock{Text=text,TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12};
        ToolTip.SetTip(t,token+(string.IsNullOrWhiteSpace(original)||original==token?"":"\n"+original));return t;
    }
    public static FuncDataTemplate<Stm32OfficialChoice> EnumTemplate()=>new((choice,_)=>choice is null?
        Caption("",""):Caption(Value(choice.Value,choice.Label),choice.Value,choice.Label));
}
