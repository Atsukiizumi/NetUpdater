# 命令行工具

`NetUpdater.Tools.exe` 是一个控制台程序，构建后在 `src\NetUpdater.Tools\bin\<配置>\`。不随主程序分发，只在开发和发版时用。

```
NetUpdater.Tools.exe <命令> [参数]
```

约定：

- 选项写成 `--名称 值` 或 `--名称=值`，名称不区分大小写。带值的选项后面如果紧跟另一个 `--` 开头的参数，要用 `=` 的写法。
- 退出码：0 成功；2 参数错误（并打印用法）；1 执行失败。`pack` 另有 3，`verify` 另有 1。

## pack

把程序目录打成更新包。

```
pack <程序目录> <输出.zip> [--version x.y.z] [--main-exe 程序.exe]
    [--base <旧版本程序目录>] [--from-version x.y.z[,x.y.z]] [--rules <规则.json>]
    [--exclude-dir 目录名]... [--exclude-ext .扩展名]... [--exclude-file 文件名]...
```

| 选项 | 说明 |
|---|---|
| `--version` | 版本号。不给时读主程序 exe 的文件版本 |
| `--main-exe` | 读哪个 exe 的版本；目录里有多个 exe 时必须指定 |
| `--base` | 旧版本的程序目录。给了就打补丁包 |
| `--from-version` | 补丁包适用的起始版本，多个用逗号分隔 |
| `--rules` | 安装规则的 JSON 文件，写进包清单；它的 `protect` 顶层目录同时成为默认的排除目录 |
| `--exclude-dir` | 不进包的目录名（任意层级） |
| `--exclude-ext` | 不进包的扩展名。默认排除 `.pdb`；给了这个选项就以给的为准 |
| `--exclude-file` | 不进包的文件名 |

输出包的类型、版本、文件数、大小和 SHA256。退出码 3 表示补丁包和旧版本没有差异、没有生成文件。

详见[更新包](package-format.md#打包)。

```
:: 完整包
NetUpdater.Tools.exe pack src\MyApp\bin\Release out\MyApp-1.2.0.zip --version 1.2.0 --rules rules.json

:: 补丁包
NetUpdater.Tools.exe pack src\MyApp\bin\Release out\MyApp-1.2.1.zip --base out\1.2.0 --version 1.2.1 --from-version 1.2.0 --rules rules.json
```

## publish

把更新包发布到更新后台。

```
publish <包.zip> --server <后台地址> --app-id <应用ID> [--version x.y.z] [--type full|patch]
    [--from-version x.y.z] [--changelog 文字 | --notes 文件] [--force]
    [--user 用户名 (--password 密码 | --password-env 变量名)] | [--token 令牌]
```

版本、包类型、适用版本没给时从包里的清单读。账号是管理员时上传到 `/api/v1/app/upload`；是推送账号（agent）时遇到 401 / 403 自动改走 `/api/v1/agent/releases`。

密码不建议写在命令行里，按这个顺序取：`--password` → `--password-env` 指定的环境变量 → 环境变量 `NETUPDATER_PASSWORD`。

```
set NETUPDATER_PASSWORD=你的密码
NetUpdater.Tools.exe publish out\MyApp-1.2.0.zip --server http://更新服务器:端口 --app-id 应用ID --user 用户名 --changelog "更新说明"
```

详见[更新源](sources.md#1-更新后台ginupdateadminsource)。

## manifest

维护静态清单文件。

```
manifest add <清单.json> --package <包.zip> [--url 下载地址] [--version x.y.z] [--kind full|patch]
    [--from-version x.y.z[,x.y.z]] [--notes 文字 | --notes-file 文件] [--force] [--no-latest]
manifest show <清单.json>
```

`manifest add` 把一个包登记进清单：清单不存在就新建；版本、类型、适用版本默认读包里的清单；哈希和大小现算；`--url` 不给时用包的文件名（清单和包放在同一个目录时正合适）。`latest` 自动指向最大的版本，`--no-latest` 保留原来的 `latest`（用来补登一个旧版本）。

同一个版本、同一种类型、同样适用范围的包重复登记会替换原来的记录。清单文件写出来是带缩进的多行文本。

```
NetUpdater.Tools.exe manifest add out\releases.json --package out\MyApp-1.2.0.zip --notes "新增导入功能"
NetUpdater.Tools.exe manifest add out\releases.json --package out\MyApp-1.2.0-from-1.1.0.zip
NetUpdater.Tools.exe manifest show out\releases.json
```

详见[更新源](sources.md#2-静态清单文件manifestupdatesource)。

## verify

校验一个更新包。

```
verify <包.zip>
```

检查清单能读、格式版本认识、清单里的文件包里都有、每个文件的哈希和大小一致、没有危险的路径。包里有、清单里没有的文件只提示（更新器不会安装它们）。没有清单的包也能通过，并说明按完整包处理。

退出码 0 通过，1 有问题，2 参数错误。

## apply

在当前进程里安装一个更新包。不显示界面，不等任何进程退出，也不重启。目标程序要先关掉。

```
apply <包.zip> --install <程序目录> [--work <目录>] [--rules <规则.json>]
    [--sha256 <哈希>] [--current x.y.z] [--version x.y.z] [--dry-run]
```

| 选项 | 说明 |
|---|---|
| `--work` | 暂存和备份的目录。不给时用 `%LOCALAPPDATA%\NetUpdater\Manual`，备份留在那里 |
| `--rules` | 安装规则的 JSON 文件。不给时用包清单里带的规则 |
| `--sha256` | 期望的包哈希 |
| `--current` | 当前版本号，补丁包必填 |
| `--version` | 期望的目标版本，和包里不一致时拒绝安装 |
| `--dry-run` | 只列出将要写入和将要删除的文件，不动安装目录 |

```
NetUpdater.Tools.exe apply out\MyApp-1.2.0.zip --install C:\MyApp --dry-run
NetUpdater.Tools.exe apply out\MyApp-1.2.0.zip --install C:\MyApp
```

不能把包装到工具自己所在的目录。详见[安装规则](install-rules.md#8-在当前进程里安装apply-工具)。

## 其它

```
NetUpdater.Tools.exe --version     版本号
NetUpdater.Tools.exe help          用法
```

命令的入口是公开的 `NetUpdater.Tools.ToolApplication.Run(string[] args)`，别的开发工具可以直接调用，不用再启动一个进程。
