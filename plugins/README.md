# ESP32CubeMX 插件

- [jlceda-esp32cubemx](jlceda-esp32cubemx/README.md)：嘉立创EDA专业版扩展 **ESP32CubeMX Connector** 的源码、构建配置、详情说明和使用步骤。
- [release/esp32cubemx-connector_v0.2.0.eext](release/esp32cubemx-connector_v0.2.0.eext)：可直接在嘉立创EDA专业版「扩展管理器 → 导入」中安装的发布包。

构建插件：

```powershell
cd plugins/jlceda-esp32cubemx
npm install
npm run lint
npx tsc --noEmit
npm run build
```

构建产物位于 `plugins/jlceda-esp32cubemx/build/dist/`（构建目录被 Git 忽略）；用于发布的副本放在 `plugins/release/`。

软件下载地址见插件详情说明：[GitHub Releases](https://github.com/MYFSillyBa/esp32cubemx/releases/latest) / [Gitee Releases](https://gitee.com/myfsillyb/esp32cubemx/releases)。
