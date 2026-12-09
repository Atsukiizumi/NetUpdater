# 接入方法

三种接法，按省事程度排：引用客户端库、只用更新器 exe、自己实现更新源。第一次接入前建议先读一遍[安装规则](install-rules.md)，想清楚程序目录里哪些路径不能动。

## 1. 引用客户端库（.NET 程序）

适合 .NET Framework 4.5 以上的程序和 .NET / .NET Core 程序：库同时面向 netstandard2.0 和 net45，引用时按主程序的目标框架自动选。要做三件事：

1. 引用 `NetUpdater.Client.csproj`。
2. 把 `NetUpdater.exe` 和 `NetUpdater.exe.config` 放到主程序的输出目录，它们要随主程序一起分发。
3. 在主程序里用 `UpdateManager` 完成检查、下载、启动更新器。

### 更新流程

```csharp
using NetUpdater;

var options = new UpdateOptions { /* 见下表 */ };
using (var updater = new UpdateManager(options))
{
    // 1. 检查
    UpdateCheckResult check = await updater.CheckAsync();
    if (!check.Succeeded)
    {
        // check.Error 是给用户看的一句话；check.AppNotRegistered 表示更新源那边没有登记这个应用
        return;
    }
    if (!check.Info.IsAvailable) return;           // 已是最新版；check.Info.ReasonText 是说明

    // 2. 下载并校验（下载到 %LOCALAPPDATA%\<程序名>\Update\download）
    string package = await updater.DownloadAsync(check.Info, progress, CancellationToken.None);

    // 3. 后台给的是补丁包、但不适用于当前版本时，改要完整包
    if (check.Info.IsPatch && !updater.IsUsablePatch(package))
    {
        UpdateCheckResult full = await updater.CheckAsync(false);     // false = 不报当前版本，更新源会直接给完整包
        if (!full.Succeeded || !full.Info.IsAvailable) return;
        package = await updater.DownloadAsync(full.Info, progress, CancellationToken.None);
        updater.StartUpdater(package, full.Info);
    }
    else
    {
        updater.StartUpdater(package, check.Info);
    }
    // 4. 更新器在等本进程退出：这里必须马上退出，不要再去碰安装目录里的文件
}
```

`StartUpdater` 做的事：把 `NetUpdater.exe` 复制到工作目录，写一个任务文件，启动更新器。更新器先等主进程（`waitPid`）退出，再替换文件，最后按 `RestartFileName` 重新启动主程序，参数里的 `{version}` 换成新版本号。主程序启动时读到 `--updated <版本>` 就可以提示“已更新到某版本”。

`check.Info` 上有界面上用得到的信息：`TargetVersion`、`PackageKindText`（完整包 / 补丁包）、`Size`、`ForceUpdate`（必须更新）、`VersionsBehind`、`Notes`（各版本的更新说明）。

### UpdateOptions

| 属性 | 说明 | 默认 |
|---|---|---|
| `AppName` | 程序名称：决定工作目录的文件夹名，也显示在更新器窗口标题上 | 主程序的文件名 |
| `AppId` | 在更新源那边登记的应用 ID | — |
| `CurrentVersion` | 当前版本号 | — |
| `InstallDirectory` | 程序目录 | 主程序所在目录 |
| `WorkDirectory` | 下载、暂存、备份的目录 | `%LOCALAPPDATA%\<程序名>\Update` |
| `UpdaterFileName` | 更新器的文件名 | `NetUpdater.exe` |
| `RestartAfterUpdate` | 更新完要不要重启主程序 | `true` |
| `RestartFileName` | 重启哪个程序：相对程序目录的文件名或绝对路径。主程序是 32 位启动器启动的时候在这里写启动器的名字 | 主程序自己 |
| `RestartArguments` | 重启参数，`{version}` 换成新版本号 | `--updated {version}` |
| `Rules` | 安装规则，见[安装规则](install-rules.md)。不填则用更新包清单里带的规则 | — |
| `Source` | 更新源，见[更新源](sources.md) | — |
| `CheckTimeout` | 检查请求的超时 | 8 秒 |
| `DownloadTimeout` | 下载整个包的超时 | 30 分钟 |
| `UseProxy` | HTTP 请求走不走系统代理。更新服务器一般在内网，默认不走 | `false` |
| `ConfigureRequest` | 给每个 HTTP 请求加请求头之类的定制 | — |

### 注意事项

- **主程序要在 `StartUpdater` 之后立刻退出。** 更新器最多等 60 秒，等不到就取消更新。
- **程序目录当前用户写不进去时**（例如装在 `Program Files`），`NeedsElevation` 为 `true`，启动更新器会触发一次管理员授权。用户拒绝授权时 `StartUpdater` 抛异常，主程序照常运行。更新后重新启动的主程序会带着管理员权限。
- **正在用安装目录里文件的东西要先关掉**（模板设计器、打开着目录的资源管理器预览、杀毒软件扫描）。文件被占用时更新会失败并自动恢复，但那次更新就白做了。
- 一个 `UpdateManager` 持有一个 `HttpClient`，用完 `Dispose`。设置变了就新建一个，不要长期缓存。

## 2. 只用更新器 exe（任何语言的程序）

不引用任何程序集，自己完成检查和下载，然后把“怎么装”写进一个任务文件，交给 `NetUpdater.exe`：

1. 把安装目录里的 `NetUpdater.exe`（和 `NetUpdater.exe.config`）复制到一个**不属于安装目录**的位置，例如 `%LOCALAPPDATA%\MyApp\Update\`。更新器要能覆盖安装目录里的全部文件，包括它自己。
2. 在同一个目录写 `update-job.json`。
3. 启动 `NetUpdater.exe apply --job <任务文件的绝对路径>`，然后主程序立刻退出。

### 任务文件

```json
{
  "format": 1,
  "app": "MyApp",
  "install": "C:\\Program Files\\MyApp",
  "package": "C:\\Users\\me\\AppData\\Local\\MyApp\\Update\\download\\MyApp-1.1.0.zip",
  "work": "C:\\Users\\me\\AppData\\Local\\MyApp\\Update",
  "sha256": "更新源给的包的 SHA256",
  "currentVersion": "1.0.0",
  "version": "1.1.0",
  "rules": {
    "protect": ["Data", "config", "log"],
    "keepIfModified": ["plugins/*/templates/**"],
    "staleExtensions": [".dll", ".exe", ".pdb", ".config"],
    "keepBackups": 3
  },
  "restart": "MyApp.exe",
  "restartArgs": "--updated {version}",
  "waitPid": 1234
}
```

| 字段 | 必填 | 说明 |
|---|---|---|
| `install` | 是 | 程序目录（绝对路径） |
| `package` | 是 | 更新包 zip（绝对路径） |
| `work` | 是 | 暂存、备份的目录（绝对路径）。不要放在安装目录里 |
| `sha256` | 否 | 期望的包哈希，更新器先校验它 |
| `currentVersion` | 补丁包必填 | 当前版本号，用来判断补丁包是否适用 |
| `version` | 否 | 期望的目标版本；和包里的清单不一致时拒绝安装 |
| `rules` | 否 | 安装规则，见[安装规则](install-rules.md)。不写则用更新包清单里带的规则 |
| `restart` | 否 | 更新完重新启动的程序：相对程序目录的文件名或绝对路径。不写就不重启 |
| `restartArgs` | 否 | 重启参数，`{version}` 换成新版本号 |
| `waitPid` | 否 | 更新器开始替换前要等待退出的进程号（就是主程序自己）。最多等 60 秒 |
| `app` | 否 | 程序名称，只用在更新器窗口的标题上 |
| `dryRun` | 否 | `true` 时只算出要写 / 要删的文件，不动安装目录 |

所有路径都写绝对路径：更新器被提权后环境变量可能和主程序不一样。

### 结果和退出码

更新器默认显示一个带进度的小窗口。自动化场合加 `--headless` 不显示窗口，用 `--result <文件>` 拿结果：

- 文件名以 `.json` 结尾写 JSON，否则写一行一个的 `key=value`。
- 字段：`ok`、`error`、`stage`（失败停在哪一步）、`version`、`kind`（full / patch）、`replaced`、`added`、`deleted`、`kept`、`backup`（备份目录）、`warnings`；试运行时另有 `dryRun`、`planWrites`、`planDeletes`。

| 退出码 | 含义 |
|---|---|
| 0 | 成功 |
| 1 | 失败（已经自动恢复）；文件替换成功但重启失败也是 1，这时文件已经是新版本 |
| 2 | 参数错误 |
| 3 | 主程序在 60 秒内没有退出，更新已取消 |

### 不写任务文件，直接用命令行选项

手工验证一个包的时候方便：

```
NetUpdater.exe apply --install <程序目录> --package <更新包.zip> [--work <工作目录>] [--rules <规则.json>]
    [--sha256 <哈希>] [--current <当前版本>] [--version <目标版本>] [--pid <主程序进程号>]
    [--restart <程序>] [--restart-args=<参数>] [--app <名称>] [--dry-run] [--headless] [--result <文件>]
```

`--work` 不给时用 `%LOCALAPPDATA%\NetUpdater\Manual`。带值的选项也可以写成 `--名称=值`，参数本身以 `--` 开头时必须用这种写法（如 `--restart-args=--updated {version}`）。

任务文件是一次性的，更新器读完就删。

## 3. 自己实现更新源

现有的两个更新源都不合适时（比如要登录、要验签），实现 `IUpdateSource`：

```csharp
public sealed class MySource : IUpdateSource
{
    public async Task<UpdateCheckResult> CheckAsync(UpdateCheckContext context)
    {
        // context.Http 是配好代理和超时的 HttpClient；context.Options 是 UpdateOptions；
        // context.IncludeCurrentVersion 为 false 表示调用方要一个完整包
        return new UpdateCheckResult
        {
            Succeeded = true,
            Info = new UpdateInfo
            {
                Decision = "full",                 // full / patch / up_to_date
                TargetVersion = "1.1.0",
                DownloadUrl = "https://…/MyApp-1.1.0.zip",   // http(s) 地址，或本地 / 共享目录的绝对路径
                Hash = "<包的 SHA256>",
                Size = 12345,
                Notes = { new UpdateNote { Version = "1.1.0", Notes = "更新说明" } }
            }
        };
    }
}
```

`UpdateInfo.IsAvailable` 在 `Decision` 是 `full` 或 `patch` 且 `DownloadUrl` 非空时为 `true`。下载和校验由 `UpdateManager.DownloadAsync` 统一完成，更新源只需要给出地址和哈希。

## 4. 放进自己的仓库

本仓库可以整个拷过去，也可以作为 git 子模块放在自己的仓库里（例如 `extern/NetUpdater`）。子模块的根目录带了一份 `Directory.Build.props`，被放进别的仓库时不会继承宿主仓库的那一份。

主程序工程里这样引用：

```xml
<ItemGroup>
  <ProjectReference Include="..\extern\NetUpdater\src\NetUpdater.Client\NetUpdater.Client.csproj" />
  <!-- 更新器只要生成出来的 exe，不引用程序集 -->
  <ProjectReference Include="..\extern\NetUpdater\src\NetUpdater\NetUpdater.csproj" ReferenceOutputAssembly="false" />
</ItemGroup>

<Target Name="CopyUpdater" AfterTargets="Build">
  <MSBuild Projects="..\extern\NetUpdater\src\NetUpdater\NetUpdater.csproj" Targets="GetTargetPath" Properties="Configuration=$(Configuration)">
    <Output TaskParameter="TargetOutputs" PropertyName="_UpdaterExePath" />
  </MSBuild>
  <Copy SourceFiles="$(_UpdaterExePath)" DestinationFolder="$(TargetDir)" SkipUnchangedFiles="true" Condition="'$(_UpdaterExePath)' != ''" />
  <Copy SourceFiles="$(_UpdaterExePath).config" DestinationFolder="$(TargetDir)" SkipUnchangedFiles="true" Condition="'$(_UpdaterExePath)' != '' and Exists('$(_UpdaterExePath).config')" />
</Target>
```

主程序面向的 .NET Framework 比 4.8 低（例如 4.5）时，第二条引用要加上 `SkipGetTargetFrameworkProperties`：

```xml
<ProjectReference Include="..\extern\NetUpdater\src\NetUpdater\NetUpdater.csproj" ReferenceOutputAssembly="false" SkipGetTargetFrameworkProperties="true" />
```

MSBuild 对 ProjectReference 做框架兼容检查时不区分引不引用程序集，4.5 的工程引用 4.8 的工程会被拒绝。加上这个属性后 MSBuild 只把它编译出来，不做检查。
