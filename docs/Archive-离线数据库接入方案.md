# Emby 版接入 Bangumi Archive 离线数据库 — 完整方案

> 目标仓库：`emby-plugin-bangumi`（Emby-only fork）
> 背景：上游 `kookxiang/jellyfin-plugin-bangumi` 的 `Archive` 是 **Jellyfin 专属**（Emby 工程用 `#if !EMBY` 整段排除）。本方案把它移植进 Emby fork，并新增**用户可选的「离线库使用模式」**。

---

## 0. 结论摘要

- **可行**：Archive 数据层基本是纯 `System.IO` / `System.Text.Json`，与 Jellyfin 耦合很低，移植成本中等。
- **核心诉求已满足**：新增枚举 `ArchiveUsageMode`，用户可选 **关闭 / 离线优先(在线兜底) / 仅离线**。
- **工作量**：最小可用（数据层+下载任务+API 接入+配置项）约 **4–6 小时**；完整版（含配置页 UI、状态/更新/删除端点、封面回退、关系缓存优化）约 **1.5–2 天**。
- **数据成本**：官方 dump 当前约 **451 MB（zip，2026-12-08）**，解压+索引后约 **0.6–1 GB**，默认 14 天更新一次，可通过插件现有 HTTP 代理下载。
- **已知限制**：Archive 不含图片；封面/演员头像仍需在线补（方案已包含处理策略）。

---

## 1. 目标与范围

### 1.1 功能目标
1. 本地保存 Bangumi 全量离线数据库（subject / episode / person / character + 关系）。
2. `BangumiApi` 的读取方法支持「离线优先、在线兜底」，且**模式由用户选择**。
3. 支持手动/定时更新离线库，展示版本与占用，支持清除。
4. 默认关闭，升级零影响。

### 1.2 非目标（本方案不做）
- 不做**关键词搜索的离线化**（`SearchSubject` 仍走在线 API）。
- 不做**图片内容的离线存储**（Bangumi dump 不含图片；封面走在线重定向，见 §8）。
- 不移植上游 Jellyfin 的 Tools / Parser / 音乐书籍提供器等其它模块。

---

## 2. 总体架构

```
                ┌────────────────────────────┐
                │  ArchiveSyncService        │  （新增，下载/解压/建索引）
                │  - DownloadLatest()        │
                │  - EnsureUpdated(force)    │
                │  - GetStatus() / Delete()  │
                └─────────────┬──────────────┘
                              │ 写文件
                              ▼
   DataPath/bangumi/archive/   （*.jsonlines + *.idx + *.map + version.json）
                              │ 读
                              ▼
                ┌────────────────────────────┐
                │  ArchiveData               │  （数据层，来自上游）
                │  Subject/Episode/Person/   │
                │  Character + 4 个关系索引   │
                └─────────────┬──────────────┘
                              │
                              ▼
   BangumiApi.GetSubject/GetEpisode/GetRelatedSubjects/...  ← 按 ArchiveUsageMode 选择
                              │
              ┌───────────────┴───────────────┐
              ▼                               ▼
       离线命中直接返回               未命中/在线模式 → 走现有在线 API（含代理/缓存）
```

组件职责：
| 组件 | 职责 | 来源 |
|---|---|---|
| `ArchiveData` | 计算路径、版本校验、暴露各 store/relation | 上游移植 |
| `ArchiveStore<T>` | jsonlines + 字节偏移索引，`FindById`/`Enumerate` | 上游移植 |
| `Relation/*` | 4 个关系映射（角色/人物/关联条目/剧集） | 上游移植 |
| `ArchiveSyncService` | 下载 zip、解压、生成索引、原子替换、状态/删除 | 新增 |
| `ArchiveDownloadTask` | `IScheduledTask` 包装 `ArchiveSyncService`，14 天周期 | 上游移植+改 |
| `BangumiApi` | 按模式查离线库，缺失回退在线 | 修改 |
| `ArchiveController` | Emby `IService` 端点：状态/更新/删除 | 上游 MVC 改写 |

---

## 3. 用户可配置项（重点：模式可选）

在 `PluginConfiguration` 新增：

```csharp
public enum ArchiveUsageMode
{
    Off = 0,            // 仅在线（默认，等同现状）
    PreferArchive = 1,  // 离线优先、在线兜底（本需求核心）
    ArchiveOnly = 2,    // 仅离线，不请求 API（断网/离线场景）
}

// 离线数据库使用模式
public ArchiveUsageMode ArchiveUsageMode { get; set; } = ArchiveUsageMode.Off;

// 仅 PreferArchive 生效：最近 N 天的剧集仍走在线，避免新番数据滞后
public int DaysBeforeUsingArchiveData { get; set; } = 14;

// 离线库更新后是否刷新全部评分（复用现有 RatingRefreshTask）
public bool RefreshRatingWhenArchiveUpdate { get; set; } = false;
```

语义对照：

| 模式 | 元数据来源 | 搜索 | 行为 |
|---|---|---|---|
| `Off`（默认） | 仅在线 | 在线 | 等同当前版本，无任何变化 |
| `PreferArchive` | 离线优先，缺失/关系不全回退在线 | 在线 | 命中即秒回；新番剧集（N 天内）仍在线 |
| `ArchiveOnly` | 仅离线 | 在线 | 只在库内取；缺失返回空，不发 API 读请求 |

> 说明：`ArchiveOnly` 下**首次识别新番仍需在线搜索**（搜索不离线化），它适用于「已有 Bangumi ID / bangumi.ini 已配置」或断网时补全已绑定条目。

---

## 4. 新增文件清单

上游来源：`Jellyfin.Plugin.Bangumi/Archive/**`。移植到 `Emby.Plugin.Bangumi/Archive/**`，命名空间改为 `Emby.Plugin.Bangumi.Archive.*`。

| 新文件（目标路径） | 来源 | 大小 | 适配要点 |
|---|---|---|---|
| `Archive/ArchiveStore.cs` | 上游同名 | ~6.2K | `[GeneratedRegex]` → `static readonly Regex`（net6.0 不支持源生成） |
| `Archive/ArchiveData.cs` | 上游同名 | ~3.3K | 路径改用 `IApplicationPaths`（或传入 basePath）；关系对象改为单例缓存（见 §9.2） |
| `Archive/ArchiveVersion.cs` | 上游同名 | ~0.2K | 无 |
| `Archive/Data/Subject.cs` | 上游同名 | ~3.0K | `Platform` 数字→字符串常量映射（fork 用 string） |
| `Archive/Data/Episode.cs` | 上游同名 | ~1.3K | 无 |
| `Archive/Data/Person.cs` | 上游同名 | ~1.8K | 无 |
| `Archive/Data/Character.cs` | 上游同名 | ~0.6K | 无 |
| `Archive/Data/RelatedSubject.cs` | 上游同名 | ~4.4K | 返回 `Model.RelatedSubject`（fork 结构一致） |
| `Archive/Data/RelatedPerson.cs` | 上游同名 | ~7.4K | 返回 `Model.RelatedPerson`；注意不含 Images |
| `Archive/Relation/SubjectRelations.cs` | 上游同名 | ~3.8K | 无 |
| `Archive/Relation/SubjectEpisodeRelation.cs` | 上游同名 | ~3.1K | 无 |
| `Archive/Relation/SubjectPersonRelation.cs` | 上游同名 | ~3.7K | 无 |
| `Archive/Relation/SubjectCharacterRelation.cs` | 上游同名 | ~5.3K | 无 |
| `ScheduledTask/ArchiveDownloadTask.cs` | 上游同名 | ~6.1K | 去掉 `EpisodeMetadataRefreshTask` 联动；用 `Plugin.Archive` 取实例 |
| `Archive/ArchiveSyncService.cs` | **新增** | — | 封装下载/解压/建索引/原子替换/状态/删除 |
| `Archive/ArchiveController.cs` | **新增（改写上游 MVC）** | — | Emby `IService + [Route]`，替代 ASP.NET MVC |

合计约 44 KB 上游代码 + 2 个新文件。

---

## 5. 修改文件清单（逐文件）

### 5.1 `Configuration/PluginConfiguration.cs`
- 新增 `ArchiveUsageMode` 枚举与 3 个配置属性（见 §3）。

### 5.2 `Plugin.cs`
- 新增静态字段并在构造时创建数据实例（避免依赖 Emby DI 是否能解析 `ArchiveData`）：

```csharp
internal static ArchiveData? Archive;

public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer) : base(applicationPaths, xmlSerializer)
{
    Instance = this;
    // ... 现有 PluginsPath 逻辑
    var dataPath = applicationPaths?.DataPath ?? applicationPaths?.ProgramDataPath;
    if (!string.IsNullOrEmpty(dataPath))
        Archive = new ArchiveData(Path.Combine(dataPath, "bangumi", "archive"));
}
```
> `IApplicationPaths.DataPath` 若在 Emby 版本上不存在，则改用 `ProgramDataPath`（编译期确认）。

### 5.3 `BangumiApi.Emby.cs`
新增模式判定与下载辅助（`FetchStream`）：

```csharp
private static ArchiveUsageMode ArchiveMode => Plugin.Instance?.Configuration?.ArchiveUsageMode ?? ArchiveUsageMode.Off;
private static bool UseArchive => ArchiveMode != ArchiveUsageMode.Off;
private static bool ArchiveOnly => ArchiveMode == ArchiveUsageMode.ArchiveOnly;
private static ArchiveData? Archive => Plugin.Instance?.Archive;

public async Task<MemoryStream> FetchStream(string url, IProgress<double>? progress, CancellationToken token)
{
    using var client = GetHttpClient();            // 自动走 ProxyServerUrl
    using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
    resp.EnsureSuccessStatusCode();
    var total = resp.Content.Headers.ContentLength ?? -1L;
    var ms = new MemoryStream();
    await using var s = await resp.Content.ReadAsStreamAsync(token);
    var buf = new byte[81920];
    long read = 0; int n;
    while ((n = await s.ReadAsync(buf, token)) > 0)
    {
        ms.Write(buf, 0, n); read += n;
        if (total > 0) progress?.Report((double)read / total);
    }
    ms.Position = 0;
    return ms;
}
```

### 5.4 `BangumiApi.cs`（7 个读取方法）
统一模式：`UseArchive` 时先查离线库；`PreferArchive` 未命中回退在线；`ArchiveOnly` 未命中返回空。

- `GetSubject(id)`
- `GetSubjectEpisodeList(id, type, episodeNumber)`（离线 `SubjectEpisodeRelation.GetEpisodes` 后按 type 过滤）
- `GetRelatedSubjects(id)`
- `GetSubjectPersons(id)` / `GetSubjectPersonInfos(id)`
- `GetSubjectCharacters(id)`
- `GetEpisode(id)`（`PreferArchive` 下按 `DaysBeforeUsingArchiveData` 判断新鲜度，新番走在线）
- `GetPerson(id)`

示例（`GetSubject`）：

```csharp
public async Task<Subject?> GetSubject(int id, CancellationToken token)
{
    if (id <= 0) return null;
    if (UseArchive && Archive is { } a)
    {
        var archived = await a.Subject.FindById(id, token);
        if (archived != null) return archived.ToSubject();
        if (ArchiveOnly) return null;
    }
    return await Get<Subject>($"{BaseUrl}/v0/subjects/{id}", token);
}
```

示例（`GetEpisode`，含新鲜度）：

```csharp
if (UseArchive && Archive is { } a)
{
    var ep = await a.Episode.FindById(id, token);
    if (ep != null)
    {
        var days = Plugin.Instance?.Configuration?.DaysBeforeUsingArchiveData ?? 14;
        var recent = ArchiveMode == ArchiveUsageMode.PreferArchive && days > 0
                     && DateTime.TryParse(ep.AirDate, out var air)
                     && air >= DateTime.Now.AddDays(-days);
        if (!recent) return ep.ToEpisode();
    }
    if (ArchiveOnly) return null;
}
return await Get<Episode>($"{BaseUrl}/v0/episodes/{id}", token);
```

### 5.5 `ExternalIdProvider/SubjectImageProvider.cs`（重要：避免封面丢失）
Archive 的 `Subject.ToSubject()` 里 `Images == null`，`DefaultImage` 为空。必须补在线重定向兜底：

```csharp
var imageUrl = ImageUrlRewriter.Rewrite(subject?.DefaultImage);
if (string.IsNullOrWhiteSpace(imageUrl))
    imageUrl = ImageUrlRewriter.Rewrite(await api.GetSubjectImage(id, "large", cancellationToken));
```

### 5.6 `Configuration/ConfigPage.html` / `ConfigPage.js`
新增「离线数据库」区块（见 §10）。

### 5.7 `Emby.Plugin.Bangumi.csproj`
无需显式 `<Compile Include>`（默认包含本目录所有 `.cs`）；确认未把 `Archive` 加入排除。

---

## 6. 数据层设计要点

### 6.1 索引与查找
- `ArchiveStore<T>.GenerateIndex`：扫描 jsonlines，记录每行 id 的**字节偏移**到 `.idx`；`FindById` O(1) 定位。
- 关系索引：
  - `subject_character.v1.map`（角色 + 声优）
  - `subject_relation.v2.map`（关联条目）
  - `subject_episode.map`（剧集 id 列表）
  - `subject_person.v2.map`（人物/职员 + 职位）

### 6.2 关系对象应做单例缓存（上游的坑）
上游 `ArchiveData.SubjectRelations => new(this)` 每次查询都新建实例 → `Load()` 每次重读整个 `.map`。移植时建议：
- `ArchiveData` 持有 `readonly SubjectRelations _subjectRelations;` 等**单例**；
- 更新完成后调用 `Reset()`（`_initialized = false; _mapping.Clear()`）让其重新加载；
- `ArchiveStore<T>` 可继续按需 new（只是路径对象，成本低）。

### 6.3 路径
`<DataPath>/bangumi/archive/`，临时目录 `<...>/archive/temp/`。参考 `ArchiveData` 内 `BasePath/TempPath`。

---

## 7. 同步/更新流程（ArchiveSyncService + Task）

1. 读 `https://raw.githubusercontent.com/bangumi/Archive/master/aux/latest.json` 拿 `{ id, updated_at, size, browser_download_url }`。
2. 与本地 `version.json`（`ArchiveVersion`）比较；一致则跳过。
3. `FetchStream` 下载 zip（走代理 + 进度）。
4. 校验必需条目：`subject-characters / person-characters / subject-relations / subject-persons` 等。
5. **失效旧版本标记** → 解压各 store 到 temp → 生成索引 → 原子 `Move` 替换。
6. 生成 4 个关系索引。
7. 清理 temp，写 `version.json`，可选触发 `RatingRefreshTask`。
8. 失败时保留旧库与旧版本标记（`InvalidateVersion` 保证不误标成功）。

### 7.1 `ArchiveDownloadTask` 适配
- 上游已带 `#if EMBY` 的 `TaskTriggerInfo.TriggerInterval`，可直接用。
- 周期：`TimeSpan.FromDays(14)`，`MaxRuntimeTicks = 1h`。
- 去掉 `taskManager.Execute<EpisodeMetadataRefreshTask>()`（fork 无此任务）。
- 通过 `Plugin.Instance!.Archive` 取实例，避免 DI 参数。

### 7.2 端点（替代 Jellyfin MVC 控制器）
```csharp
[Route("/Bangumi/Archive/Status", "GET")]  class ArchiveStatus  : IReturn<object> {}
[Route("/Bangumi/Archive/Update", "POST")] class ArchiveUpdate  : IReturnVoid {}
[Route("/Bangumi/Archive/Delete", "POST")] class ArchiveDelete  : IReturnVoid {}

[Authenticated]
public class ArchiveController(ITaskManager taskManager) : IService, IRequiresRequest
{
    // Status: 返回 { path, size, version, updatedAt, exists }
    // Update: taskManager.Execute<ArchiveDownloadTask>(); 立即返回
    // Delete: 删除 archive 目录并重建
}
```
> 安全：Archive 端点建议 **要求登录**（`[Authenticated]`），不要像 `UpdateController` 那样 `[Unauthenticated]`。

---

## 8. 模型适配点（清单）

| 项 | 上游 | 本 fork | 处理 |
|---|---|---|---|
| `Subject.Platform` | `SubjectPlatform?` 枚举 | `string?` + `SubjectPlatform` 字符串常量 | `Data/Subject.cs` 的 switch 返回字符串常量 |
| `Subject.Images` | `null` | `null` | 封面靠 `SubjectImageProvider` 回退（§5.5） |
| `InfoBox.ParseString` | 有 | **有**（`Model/InfoBox.cs`） | 直接用 |
| `RelatedPerson.Images` | 未赋值 | `null` | 演员头像离线缺失（见下） |
| `Episode.Index` | 未赋值（0） | 有 `Index`（ep） | 回卷匹配的 `ep` 分支对离线数据不可用，靠 `Order` 精确/回卷命中 |
| `Person.Type/Career` | 有 | 有 | 兼容 |
| `PersonDetail` | 有 | 有 | 兼容 |

**图片限制（务必知晓）**
- 封面：Archive 不含图片 URL；`PreferArchive` 下通过 `GetSubjectImage` 在线重定向补（§5.5）。`ArchiveOnly`/断网时**无新封面**（只能用已缓存的本地图）。
- 演员头像：离线库人物无 `Images` → `PersonInfo.ImageUrl` 为空。如需补，可二选一：
  1. **可选开关**「人物信息始终走在线」；或
  2. 新增 `PersonImageProvider`（`IRemoteImageProvider`）按 `GetPersonImage` 在线取（fork 目前没有此 provider）。
  建议先不做，作为 M3 优化项。

---

## 9. 框架 / 运行时适配

| 问题 | 处理 |
|---|---|
| `[GeneratedRegex]` 需 .NET7+ | 改 `static readonly Regex LineIdRegex = new("\"id\":\\s*(\\d+)", RegexOptions.Compiled);` |
| `IsFreshMetadataRefresh`（`Microsoft.Extensions.Caching.Memory`） | 本方案**不移植**；改为纯配置开关。若需“手动刷新强制在线”，后续加简单 `AsyncLocal<bool>` 或按钮 |
| `IApplicationPaths.DataPath` | 编译确认；不存在则用 `ProgramDataPath` |
| DI | `ArchiveData` 挂到 `Plugin.Archive` 静态，`BangumiApi`/Task 通过 `Plugin.Instance.Archive` 访问，绕开 Emby DI 解析不确定性 |
| Emby 控制器 | 用 `IService + [Route]`（参考 `UpdateController.cs`），不用 ASP.NET MVC |
| XML 配置序列化 | 枚举按名称序列化；ConfigPage select 的 `value` 用枚举名 |

---

## 10. 配置页 UI 设计

在 `ConfigPage.html` 增加区块（位于「网络」之后、「插件更新」之前）：

```html
<div class="verticalSection"><h2 class="sectionTitle">离线数据库</h2></div>
<div class="selectContainer">
  <select id="ArchiveUsageMode" is="emby-select" label="离线库使用模式">
    <option value="Off">关闭（仅在线）</option>
    <option value="PreferArchive">离线优先，在线兜底</option>
    <option value="ArchiveOnly">仅离线</option>
  </select>
</div>
<div class="inputContainer">
  <label for="DaysBeforeUsingArchiveData">新番走在线天数（仅离线优先）</label>
  <input id="DaysBeforeUsingArchiveData" type="number" min="0" class="emby-input" />
</div>
<div class="inputContainer">
  <div class="fieldDescription">状态：<span id="bangumi-archive-status">-</span></div>
  <button id="bangumi-archive-update" class="raised emby-button" type="button">立即更新离线库</button>
  <button id="bangumi-archive-delete" class="raised emby-button" type="button" style="margin-left:8px">清除离线数据</button>
</div>
```

`ConfigPage.js`：
- `loadArchiveStatus()` → `GET /Bangumi/Archive/Status`，显示版本/大小/时间；
- 更新按钮 → `POST /Bangumi/Archive/Update`（提示“已在后台下载，可稍后刷新状态”）；
- 删除按钮 → `confirmation` 后 `POST /Bangumi/Archive/Delete`。

> 由于现有配置页是 `change` 即保存，`ArchiveUsageMode`/`DaysBeforeUsingArchiveData` 会自动保存，无需额外逻辑。

---

## 11. 健壮性 / 并发 / 失败处理

- **原子替换**：先写 temp，再 `File.Move(...)` 覆盖；失败保留旧文件。
- **版本标记**：导入开始先 `InvalidateVersion()`，成功最后 `SaveVersion()`，避免半成品被当成最新。
- **并发锁**：`ArchiveSyncService` 用 `SemaphoreSlim(1,1)`，防止端点与定时任务同时下载。
- **磁盘/权限**：下载前检查剩余空间（≥ 1.2 GB），失败给出可读提示；临时目录异常时清理。
- **代理**：`FetchStream` 复用 `GetHttpClient()`，自动应用 `ProxyServerUrl`；未配代理则按现有逻辑直连。
- **超时**：下载用长超时（如 10 分钟），与普通 API 5 秒区分。
- **失败降级**：离线库不可用（缺文件/索引损坏）时，`PreferArchive` 自动回退在线；`ArchiveOnly` 返回空并记录日志。

---

## 12. 迁移与兼容

- 默认 `ArchiveUsageMode = Off`，**升级后行为与现在完全一致**。
- `Plugin.Archive` 延迟创建；未启用且无数据时不占资源。
- 不删除/不覆盖用户已有数据；`Delete` 仅删 `DataPath/bangumi/archive`。
- 版本号遵循 `Directory.Build.props`（当前 `1.10.0.10`），发版时 bump 并更新 `version.json`、`releases/<版本号>/`。

---

## 13. 测试与验收

### 13.1 构建
```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```
（UNC 路径需 `-ExecutionPolicy Bypass`）

### 13.2 功能验收清单
1. 默认 `Off`：刮削行为、封面、进度同步与升级前一致。
2. `PreferArchive` + 断网：已绑定条目仍能刮到标题/简介/剧集/关联/人物（封面除外）。
3. `PreferArchive` + 在线：新番（`DaysBeforeUsingArchiveData` 内）走在线，老番走离线（看日志/抓包）。
4. `ArchiveOnly` + 断网：已绑定条目可刮；未绑定搜不到（符合预期）。
5. 封面：`PreferArchive` 下新条目仍能拿到封面（验证 §5.5 兜底）。
6. 更新：代理下载成功、进度可见、版本号变化、失败不破坏旧库。
7. 性能：连续刷新多条，关系索引不重复全量读盘（§6.2）。
8. 清除：删除后状态为空，模式自动回退在线不报错。

### 13.3 边界
- 空库/索引损坏 → 回退在线。
- 磁盘满 → 下载失败并提示。
- 并发更新 → 串行、只生效一次。

---

## 14. 里程碑与工时拆分

| 里程碑 | 内容 | 预估 |
|---|---|---|
| **M1 最小可用** | 14 个 Archive 文件 + 下载任务 + `BangumiApi` 7 方法 + 3 个配置项（先用配置 XML 验证） | 4–6 h |
| **M2 完整** | 配置页 UI、状态/更新/删除端点、封面回退、关系索引单例缓存、原子替换与锁 | +4–6 h |
| **M3 优化（可选）** | `PersonImageProvider` 在线补头像、手动“强制在线刷新”、进度回显、空间预检 | +3–5 h |

---

## 15. 风险与对策

| 风险 | 影响 | 对策 |
|---|---|---|
| Emby `IApplicationPaths` 无 `DataPath` | 编译失败 | 改用 `ProgramDataPath`（编译期验证） |
| 模型字段不一致（Platform/Images 等） | 编译/运行错误 | 按 §8 清单逐项适配，先编译跑通 |
| 离线库很大（451MB+） | 首次下载慢/占盘 | 空间预检、代理下载、显示进度、失败可续 |
| 关系索引每次重读 | 性能差 | §6.2 单例缓存 + `Reset()` |
| 封面在离线模式丢失 | 体验下降 | §5.5 在线重定向兜底；ArchiveOnly 明确告知限制 |
| 演员头像丢失 | 体验下降 | M3 增加 PersonImageProvider 或在线开关 |
| 数据滞后 | 新番元数据旧 | `DaysBeforeUsingArchiveData` 控制；可手动关模式 |

---

## 16. 待确认问题（实施前）

1. ~~`ArchiveUsageMode` 是否保留 `ArchiveOnly`？~~ **已确认：保留**（默认 `Off`，`ArchiveOnly` 作为断网/应急选项，实现成本低）。
2. ~~演员头像是否需要在线补~~ **已确认：先不做，M3 再补**（离线优先时演员头像暂缺，不影响主体刮削）。
3. ~~是否需要“手动强制在线刷新”按钮~~ 暂不做（后续可加）。
4. ~~离线库更新周期是否 14 天~~ **已定：14 天**（`ArchiveDownloadTask` 周期），配置页暂不开放修改。
5. ~~默认模式~~ **已定：默认 `Off`**（安全，升级零影响）。

---

## 17. 实现状态（本次已落地，M2 完成）

- 版本：`1.11.0.0`（`Directory.Build.props` / `version.json` / `releases/1.11.0.0/Emby.Plugin.Bangumi.dll`）。
- 已实现：
  - `Archive/` 数据层（ArchiveStore / ArchiveVersion / ArchiveData / Data/* / Relation/*）；
  - `Archive/ArchiveSyncService.cs`（下载 → 解压 → 建索引 → 原子替换 → 版本标记）；
  - `ScheduledTask/ArchiveDownloadTask.cs`（14 天定时更新）；
  - `Archive/ArchiveController.cs`（Emby `IService`：`/Bangumi/Archive/Status|Update|Delete`）；
  - `BangumiApi` 7 个读取方法接入「模式可选」的离线优先/在线兜底/仅离线；
  - `SubjectImageProvider` 封面在线兜底（避免离线优先丢封面）；
  - 配置页「离线数据库」区块（模式/天数/刷新评分 + 状态/立即更新/清除）；
  - `Plugin` 启动初始化离线库实例。
- 已验证：`build.ps1` 编译通过（0 警告 0 错误）；对 `ArchiveStore` 的索引生成、`FindById`、`ToSubject` 映射、`ArchiveVersion` 往返做了运行时冒烟测试，均通过。
- 待办（M3）：`PersonImageProvider` 在线补演员头像、“强制在线刷新”开关、配置页显示下载进度。


---

## 附：与现有能力的关系

- **HTTP 代理**：`FetchStream` 复用 `GetHttpClient()`，离线库下载自动走代理；这也是国内环境能稳定拉 dump 的关键。
- **API 短时缓存**：离线命中不进缓存逻辑；在线兜底仍走现有 60s 缓存，二者不冲突。
- **图片反代 / 动态图片提供器**：`SubjectImageProvider` 改为优先 `DefaultImage`、空则 `GetSubjectImage` 兜底，兼容现有反代重写（`ImageUrlRewriter`）。
