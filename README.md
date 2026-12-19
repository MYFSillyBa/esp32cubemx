# ESP32CubeMX

面向 ESP32 的独立可视化配置工具。C# / .NET 10 + Avalonia 构建桌面界面，使用官方 ESP-IDF 生成、编译和烧录 C 固件。

## 当前版本 v0.1.0

已有功能包含 10 个正式 ESP-IDF 5.5 目标的逻辑 GPIO 数据、引脚映射、基础资源检查、时钟参数、外设初始化、Flash 分区、FreeRTOS 任务、Wi-Fi/BLE 基础初始化、附加 Kconfig、工程生成及自动更新。GPIO 数据以 ESP-IDF 5.5.4 soc_caps.h、adc_channel.h 和各目标 GPIO 文档为基础；实体封装、模组、开发板的引出限制后续逐步扩充。

这是持续开发的早期版本。部分芯片特殊外设、完整时钟树联动、驱动配置覆盖率、SDK 包管理、更多模组和开发板库仍待实现。

## 本地运行

1. 安装 .NET 10 SDK，并准备 ESP-IDF 5.5.4（包含官方工具链及其运行环境）。
2. 执行以下命令。

~~~powershell
dotnet run --project src/ESP32CubeMX.Desktop
~~~

软件内选择目标芯片、引脚、外设及参数，保存 .espmx 文件，点击生成代码选择目标目录。生成后的 main/main.c 留给业务逻辑，自动生成的组件文件若被修改，下一次生成会提示冲突并保留修改。编译与烧录调用选定的 ESP-IDF 环境；串口监视默认 115200。

## CLI

~~~powershell
dotnet run --project src/ESP32CubeMX.Cli -- chips
dotnet run --project src/ESP32CubeMX.Cli -- validate project.espmx
dotnet run --project src/ESP32CubeMX.Cli -- generate project.espmx output-directory
dotnet run --project src/ESP32CubeMX.Cli -- build project.espmx output-directory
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
- [ESP-IDF GPIO 官方手册](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-reference/peripherals/gpio.html)
- [ESP-IDF 工程构建系统](https://docs.espressif.com/projects/esp-idf/en/release-v5.5/esp32/api-guides/build-system.html)

## 仓库

- [GitHub](https://github.com/MYFSillyBa/esp32cubemx)
- [Gitee](https://gitee.com/myfsillyb/esp32cubemx)
