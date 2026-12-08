# Bangumi Lite — Emby 插件

Bangumi Lite 是一个 **Emby** 元数据插件，用于从 [bgm.tv](https://bgm.tv) 拉取中文番剧的元数据与图片，并支持将播放进度同步到 Bangumi。

> **项目说明**
> 本项目 fork 自 [kookxiang/jellyfin-plugin-bangumi](https://github.com/kookxiang/jellyfin-plugin-bangumi)。
> 原项目按 Jellyfin 满血版开发，本 fork 此后**只处理 Emby 插件部分**，不再考虑 Jellyfin 兼容层。
> 后续改动由 **AI 编写**，主要用于**个人使用**。

## 本 fork 新增功能

在保留原 Emby 插件能力的基础上，新增了以下功能：

- **内置 HTTP 代理**：插件配置页「网络」区可填写代理服务器地址。插件的元数据、OAuth 授权与令牌刷新等请求会通过该代理发送；留空则不启用代理，也不使用系统代理或环境变量。
  > 注意：封面图片由 Emby 核心直接下载（`ProviderManager.SaveImageFromRemoteUrl` 使用 Emby 自己的 HttpClientManager），**不经过此代理**。图片无法代理时请使用下面的「图片反代地址」。
- **图片反代地址**：可填写一个能访问 Bangumi 图片的反向代理地址，用于替换封面图片域名 `lain.bgm.tv`（保持 `/pic/...` 路径可反代即可）；留空则使用原始地址。已存库的旧封面地址会在 Emby 启动时自动迁移为该地址（也可手动「替换所有图片」）。
- **手动填入 Access Token**：配置页「账号授权」区提供输入框，可直接粘贴从 Bangumi 官网生成的 Access Token 完成授权，无需走 OAuth 跳转。该方式无法自动续期，建议选择较长有效期。
- **集号回卷匹配**：当 Bangumi 上的剧集序号为跨季连续编号（如 49-60）时，本地按本季编号（EP01-12）命名也能刮削到对应剧集信息；本地用绝对编号（EP49-60）时按原精确匹配处理，两者均可正常刮削。

其余功能与上游 Emby 插件保持一致。

## 下载

编译好的 DLL 按版本号归档在仓库的 `releases/<版本号>/` 目录，例如：

- [v1.8.3.1 — releases/1.8.3.1/Emby.Plugin.Bangumi.dll](releases/1.8.3.1/Emby.Plugin.Bangumi.dll)

在 Gitea 仓库页面进入对应版本目录即可下载 DLL。若仓库中还没有 releases 目录，可按下方"构建与发布目录"章节自行编译。

## 安装

本插件要求 **Emby 4.9.0.33 及以上版本**，低于此版本无法启动插件。可从 [linuxserver/emby](https://hub.docker.com/r/linuxserver/emby/tags) 或 [emby/embyserver](https://hub.docker.com/r/emby/embyserver/tags) 获取满足要求的版本。

1. 从上方"下载"章节获取对应版本的 `Emby.Plugin.Bangumi.dll`
2. 将 DLL 放入 `Emby 数据目录/plugins/`
3. 重新启动 Emby

## 配置

在插件配置页中可设置：

- **账号授权**：授权登录 Bangumi（OAuth），或手动填入 Access Token；同步播放进度、同步手动更新状态、忽略 NSFW 内容等。
- **网络**：HTTP 代理服务器地址、图片反代地址、Bangumi API 地址、官网地址、请求超时时间。
- **元数据**：标题翻译、季名称、信任已有 Bangumi ID、搜索相关设置等。

配置修改后保存即生效。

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

产物示例：`releases/1.8.3.1/Emby.Plugin.Bangumi.dll`。

也可以直接用 .NET SDK 构建：

```sh
dotnet build Emby.Plugin.Bangumi/Emby.Plugin.Bangumi.csproj -c Release
```

原始产物位于 `Emby.Plugin.Bangumi/bin/Release/net6.0/Emby.Plugin.Bangumi.dll`。

> 注：项目放在网络路径（UNC）时，PowerShell 默认会阻止运行本地脚本，需要加 `-ExecutionPolicy Bypass` 参数。

## 致谢

感谢 [kookxiang/jellyfin-plugin-bangumi](https://github.com/kookxiang/jellyfin-plugin-bangumi) 提供的原始实现。
