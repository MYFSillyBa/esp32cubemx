# ESP32CubeMX

面向 ESP32 的独立可视化配置工具。C# / .NET 10 + Avalonia 构建桌面界面，生成标准 ESP-IDF C 工程。

## 当前版本 v0.1.3

已有功能包含 10 个正式 ESP-IDF 5.5 目标的 GPIO 数据、12 种芯片物理封装、5 种 WROOM 模组图形、引脚映射、基础资源检查、时钟参数、外设初始化、Flash 分区、FreeRTOS 任务、Wi-Fi/BLE 基础初始化、附加 Kconfig、工程生成及自动更新。工作台采用外设资源、模式参数和物理引脚图联动的独立工程配置布局，按官方封装尺寸、间距和焊盘位置绘制，支持缩放、拖动、点击以及物理引脚数据导出。

这是持续开发的早期版本。部分芯片特殊外设、完整时钟树联动、驱动配置覆盖率、SDK 包管理、更多模组和开发板库仍待实现。

## 本地运行

1. 安装 .NET 10 SDK，并准备 ESP-IDF 5.5.4（包含官方工具链及其运行环境）。
2. 执行以下命令。

~~~powershell
dotnet run --project src/ESP32CubeMX.Desktop
~~~

软件内选择目标芯片、引脚、外设及参数，保存 .espmx 文件，点击生成代码选择目标目录。生成后的 main/main.c 留给业务逻辑，自动生成的组件文件若被修改，下一次生成会提示冲突并保留修改。生成工程可直接由外部 ESP-IDF 开发环境打开。

Windows 安装程序默认勾选创建桌面快捷方式，并在安装完成页提供打开 ESP32CubeMX 的选项。

顶栏只保留“设置”入口，芯片资料、检查更新、GitHub/Gitee 项目仓库和开发者个人主页集中在设置窗口中展示。界面采用浅色 Fluent 风格；更新下载在窗口内显示进度条、百分比、已下载大小和总大小，并支持取消。应用、窗口、安装程序和快捷方式统一使用黄底 MX 图标。发布输出为包含完整运行文件的多文件目录，安装包仍打包为一个 Setup.exe。

## CLI

~~~powershell
dotnet run --project src/ESP32CubeMX.Cli -- chips
dotnet run --project src/ESP32CubeMX.Cli -- validate project.espmx
dotnet run --project src/ESP32CubeMX.Cli -- generate project.espmx output-directory
dotnet run --project src/ESP32CubeMX.Cli -- pinout project.espmx pinout.csv
~~~

## 测试与发布

~~~powershell
dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/smoke
dotnet run --project tests/ESP32CubeMX.Smoke -- artifacts/idf-smoke --idf
.\scripts\Build-Installer.ps1 -Makensis 'C:\Program Files (x86)\NSIS\makensis.exe'
~~~

更新器检查 GitHub Release 和 Gitee updates/latest.json，校验安装包大小和 SHA-256 后安装。发布资产使用固定文件名 ESP32CubeMX-Setup.exe，支持 v主.次.修订 三段版本。Gitee 更新清单使用 tag、size、sha256、notes、force_update 字段。

## 数据资料

- [ESP-IDF SoC 源码](https://github.com/espressif/esp-idf/tree/v5.5.4/components/soc)
- [Espressif 官方 KiCad 符号数据](https://github.com/espressif/kicad-libraries/tree/d5b68fd9269c639b3a60681e00b91df33b4db4a3/symbols)
- [STM32CubeMX 工作流参考](https://dev.st.com/stm32cube-docs/stm32cubemx/6.19.0/en/docs/markup/CubeMX_UserManual/chapters/04_4_stm32cubemx_user_interface.html)
- [ESP-IDF GPIO 官方手册](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-reference/peripherals/gpio.html)
- [ESP-IDF 工程构建系统](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-guides/build-system.html)

## 仓库

- [GitHub](https://github.com/MYFSillyBa/esp32cubemx)
- [Gitee](https://gitee.com/myfsillyb/esp32cubemx)
