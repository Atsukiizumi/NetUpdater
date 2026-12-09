# NetUpdater

给 Windows 桌面程序用的自动更新组件：主程序检查版本、下载更新包，独立的更新器在主程序退出后替换文件，再重新启动主程序。替换前先备份，任何一步失败自动恢复，用户数据和用户改过的文件不碰。

**English** — An auto-update component for Windows desktop apps: a client library (check, download, verify), a standalone updater exe that swaps the files after the host program exits (backup, rollback, restart), command-line tools for packaging and publishing, and a 188-check self-test. Updates come from an HTTP API (tested with a Gin Update Admin style backend) or from a static manifest file on any web server or shared folder, so no server-side code is required. .NET Framework 4.8 (updater exe), netstandard2.0 and .NET Framework 4.5 (library), no third-party dependencies. The documentation is in Chinese. Licensed under a custom non-commercial license, see [LICENSE](LICENSE).

## 组成

| 工程 | 产物 | 作用 |
|---|---|---|
| `src/NetUpdater.Client` | `NetUpdater.Client.dll`（netstandard2.0 / net45） | 客户端库：检查版本、下载并校验、打包、发布、启动更新器。不依赖任何第三方包 |
| `src/NetUpdater` | `NetUpdater.exe`（.NET Framework 4.8） | 独立更新器：单个 exe，不依赖任何 dll。等主程序退出后替换文件，再重新启动主程序 |
| `src/NetUpdater.Tools` | `NetUpdater.Tools.exe` | 命令行工具：`pack` 打包、`publish` 发布、`manifest` 维护静态清单、`verify` 校验更新包、`apply` 手工安装 |
| `tests/NetUpdater.Tests` | `NetUpdater.Tests.exe` | 自检，188 项检查，不依赖测试框架 |

## 特点

- **不需要服务端程序**：更新源可以是一个 HTTP 接口（开发时对接的是 Gin Update Admin 这类后台），也可以是放在任意 HTTP 服务器或共享目录上的一个静态清单文件。
- **更新器独立**：`NetUpdater.exe` 被复制到用户目录运行，可以替换安装目录里的全部文件，包括它自己在安装目录里的那一份。
- **不碰用户数据**：受保护路径永远不写不删；用户改过的文件（模板、配置）保留不覆盖。哪些路径受保护由主程序自己定。
- **可校验、可恢复**：整个更新包和包里的每个文件都校验 SHA256；替换前备份，任何一步失败自动恢复成更新前的样子。
- **支持补丁包**：只下发变化的文件，适合带宽小的内网。
- **任何语言都能接**：不引用库也可以，写一个任务文件交给更新器就行。

## 三种用法

| 场合 | 做法 |
|---|---|
| .NET 程序 | 引用 `NetUpdater.Client`，几行代码完成检查、下载、启动更新器 |
| 其它语言写的程序 | 自己检查和下载，然后写一个 `update-job.json`，启动 `NetUpdater.exe apply --job …` |
| 只想打包、发布 | 用 `NetUpdater.Tools.exe`，详见[命令行工具](docs/tools.md) |

### 引用客户端库

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using NetUpdater;

public static class UpdateExample
{
    public static async Task CheckAndUpdateAsync(IProgress<DownloadProgress> progress)
    {
        var options = new UpdateOptions
        {
            AppName = "MyApp",
            CurrentVersion = "1.0.0",
            InstallDirectory = AppContext.BaseDirectory,
            RestartFileName = "MyApp.exe",
            // 安装规则：数据目录不动，插件模板用户改过就保留
            Rules = new ApplyRules
            {
                ProtectedPaths = new[] { "Data", "config", "log" },
                KeepIfModifiedPatterns = new[] { "plugins/*/templates/**" },
                StaleExtensions = new[] { ".dll", ".exe", ".pdb", ".config" }
            },
            // 更新源二选一：静态清单文件，或更新后台
            Source = new ManifestUpdateSource { Location = @"\\fileserver\updates\MyApp\releases.json" }
            // Source = new GinUpdateAdminSource { ServerUrl = "http://更新服务器:端口", AppId = "应用ID" }
        };

        using (var updater = new UpdateManager(options))
        {
            UpdateCheckResult check = await updater.CheckAsync();
            if (!check.Succeeded || !check.Info.IsAvailable) return;
            string package = await updater.DownloadAsync(check.Info, progress, CancellationToken.None);
            // 更新器会等本进程退出，替换文件，再带 --updated <新版本> 重新启动本程序
            updater.StartUpdater(package, check.Info);
            // 到这里主程序必须马上退出
        }
    }
}
```

`NetUpdater.exe`（和旁边的 `NetUpdater.exe.config`）要和主程序放在同一目录，它随更新包一起分发。完整的字段说明、任务文件格式和注意事项见[接入方法](docs/integration.md)。

## 发一个版本

```
NetUpdater.Tools.exe pack <程序目录> MyApp-1.1.0.zip --version 1.1.0 --rules rules.json
NetUpdater.Tools.exe verify MyApp-1.1.0.zip
NetUpdater.Tools.exe manifest add releases.json --package MyApp-1.1.0.zip --url MyApp-1.1.0.zip --notes "更新说明"
```

把 zip 和 `releases.json` 拷到 HTTP 服务器或共享目录，客户端下次检查就能看到新版本。用更新后台的话，第三步换成 `publish`。完整流程见[更新源](docs/sources.md)和[命令行工具](docs/tools.md)。

## 构建与自检

在仓库根目录：

```
dotnet build NetUpdater.sln -c Release
tests\NetUpdater.Tests\bin\Release\NetUpdater.Tests.exe
```

环境：Windows + .NET SDK（开发时用的是 SDK 10.0.401）。编译 .NET Framework 4.8 的工程需要 4.8 的 targeting pack：装了 Visual Studio 就有，也可以单独安装。除 NuGet 还原外不需要联网。

## 文档

| 文档 | 内容 |
|---|---|
| [接入方法](docs/integration.md) | 引用库、只用更新器 exe、任务文件格式、自定义更新源 |
| [更新源](docs/sources.md) | 更新后台的接口约定、静态清单文件的格式和用法 |
| [更新包](docs/package-format.md) | 包结构、清单字段、路径规则、完整包和补丁包 |
| [安装规则](docs/install-rules.md) | 安装的每一步、保护路径、保留改过的文件、备份与恢复 |
| [命令行工具](docs/tools.md) | `pack` / `publish` / `manifest` / `verify` / `apply` |
| [更新日志](CHANGELOG.md) | 每个版本的改动 |

## 已知限制

- 只支持 Windows。目前只在 Windows + .NET Framework 4.8 上测试过；客户端库的目标框架是 netstandard2.0 和 net45（net45 那一份给 .NET Framework 4.5 的老程序引用，同样只在 4.8 的运行时上测过），理论上 .NET Core 2.0 以上的 Windows 程序也能引用 netstandard2.0 那一份，但没有实测。
- 更新器是 .NET Framework 4.8 程序，目标机器要装有 .NET Framework 4.8（Windows 10 1903 及以后的系统自带）。
- 没有签名机制：更新包的完整性靠 SHA256，而哈希来自更新源。更新源和包在同一个地方时，那里被攻破就防不住。
- 程序目录需要管理员权限才能写时，更新器会请求提权，更新后重新启动的主程序也带着管理员权限。
- 不支持增量差分（二进制 diff），补丁包只做到“只下发变化的文件”。

## 许可

本仓库采用[版权许可（非商业使用与再分发）](LICENSE)：可以自由使用、修改（二次开发）和非商业再分发，商业提供或销售需要事先取得版权人的书面授权。这不是 OSI 认证的开源许可证，完整条款见 [LICENSE](LICENSE)。
