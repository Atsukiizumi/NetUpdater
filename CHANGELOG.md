# 更新日志

记录每个版本的改动。版本号对应 `Directory.Build.props` 里的 `<Version>`。

格式参考 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/)。

## [未发布]

### 变更

- 客户端库 `NetUpdater.Client` 增加目标框架 net45：.NET Framework 4.5 的老程序也能引用（它们引用不了 netstandard2.0）。两个框架的产物分别输出到 `bin\<配置>\net45\` 和 `bin\<配置>\netstandard2.0\`。
- `UpdateManager.InstallDirectory` 取默认程序目录的方式从 `AppContext.BaseDirectory` 换成 `AppDomain.CurrentDomain.BaseDirectory`（`AppContext` 在 .NET Framework 4.5 不是公开类型）。
- 检查和下载时，更新服务器返回的错误码说成人话（版本号格式不对 400、应用停用 403、更新包被撤回 410、请求太频繁 429、服务器故障 5xx），括号里带上服务器给的 code 和说明。应用登记了但后台还没发布过完整包（404 `no_release`）单独报「还没有发布本应用的更新包」。自检增加到 188 项。

## [1.0.0] - 2026-12-07

首个版本。

### 新增

- **客户端库 `NetUpdater.Client`**（netstandard2.0，不依赖第三方包）：
  - `UpdateManager`：向更新源检查版本、下载（HTTP 或本地 / 共享目录）并校验 SHA256、把更新器启动起来。
  - 两个更新源：`GinUpdateAdminSource`（更新后台的 HTTP 接口）和 `ManifestUpdateSource`（静态清单文件，不需要服务端程序）。可以自己实现 `IUpdateSource`。
  - `UpdatePackager` 打包（完整包 / 补丁包）、`UpdatePublisher` 发布到更新后台。
- **独立更新器 `NetUpdater.exe`**（.NET Framework 4.8，单个 exe）：
  - 校验 → 解压 → 核对清单 → 计算变更 → 备份 → 替换，失败自动恢复。
  - 安装规则（`ApplyRules`）：受保护路径永远不动；用户改过的文件保留；可选按扩展名清理旧文件；备份保留份数。
  - 任务文件（`UpdateJob`）：任何语言写的程序都能用，不需要引用库。
  - 试运行（`dryRun`）：只报出将要写入和删除的文件。
  - 结果可以写成 `key=value` 或 JSON；无界面模式（`--headless`）。
- **命令行工具 `NetUpdater.Tools`**：`pack`、`publish`、`manifest add|show`、`verify`、`apply`。
- **自检 `NetUpdater.Tests`**：184 项检查，覆盖更新后台接口、下载校验、打包、完整 / 补丁安装、保护规则、备份与回滚、真正的更新器进程、发布、静态清单、命令行工具。

### 已知限制

- 只支持 Windows，目前只在 .NET Framework 4.8 上测试过。
- 没有签名机制，更新包的完整性靠更新源给出的 SHA256。
- 补丁包只做到“只下发变化的文件”，没有二进制差分。
