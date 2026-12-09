# 更新源

更新源只负责回答一个问题：当前版本该不该更新、更新包在哪。NetUpdater 自带两个更新源，二选一配给 `UpdateOptions.Source`。

| 更新源 | 适合 | 需要什么 |
|---|---|---|
| `GinUpdateAdminSource` | 已经有更新后台 | 一个按第 1 节接口约定应答的服务器 |
| `ManifestUpdateSource` | 不想搭服务端程序 | 一个 JSON 文件，放在任意 HTTP 服务器或共享目录上 |

两者给主程序的东西是一样的（`UpdateInfo`），换更新源只改一行配置。

## 1. 更新后台（GinUpdateAdminSource）

开发时对接的是 Gin Update Admin 这类后台。它只负责存包和发包；包的格式、校验、安装规则都在 NetUpdater 这边。

```csharp
Source = new GinUpdateAdminSource { ServerUrl = "http://更新服务器:端口", AppId = "应用ID" }
```

`AppId` 不给时用 `UpdateOptions.AppId`。

### 接口约定

| 接口 | 说明 |
|---|---|
| `GET /api/v1/app/check?app_id=&current_version=` | 检查更新，匿名访问。不带 `current_version` 时后台直接给当前最新的完整包；带的话必须是 `x.y.z` 三段式版本号 |
| `POST /api/v1/auth/login` | `publish` 命令登录，换取 token |
| `POST /api/v1/app/upload` | 管理员上传更新包（multipart 表单 + 文件） |
| `POST /api/v1/agent/releases` | 推送账号（agent）的上传接口，`publish` 遇到 401 / 403 时自动改走它 |

检查接口的答复可以是对象本身，也可以包在 `data` 里：

```json
{
  "decision": "patch",
  "reason": "patch_matched",
  "target_version": "1.1.0",
  "download_url": "/uploads/MyApp-1.1.0-from-1.0.0.zip",
  "hash": "包的 SHA256",
  "filename": "MyApp-1.1.0-from-1.0.0.zip",
  "size": 123456,
  "force_update": false,
  "versions_behind": 1,
  "notes": [
    { "version": "1.1.0", "notes": "更新说明" }
  ]
}
```

| 字段 | 说明 |
|---|---|
| `decision` | `full` 给完整包、`patch` 给补丁包、`up_to_date` 没有新版本；`paused` / `unsupported` 等其它值都按“没有可装的包”处理 |
| `reason` | 原因，没有新版本时决定给用户看哪句话：`current`（已是最新）、`ahead`（当前版本更新）、`below_min_supported`（当前版本过低）、`app_paused`（后台暂停分发） |
| `download_url` | 绝对地址，或相对服务器的路径 |
| `notes` | 各版本的更新说明，对象数组；也可以是一个字符串。没有 `notes` 时用 `changelog` |

应用没有登记时后台返回 404，正文里有 `app_not_found` 或 `app not registered`；这时 `UpdateCheckResult.AppNotRegistered` 为 `true`。应用登记了、但还没发布过完整包时也是 404（`code` 为 `no_release`），报「更新服务器上还没有发布本应用的更新包」。

### 出错时怎么说

检查和下载失败都不抛异常（下载失败抛的 `InvalidOperationException` 也只是一句话）。常见的情况已经说成人话，括号里带上服务器返回的 code 和说明，方便排查：

| 情况 | 状态码 | 给用户看的话 |
|---|---|---|
| 版本号不是 `x.y.z` 三段式 | 400 | 更新服务器认为请求的参数不对（版本号要是 x.y.z 这样的三段式） |
| 应用停用 | 403 | 更新服务器拒绝了这个请求，本应用的更新可能已经停用 |
| 更新包被撤回 | 410 | 这个更新包已经被撤回，请重新检查更新 |
| 同一个 IP 请求太频繁（后台按每秒 10 次、突发 20 次限流） | 429 | 检查得太频繁，更新服务器暂时拒绝了请求，稍等几秒再试 |
| 服务器故障 | 5xx | 更新服务器出了故障 |

### 发布

```
set NETUPDATER_PASSWORD=你的密码
NetUpdater.Tools.exe publish MyApp-1.1.0.zip --server http://更新服务器:端口 --app-id 应用ID --user 用户名 --changelog "更新说明"
```

版本、包类型、适用版本没给时从包里的清单读。强制更新加 `--force`；有现成令牌用 `--token`；密码不建议写在命令行里，用环境变量 `NETUPDATER_PASSWORD` 或 `--password-env <变量名>`。完整选项见[命令行工具](tools.md#publish)。

## 2. 静态清单文件（ManifestUpdateSource）

一个 JSON 文件列出各个版本的更新包，放在任意 HTTP 服务器、对象存储或共享目录上就能用，不需要任何服务端程序。有没有新版本由客户端比较版本号得出。

```csharp
Source = new ManifestUpdateSource { Location = "https://example.com/downloads/MyApp/releases.json" }
// 或共享目录、本地路径
Source = new ManifestUpdateSource { Location = @"\\fileserver\updates\MyApp\releases.json" }
```

### 清单格式

```json
{
  "format": 1,
  "latest": "1.2.0",
  "releases": [
    {
      "version": "1.2.0",
      "kind": "full",
      "url": "MyApp-1.2.0.zip",
      "sha256": "包的 SHA256",
      "size": 2345678,
      "notes": "新增导入功能；修复打印偏移。",
      "force": false,
      "publishedAt": "2026-12-07"
    },
    {
      "version": "1.2.0",
      "kind": "patch",
      "from": ["1.1.0"],
      "url": "MyApp-1.2.0-from-1.1.0.zip",
      "sha256": "包的 SHA256",
      "size": 345678
    },
    {
      "version": "1.1.0",
      "kind": "full",
      "url": "MyApp-1.1.0.zip",
      "sha256": "包的 SHA256",
      "size": 2300000,
      "notes": "第一版支持自动更新。"
    }
  ]
}
```

| 字段 | 说明 |
|---|---|
| `latest` | 最新版本号。不写则取 `releases` 里最大的版本 |
| `releases[].version` | 这个包的版本号 |
| `releases[].kind` | `full`（默认）或 `patch` |
| `releases[].from` | 仅补丁包：适用的起始版本，可以写多个。不写表示任何版本都能打 |
| `releases[].url` | 包的地址：相对清单所在的位置（所以清单和包放一起时写文件名就行），也可以是绝对地址 |
| `releases[].sha256` | 包的 SHA256。强烈建议写，客户端下载后校验 |
| `releases[].size` | 包的大小，只用来显示。本地清单不写时客户端自己读文件 |
| `releases[].notes` | 这个版本的更新说明 |
| `releases[].force` | `true` 表示必须更新 |
| `releases[].publishedAt` | 发布日期，只做记录 |

清单文件可以用记事本改，带不带 BOM 都行。

### 客户端怎么挑包

1. `latest` 不比当前版本新：没有更新。
2. `latest` 比当前版本新：在 `releases` 里找这个版本的包。有适用于当前版本的补丁包（`kind` 是 `patch`，且 `from` 包含当前版本或没写 `from`）就用补丁包；否则用完整包。
3. 只有补丁包、而且都不适用：检查报错，提示在清单里补一个完整包。

更新说明按版本从旧到新列出比当前版本新的那些，界面上一并显示。

### 目录怎么放

清单和包放在同一个目录最省事：

```
\\fileserver\updates\MyApp\
    releases.json
    MyApp-1.1.0.zip
    MyApp-1.2.0.zip
    MyApp-1.2.0-from-1.1.0.zip
```

包放在别处（比如对象存储）时，`url` 写相对清单所在位置的路径或绝对地址。

### 发布

不用手工改清单，用工具登记：

```
NetUpdater.Tools.exe pack <程序目录> MyApp-1.2.0.zip --version 1.2.0
NetUpdater.Tools.exe pack <程序目录> MyApp-1.2.0-from-1.1.0.zip --base <1.1.0 的程序目录> --version 1.2.0 --from-version 1.1.0

NetUpdater.Tools.exe manifest add releases.json --package MyApp-1.2.0.zip --notes "新增导入功能"
NetUpdater.Tools.exe manifest add releases.json --package MyApp-1.2.0-from-1.1.0.zip
```

`manifest add` 自动从包里读版本、类型和适用版本，算出哈希和大小，把 `latest` 指到最大的版本。同一个版本、同一种类型、同样适用范围的包重复登记会替换原来的记录。然后把 zip 和 `releases.json` 一起拷到服务器或共享目录。

先传包、后传清单：客户端只有在读到新清单后才会去下载新包，清单最后到位就不会出现“清单说有新版本、包却下不到”。

## 3. 两个更新源的共同点

- 只走 HTTP / HTTPS（静态清单另支持本地和共享目录路径），默认不走系统代理。
- 检查请求默认 8 秒超时，连不上、超时都不抛异常，原因在 `UpdateCheckResult.Error` 里。
- `UpdateManager.CheckAsync(false)` 表示“不考虑当前版本，直接给完整包”：后台给了补丁包、但补丁不适用于当前版本时用它再问一次。
- 更新包的完整性靠 `hash`（SHA256）。静态清单不写 `sha256` 时客户端不校验包。
