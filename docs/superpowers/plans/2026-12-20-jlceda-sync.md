# 嘉立创EDA原理图插件与同步 Implementation Plan

> **For agentic workers:** Execute inline in this session. Use the approved spec at `docs/superpowers/specs/2026-12-20-jlceda-sync-design.md`. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 交付真正的嘉立创EDA专业版扩展插件 ESP32CubeMX Connector，并让 ESP32CubeMX 可以从嘉立创EDA首次导入原理图、之后随时点“从嘉立创更新”做增量同步。

**Architecture:** 嘉立创EDA专业版扩展通过 `sch_PrimitiveComponent` / 引脚 / 网络 API 读取当前编辑器的全部原理图页，生成版本化快照 JSON；扩展导出只读函数和说明菜单。ESP32CubeMX 通过专业版内置本地 CLI/桥接定位编辑器会话并调用该扩展函数，把快照交给 Core 识别引擎；识别结果在预览窗口确认后，以三方合并写入现有 `ProjectConfig`，同步基准也持久化在工程文件的可选字段中。

**Tech Stack:** TypeScript + `@jlceda/pro-api-sdk` / `.eext`；C# .NET 10 Core + Avalonia Desktop；现有 `ProjectConfig`、`PinAllocator`、`ConfigValidator`、`ProjectGenerator`；PowerShell 发布脚本。

## Global Constraints

- 嘉立创EDA专业版桌面客户端最低版本 v4.1.70；本机 4.1.128 用于联调。
- 插件只读：不写回原理图、不自动保存用户工程、不联网上传。
- 只做 嘉立创EDA → ESP32CubeMX 单向同步；软件中的手工修改不回写原理图。
- 首次导入和更新都以用户确认的预览为门；取消或失败不得修改工程或同步基准。
- 手动改过/锁定的字段不能被覆盖；当前值、上次基准、最新建议三者比较。
- 识别分为“确定 / 推测 / 未识别”；推测项默认不勾选。
- 插件详情说明必须包含安装/使用方法、支持的 EDA 版本和 ESP32CubeMX 的 GitHub/Gitee 下载方式。
- 不读取、输出或修改用户 API 密钥；导入流程不依赖 AI 服务。
- 新版本：ESP32CubeMX v0.6.0，扩展 v0.1.0。

---

### Task 1: 建立可安装的嘉立创EDA专业版插件并打通只读快照

**Files:**
- Create `extensions/jlceda-esp32cubemx/` from `artifacts/research/pro-api-sdk/` template（不带 `.git`、`node_modules`）
- Create/modify `extensions/jlceda-esp32cubemx/extension.json`, `src/index.ts`, `src/snapshot.ts`
- Create `extensions/jlceda-esp32cubemx/README.md`

**Steps:**
- [ ] 把模板源码与构建配置复制进仓库，填写 `extension.json` 的 name=`esp32cubemx-connector`、displayName=`ESP32CubeMX Connector`、固定 UUID、版本 `0.1.0`、中文描述、分类 `Schematic`，启用 `sch` 菜单。
- [ ] 实现 `readSchematicSnapshot`：读取全部原理图页的元件（位号、器件名、封装名/标识、引脚图元 ID）、各引脚（编号、名称、网络）及网络；组装 `schema="esp32cubemx.jlceda-snapshot/1"` 的 JSON。返回 JSON 字符串，不依赖界面当前页。
- [ ] 提供 `showGuide` 菜单处理函数：弹出使用说明和软件下载链接（GitHub/Gitee Releases + `ESP32CubeMX-Setup.exe`）。
- [ ] `npm install && npm run build` 生成 `build/dist/esp32cubemx-connector_v0.1.0.eext`；在专业版扩展管理器中导入/启用（或确认本地开发模式）。
- [ ] 用 `lceda-pro session list`、`functions --session`、`invoke --session ...` 验证能定位到该扩展并拿到合法快照；没有可打开工程时用专业版 API 创建/保存一个测试 `.eprj3`。
- [ ] `npm run lint` 通过并提交插件源码、构建产物。

**Interfaces:**
- Plugin export: `async function readSchematicSnapshot(): Promise<string>`（JSON 字符串）。
- Plugin export: `function showGuide(): void`。
- 扩展 UUID 固定后写入 ESP32CubeMX 的桥接常量。

### Task 2: 快照模型、解析、指纹

**Files:**
- Create `src/ESP32CubeMX.Core/SchematicSnapshot.cs`
- Modify `tests/ESP32CubeMX.Smoke/Program.cs`

**Interfaces:**
- `public sealed record SchematicPin(string Number,string Name,string? Net);`
- `public sealed record SchematicComponent(string Reference,string Name,string? Footprint,IReadOnlyList<SchematicPin> Pins);`
- `public sealed record SchematicSnapshot(string Schema,string ProjectId,string ProjectName,string? SchematicUuid,string? ClientVersion,DateTimeOffset CapturedAt,IReadOnlyList<SchematicComponent> Components,IReadOnlyList<SchematicNet> Nets,string Hash);`
- `public static class SchematicSnapshotReader { public static SchematicSnapshot Parse(string json); public static string Hash(string canonical); }`

**Steps:**
- [ ] 写失败冒烟断言：解析包含 U1（ESP32-S3-WROOM-1）、CH340、两个引脚网络和一条共享 UART 网络的示例 JSON；确认按 schema 校验、重复/空网络与缺失引脚数组被规范化，未知 schema 拒绝，内容相同哈希相同、改网络后哈希变化。
- [ ] 实现 `SchematicSnapshot.cs`：JSON 反序列化、schema 版本检查、组件/网络去重、按 `ref.pin` 构造网络节点、SHA-256 规范化哈希。
- [ ] 增加文件/剪贴板 JSON 快照导入所需的公共解析入口（供 UI 兜底）。
- [ ] 运行冒烟（新断言通过）并提交。

### Task 3: 本地识别引擎（主控、GPIO、常见外设）

**Files:**
- Create `src/ESP32CubeMX.Core/SchematicRecognizer.cs`
- Create `src/ESP32CubeMX.Core/SchematicImportModels.cs`
- Modify `tests/ESP32CubeMX.Smoke/Program.cs`

**Interfaces:**
```csharp
public enum SchematicConfidence { Confirmed, Probable, Unidentified }
public sealed record SchematicControllerCandidate(string Target, string PackageId, string DisplayName, string Evidence, int Score);
public sealed record SchematicProposal(string Id, string Category, string Title, string Detail, string Evidence, SchematicConfidence Confidence, JsonObject? Payload);
public sealed class SchematicRecognitionResult {
    public SchematicSnapshot Snapshot;
    public IReadOnlyList<SchematicControllerCandidate> Controllers;
    public IReadOnlyList<SchematicProposal> Proposals;
    public IReadOnlyList<string> Warnings;
}
public static class SchematicRecognizer {
    public static SchematicRecognitionResult Recognize(SchematicSnapshot snapshot);
}
```

**Steps:**
- [ ] 先写单元断言：ESP32-S3-WROOM-1 匹配 Target=esp32s3、对应封装；GPIO 模拟引脚映射到正确 GPIO 并排除 GND/VDD/EN；CH340 + 两个网络识别为 UART TX/RX；SDA/SCL 识别为 I2C；按键到 GND 建议输入上拉，LED 经电阻到 GND 建议输出；ADC 引脚建议 `ADC1_CHn`。
- [ ] 实现主控匹配：遍历现有 `ChipCatalog.All` 与 `PackageCatalog`，按规范化器件名/封装名/引脚数和 GPIO 引脚名称命中评分；返回多候选。
- [ ] 实现引脚映射：优先用位号+引脚号匹配封装，其次按引脚名/GPIO 名匹配；为每个已连接 GPIO 生成确定/推测建议和证据；跳过保留/非 GPIO 引脚并给出警告。
- [ ] 实现规则：UART（USB-UART 桥或信号级 TX/RX 网络）、I²C（SDA/SCL）、SPI（SCLK/MOSI/MISO/CS）、按键/LED/ADC。每条都映射到现有 `PinAssignment` / `PeripheralConfig` 结构，不创建当前芯片不支持的实例或引脚功能；无法映射的项生成待确认/警告而不是猜测。
- [ ] 运行识别测试并提交。

### Task 4: 首次导入方案与更新合并

**Files:**
- Create `src/ESP32CubeMX.Core/SchematicSyncPlanner.cs`
- Modify `src/ESP32CubeMX.Core/Models.cs`（新增可选的嘉立创EDA来源/同步基准字段）
- Modify `tests/ESP32CubeMX.Smoke/Program.cs`

**Interfaces:**
```csharp
public sealed class SchematicSyncState { ProjectId, ProjectName, ControllerRef, Target, PackageId, SnapshotHash, LastSyncedAt, AppliedPlanJson }
public static List<SchematicProposal> PlanFirstImport(SchematicRecognitionResult r, string controllerRef);
public static SchematicUpdatePlan PlanUpdate(ProjectConfig current, SchematicRecognitionResult latest);
```

**Steps:**
- [ ] 写冒烟断言：首次导入生成新 `ProjectConfig`（名称清理到合法工程名、Target/Package）、高置信度建议直接选中、推测建议待确认、应用后保存 `SchematicSyncState`；第二次更新只出现新增/变更/删除；手动修改/锁定字段默认保留并标冲突；自动生成项被用户改过时不删除；无变更时结果为空；`ProjectConfig` 往返保存保留同步基准。
- [ ] 实现 `SchematicSyncPlanner`：首次方案生成、字段级三方合并、删除规则、冲突条目、同步基准读写；不修改输入 `current`，生成可测试的“应用到工程”函数。
- [ ] 每个方案保留原 `PinAssignment`/`PeripheralConfig` 友好的 payload 和人类可读说明；实例/功能分配继续复用 `PinAllocator` 与 `ConfigValidator`。
- [ ] 实现“无变化”判断和快照哈希未变时快速路径。
- [ ] 运行冒烟并提交。

### Task 5: 软件侧本地桥与插件函数调用

**Files:**
- Create `src/ESP32CubeMX.Core/JlcEdaBridge.cs`（或 Desktop 中类似职责文件）
- Modify `AppSettings.cs`（可选的用户配置 EDA CLI 路径）
- Modify `tests/ESP32CubeMX.Smoke/Program.cs`（可注入假 CLI 的运行器测试）

**Interfaces:**
- `Task<IReadOnlyList<JlcEdaSession>> ListSessionsAsync(CancellationToken)`：定位 `lceda-pro`（PATH、注册路径、设置中的自定义路径），解析 `session list` 的统一 JSON 结果。
- `Task<SchematicSnapshot> ReadSchematicAsync(string sessionId, CancellationToken)`：调用 `functions --session` 找到插件，或是直接用 `invoke --session <id> --ext-uuid <uuid> --fn readSchematicSnapshot --timeout <ms>`，解析返回的 JSON。
- `JlcEdaBridgeException` 带中文用户可操作错误（未安装/未启动/无窗口/未装插件/多窗口/超时/格式错误）。

**Steps:**
- [ ] 封装一个只负责运行 CLI 并解析 JSON 的小型进程适配器，便于测试注入；不要把用户特定安装盘符硬编码。
- [ ] 实现进程超时、取消、路径自动发现和错误消息；只传只读函数名，不传任意脚本。
- [ ] 写测试：用假 CLI 输出验证多会话解析、插件缺失提示、快照 JSON 解析、超时；实机测试会话调用由 Task 1 的 CLI 探针完成。
- [ ] 提交。

### Task 6: 软件界面：导入、更新预览、应用与撤销

**Files:**
- Create `src/ESP32CubeMX.Desktop/SchematicImportWindow.cs` / `MainWindowSchematic.cs`
- Modify `WelcomePage.cs`、`MainWindow.cs`（工具栏入口、关闭/撤销、刷新状态）、`AppIntegration.cs` 如需

**Steps:**
- [ ] 欢迎页新增“从嘉立创EDA导入”按钮；工作台工具栏新增“从嘉立创更新”；打开模态预览窗口（可先选窗口/主控）。
- [ ] 预览窗口按来源、主控候选、引脚、外设、冲突/警告分区显示证据与置信度；确定项默认勾选、推测项默认不勾选；主控未选、读取失败、无可应用项时禁用应用。
- [ ] 应用首导：以选中的主控/封装创建工程，应用勾选项，记录来源/基准；应用更新：调用三方合并，对冲突逐项选择，确认后作为一次撤销单元应用；同步失败/取消无副作用。
- [ ] 首次导入也可从 JSON 快照文件读取；错误消息提供插件说明入口。
- [ ] 做桌面真实走查：无 EDA/无会话/模拟快照、首次导入、改原理图后的更新、冲突保留、取消/撤销。
- [ ] 提交。

### Task 7: 插件详情页、使用说明与下载入口

**Files:**
- Create/Modify `extensions/jlceda-esp32cubemx/README.md`
- Modify `README.md`、`ReleaseNotes.md`、`src/ESP32CubeMX.Desktop/ESP32CubeMX.Desktop.csproj`、`installer/ESP32CubeMX.nsi`
- Possibly add `docs/jlceda-plugin-guide.md`

**Steps:**
- [ ] 插件详情说明：支持的 EDA 版本、安装 `.eext` 的步骤、首次导入/更新步骤、识别范围与限制、软件下载的 GitHub/Gitee Releases 链接。
- [ ] 把插件 `.eext` 和说明复制到发布目录/安装包可选组件中，供软件用户直接取得。
- [ ] 软件版本 0.6.0、插件 0.1.0，中文释放说明包含新功能与已知限制。
- [ ] 构建正式 `ESP32CubeMX-Setup.exe`；执行安装器与插件包的最终验证。
- [ ] 提交、打标签、推送 GitHub/Gitee，发布两端 Release，更新 `updates/latest.json` 并校验元数据。

## 验证命令

```powershell
dotnet build ESP32CubeMX.sln -c Release --nologo -v minimal
dotnet run --project tests/ESP32CubeMX.Smoke -c Release --no-build -- artifacts/smoke-jlc
dotnet run --project tests/ESP32CubeMX.Smoke -c Release --no-build -- artifacts/smoke-jlc-idf --idf
# 插件
cd extensions/jlceda-esp32cubemx
npm install
npm run lint
npm run build
# CLI 探针
& 'D:\lceda-pro\lceda-pro.exe' session list
```

## 自检

- 规格覆盖：Task 1 插件/只读快照/详情，Task 2 快照，Task 3 识别与证据，Task 4 三方合并/持久化，Task 5 本地桥，Task 6 界面，Task 7 文档/下载/发布。
- 没有未决占位内容；接口使用同一套 C# 提案/同步状态定义。
- 安全：只读插件、只调用固定函数、本机通信、无密钥。
