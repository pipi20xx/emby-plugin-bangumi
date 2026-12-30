# Bangumi Lite — Emby 插件

Bangumi Lite 是一个 **Emby** 元数据插件，用于从 [bgm.tv](https://bgm.tv) 拉取中文番剧的元数据与图片，并支持将播放进度同步到 Bangumi。

> **项目说明**
> 本项目 fork 自 [kookxiang/jellyfin-plugin-bangumi](https://github.com/kookxiang/jellyfin-plugin-bangumi)。
> 原项目按 Jellyfin 满血版开发，本 fork 此后**只处理 Emby 插件部分**，不再考虑 Jellyfin 兼容层。
> 后续改动由 **AI 编写**，主要用于**个人使用**。

## 本 fork 新增功能

在保留原 Emby 插件能力的基础上，新增了以下功能：

- **内置 HTTP 代理**：配置页「网络」区填写代理服务器地址。留空则不启用内置代理（也不使用系统代理或环境变量）；填写并保存后，插件自身发出的请求——元数据搜索/获取、OAuth 授权、令牌刷新，以及**封面图片下载**——都会通过该代理发送。
- **图片反代地址**：可选。填写一个能访问 Bangumi 图片的反向代理地址，插件会把封面图片域名 `lain.bgm.tv` 替换成它（保持 `/pic/...` 路径可反代即可，支持前缀路径与端口）；留空则使用原始地址。已存库的旧封面地址会在 Emby 启动时自动迁移，也可手动「替换所有图片」。
- **在线更新**：配置页「插件更新」区可「检测更新 / 立即更新」。检测时以 **GitHub API 为准**（读取 `main` 最新 commit 与 `releases` 目录的版本号），CDN 的 `version.json`（raw.githubusercontent / jsDelivr / raw.githack）仅作补充并带时间戳防缓存；这样能避免"单个 CDN 缓存旧清单导致长时间刷不到新版本"。下载按 **commit sha 的不可变地址**依次尝试，替换插件 DLL，重启 Emby 后生效；可填可选的 **GitHub Token** 提高 API 限额。下载与 API 请求都会走插件的 HTTP 代理。
- **手动填入 Access Token**：配置页「账号授权」区提供输入框，可直接粘贴从 Bangumi 官网生成的 Access Token 完成授权，无需走 OAuth 跳转。该方式无法自动续期，建议选择较长有效期。
- **集号回卷匹配**：当 Bangumi 上的剧集序号为跨季连续编号（如 49-60）时，本地按本季编号（EP01-12）命名也能刮削到对应剧集信息；本地用绝对编号（EP49-60）时按原精确匹配处理，两者均可正常刮削。
- **API 响应短时缓存**：同一轮刮削里对相同 Bangumi 接口的重复请求走进程内缓存（默认 60 秒），减少请求量、加快刮削；默认启用，可用配置项 `EnableApiCache` / `ApiCacheTtlSeconds` 调整（后者 ≤0 视为不缓存）。
- **离线数据库（Archive）**：可下载 Bangumi 全量离线数据库（官方 `bangumi/Archive` dump），元数据读取支持三种模式——`关闭（仅在线，默认）` / `离线优先（在线兜底）` / `仅离线`。离线优先会先查本地库、缺失或关系不全再回退在线；另有「最近 N 天新番仍走在线」避免数据滞后。支持**多线程分段下载**（线程数可配，默认 4，服务器不支持分段时自动回退单线程）、配置页可显示**进度条/当前下载代理**，并可开启**每 14 天自动更新**开关，也可手动「立即更新 / 清除」。注意：离线库本身不含图片，封面/演员头像在**任何模式下都需联网获取**（会走代理）；真正断网时没有新图。
- **操作日志（默认关闭）**：配置页「日志」标签可开启，记录插件的关键操作与外部访问——外部 API（方法 / 地址 / 状态码 / 耗时 / 是否走代理）、图片下载、授权、离线库更新、插件更新等。日志仅保存在内存中（最多 1000 条），重启 Emby 后清空。

其余功能与上游 Emby 插件保持一致。

## 下载

编译好的 DLL 按版本号归档在仓库的 `releases/<版本号>/` 目录，例如：

- [v1.10.0.10 — releases/1.10.0.10/Emby.Plugin.Bangumi.dll](releases/1.10.0.10/Emby.Plugin.Bangumi.dll)

在 Gitea 仓库页面进入对应版本目录即可下载 DLL。若仓库中还没有 releases 目录，可按下方"构建与发布目录"章节自行编译。

## 安装

本插件要求 **Emby 4.9.0.33 及以上版本**，低于此版本无法启动插件。可从 [linuxserver/emby](https://hub.docker.com/r/linuxserver/emby/tags) 或 [emby/embyserver](https://hub.docker.com/r/emby/embyserver/tags) 获取满足要求的版本。

> **测试环境**：当前最新版插件（v1.11.2.15）已在 **Emby 4.10.3.0**（.NET 8 运行时）上实测通过。插件以 `net6.0` 编译，可向上运行于 Emby 4.10 的 .NET 8 宿主，同时兼容 4.9.0.33 及以上版本。

1. 从上方"下载"章节获取对应版本的 `Emby.Plugin.Bangumi.dll`
2. 将 DLL 放入 `Emby 数据目录/plugins/`
3. 重新启动 Emby

## 配置

在插件配置页中可设置：

- **账号授权**：授权登录 Bangumi（OAuth），或手动填入 Access Token；同步播放进度、同步手动更新状态、忽略 NSFW 内容等。
- **网络**：HTTP 代理服务器地址（覆盖元数据/图片等插件请求）、图片反代地址（替换 `lain.bgm.tv`）、Bangumi API 地址、官网地址、请求超时时间。
- **插件更新**：检测并下载最新版本 DLL（下载完成后需重启 Emby 生效）；可选的 GitHub Token 用于 API 回退时提高限额。
- **元数据**：标题翻译、季名称、信任已有 Bangumi ID、搜索相关设置等。

配置修改后保存即生效；但图片相关设置对**已有封面**的条目需按下方「图片与代理说明」执行一次「替换所有图片」才生效。

## 图片与代理说明（重要）

本插件的封面图片**由插件自己下载**：图片提供器使用 `IDynamicImageProvider`，插件用自己带代理的 `HttpClient` 把图片下载下来，再把数据流交给 Emby 直接保存成**本地图片**——不再经过 Emby 核心的图片下载通道。因此图片下载可以完全按插件的网络配置走。

三种情形：

1. **只配 HTTP 代理**：元数据、OAuth、令牌刷新和**封面图片下载**都会走该代理（剧集、季、电影一视同仁）。
2. **只配图片反代地址**：不经过 HTTP 代理，插件把 `lain.bgm.tv` 换成你的反代域名后下载；适合「有图片反代、但不想让 Emby 全局走代理」的场景。
3. **两个都配**：先把图片域名换成反代地址，再经由 HTTP 代理访问。
4. **都不配**：直接访问原始 `lain.bgm.tv`，需要 Emby 服务器本身能访问该域名。

生效范围与注意事项：

- **新添加的条目**：抓取元数据时会按上述规则自动下载封面，无需额外操作。
- **已有封面的旧条目**：因为图片已经存在，需要执行一次「刷新元数据 → 替换所有图片」（或删除该条目的封面后重新抓取）才会改用新的下载方式。
- **旧数据迁移**：旧版本曾把「远程图片 URL（`lain.bgm.tv`）」直接存进数据库；如果配置了「图片反代地址」，这些旧地址会在 **Emby 启动时自动迁移**成反代地址，从而无需逐条重新抓图即可生效（不配反代、只用 HTTP 代理时，旧条目仍需「替换所有图片」重新下载）。
- **远程选图列表**：图片提供器改成了动态下载，因此 Emby 的「识别 → 远程图片」列表里不再显示 Bangumi 的图片；这不影响自动刮削的封面，搜索结果里的 Bangumi 缩略图仍会显示。
- **演员/人物图片**：角色 People 写入后，插件会在条目刷新完成时自动给角色 Person 挂上角色图地址，无需点进人物页才会取图。插件还会在 Emby 启动时把进程级默认代理设为「HTTP 代理」（仅对 `bgm.tv`/`*.bgm.tv` 生效），因此演员图也会走该代理，且不影响其它外网请求。
  > **注意**：Emby 会按域名缓存自己的 HTTP 客户端，代理在客户端首次请求时即被固定。若在配置代理之前已经下载过演员图，需**重启 Emby** 后新代理才会对演员图生效。
- **环境变量代理**：服务器设置的 `HTTP_PROXY`/`HTTPS_PROXY` 同时影响 Emby 核心与插件；当插件配置了「HTTP 代理」时，`bgm.tv`/`*.bgm.tv` 以插件配置优先，其它域名仍回落到环境变量代理。
- **请求超时**：图片下载沿用「请求超时时间」设置；网络较慢时可适当调大。

## 目录类型

在插件的媒体库目录配置中选择 **Auto / 正片 / 特典**，或在视频所在目录的 `bangumi.ini` 中设置：

```ini
[Bangumi]
Type=Normal
```

- `Auto`（默认，也可省略）：保留自动识别，支持同一目录混放正片与特典。
- `Normal`：此目录中的剧集强制作为正片，使用非零季号。
- `Special`：此目录中的剧集强制作为特典，使用第 0 季。

强制模式优先于文件名、目录名、旧季号及 Bangumi 返回的类型；重新按所属条目和集号匹配，不沿用已保存的单集 ID（包括开启"信任已有 Bangumi ID"时）。同集号有多种类型时优先匹配配置的类型；没有对应类型时仍可使用其他类型的元数据，最终分类保持配置值。保存后刷新该目录的剧集元数据生效。配置只作用于 `bangumi.ini` 所在目录，不递归应用到子目录。

## 按文件名覆盖配置

可通过视频所在目录的 `bangumi.ini`，按文件名覆盖条目 ID、剧集偏移量等配置，暂不提供 Web UI 编辑入口。配置格式、匹配规则和示例请参阅上游 Wiki：[额外配置文件](https://github.com/kookxiang/jellyfin-plugin-bangumi/wiki/%E9%A2%9D%E5%A4%96%E9%85%8D%E7%BD%AE%E6%96%87%E4%BB%B6)，详细说明以上游为准。

## 构建与发布目录

使用提供的 `build.ps1` 手动编译，脚本会自动读取 `Directory.Build.props` 中的版本号，把 DLL 归档到 `releases/<版本号>/` 目录：

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

产物示例：`releases/1.10.0.6/Emby.Plugin.Bangumi.dll`。

也可以直接用 .NET SDK 构建：

```sh
dotnet build Emby.Plugin.Bangumi/Emby.Plugin.Bangumi.csproj -c Release
```

原始产物位于 `Emby.Plugin.Bangumi/bin/Release/net6.0/Emby.Plugin.Bangumi.dll`。

> 注：项目放在网络路径（UNC）时，PowerShell 默认会阻止运行本地脚本，需要加 `-ExecutionPolicy Bypass` 参数。

## 致谢

感谢 [kookxiang/jellyfin-plugin-bangumi](https://github.com/kookxiang/jellyfin-plugin-bangumi) 提供的原始实现。
