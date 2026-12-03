# NetClip 与 Ditto (`sabrogden/Ditto`) 深度功能比对与健全度审计报告

- **对标基准**：[sabrogden/Ditto](https://github.com/sabrogden/Ditto)（Windows 平台老牌开源 SQLite 剪贴板增强工具，C++/Win32 生态，迭代近 20 年）
- **当前评估对象**：**NetClip**（Avalonia 12 + .NET 10 + SQLite，对应提交 `64f6d58`，源码分布：`NetClip.Core` 16 文件、`NetClip.Infrastructure` 8 文件、`NetClip.Platform.Windows` 9 文件、`NetClip.App` 33 文件、`NetClip.Tests` 8 文件，32 项单元测试全部通过）
- **文档目的**：系统盘点 NetClip 相较 Ditto **完全缺失的功能** 与 **已实现但尚不完善/不健全的环节**，定位到具体代码文件与实现细节，并形成可执行的优先级演进路线图。

---

## 一、全景能力对比矩阵（12 大维度）

| 维度 | Ditto 能力 | NetClip 当前状态 | 差距评级 | 建议优先级 |
| :--- | :--- | :--- | :---: | :---: |
| **1. 剪贴板格式采集** | 纯文本、图片、文件、**HTML、RTF、自定义格式、一条多格式共存** | 仅纯文本、PNG 图片、文件路径（单一主格式） | 缺失富文本与多格式 | **P0** |
| **2. 隐私与安全过滤** | 应用黑白名单 + **Windows 隐私剪贴板标准格式拦截** | 仅支持按前台进程名黑名单过滤 | 不健全 | **P0** |
| **3. 粘贴与特殊粘贴** | 普通/纯文本粘贴 + **15+ 种 Special Paste** + **按应用自定义按键** + **多选合并粘贴** | 支持普通粘贴、纯文本按钮（仅文本）、固定 `Ctrl+V` | 缺失特殊粘贴/多选/终端兼容 | **P0 / P1** |
| **4. 窗口定位与交互** | 跟随光标 (`At Caret`) / 跟随鼠标 / 记忆位置 / 可调整大小 / `Ctrl+Space` 锁定常驻 / 拖拽 / 右键菜单 | 固定居中、不可调大小、无右键菜单、无拖拽、无 `QuickPaste` 锁定 | 不健全 | **P1** |
| **5. 检索与浏览** | 子串 + **通配符 (`*`/`?`)** + **正则搜索** + 无限滚动分页 + 高亮 | FTS5 `trigram` + 转义 `LIKE`（中文极佳），但硬限制 `Limit=250` 且无正则/通配符 | 不健全 | **P1** |
| **6. 分组、排序与清理** | 树形嵌套分组、手动调整顺序、置顶/分入组/绑热键/永不删除四重清理保护、**按天数过期** | 扁平 1:1 分组 + 自动归类规则 + 置顶保护 + 按数量裁剪 | 不健全 | **P1** |
| **7. 热键与自动化** | 多套全局热键、**单条剪贴项专属热键**、**3 组独立 Copy Buffers**、**命令行控制**、**ChaiScript 脚本** | 仅 1 个主全局热键 + 面板内快捷键 | 缺失较多 | **P1 / P2** |
| **8. 编辑与内容转换** | 独立详情编辑 + 属性编辑 + 脚本转换 | 支持详情编辑、JSON 格式化/压缩/转义（**优于 Ditto 原生**），但图片/文件编辑视图未联动预览 | 局部不健全 | **P1** |
| **9. 跨设备局域网同步** | **Friends 局域网加密同步**（指定好友发送 / 自动全部同步） | 未实现（仅单机本地） | 缺失 | **P2** |
| **10. 数据库与便携性** | 自定义 DB 路径（含环境变量）、**便携模式**、导入/导出、备份/压缩维护 | 固定 `%LocalAppData%\NetClip`、无导入导出与 `VACUUM` 维护 | 缺失 | **P1 / P2** |
| **11. 诊断与工程健壮性** | 成熟异常处理、UIPI 提示、单条大小上限、后台空闲清理 | `WinExe` 写 `Console.Error` 不可见、无单条大小上限、无崩溃/滚动日志文件 | 不健全 | **P0** |
| **12. UI 视觉与跨平台** | 传统 Win32/MFC 列表界面（仅 Windows） | **Apple Liquid Glass 6 屏 UI + 语义分类 + 自动归类规则 + Avalonia 跨平台抽象** | **NetClip 领先** | 保持优势 |

---

## 二、当前项目完全缺失的功能清单

### 2.1 多格式与富文本采集（HTML / RTF / 一条多格式存储）
- **Ditto 实现**：数据库拆分为 `Main`（条目元信息）与 `Data`（一条记录对应多条格式载荷，如同时保存 `CF_HTML`、`CF_RTF`、`CF_UNICODETEXT`、`CF_DIB`）。普通粘贴还原原始富文本格式，`Shift+Enter` 仅提取其中的 `CF_UNICODETEXT` 实现真正意义的“粘贴为纯文本”。
- **NetClip 现状**：`ClipboardEntry` 与 `AvaloniaClipboardGateway` 仅按优先级 `Files -> Bitmap -> Text` 择一读取单一格式；网页、Word、Excel 复制内容会丢失 HTML/RTF 格式，导致设置中的“默认粘贴为纯文本”与“纯文本粘贴”按钮目前缺少与普通粘贴的实质差异。
- **补齐建议**：新增 `clipboard_formats(entry_id, format_name, data_blob)` 表，在 Windows 层补充 `CF_HTML`、`CF_RTF` 读写支持，普通粘贴完整回写格式集合，纯文本粘贴仅写 `CF_UNICODETEXT`。

### 2.2 Windows 隐私剪贴板标准协议拦截
- **Ditto / Windows 生态标准**：主流密码管理器（1Password、Bitwarden、KeePass、Edge/Chrome 密码自动填充、Windows Hello）在复制敏感信息时会向剪贴板写入标准标记格式：
  - `ExcludeClipboardContentFromMonitorProcessing`
  - `CanIncludeInClipboardHistory`（值为 `0`）
  - `Clipboard Viewer Ignore`
- **NetClip 现状**：仅通过前台进程名比对 `IgnoredApps` 白/黑名单，若用户在浏览器内置密码管理器或跨进程插件中复制密码，进程名为 `chrome`/`msedge`，会绕过黑名单直接明文落盘到 SQLite。
- **补齐建议**：在 `WindowsClipboardMonitor` / `AvaloniaClipboardGateway` 读取剪贴板前，通过 Win32 `IsClipboardFormatAvailable` / `RegisterClipboardFormatW` 检测上述隐私标记格式，命中即直接跳过捕获。

### 2.3 特殊粘贴转换菜单（Special Paste）
- **Ditto 实现**：提供右键与快捷键直达的十余种“粘贴时动态转换（不破坏原记录）”能力：
  - 大小写转换：`UPPER CASE`、`lower case`、`Capitalize Case`、`Sentence case`、`Invert Case`、`CamelCase`
  - 空白与换行：`Trim White Space`、`Remove Line Feeds`、`粘贴并追加 1/2 个换行`
  - 开发与路径：`Posixify Paths`（`\` 转 `/`）、`Slugify`、`ASCII Only`
  - 动态生成：`Paste New GUID`、`粘贴当前日期/时间`
  - 图片合并：`多图横向拼接粘贴` / `多图纵向拼接粘贴`
- **NetClip 现状**：仅在详情编辑页提供 `格式化 JSON`、`压缩单行`、`转义字符串`，缺少粘贴时的快捷文本/路径/动态值转换菜单。

### 2.4 多选条目与批量合并粘贴
- **Ditto 实现**：支持 `Ctrl+Click` / `Shift+Click` 选中多条记录后一次性粘贴，按选择顺序自动用换行或自定义分隔符拼接文本，甚至将多张图片拼接为一张长图粘贴。
- **NetClip 现状**：`ListBox` 仅支持单选（`SelectionMode="Single"` 默认），无法批量删除、批量归入分组或批量合并粘贴。

### 2.5 独立剪贴缓冲区（Copy Buffers 1 / 2 / 3）
- **Ditto 实现**：提供 3 组独立于系统剪贴板的缓冲区，用户可配置独立快捷键（如 `Ctrl+Shift+1/2/3` 复制到缓冲区，另一组快捷键从指定缓冲区粘贴），在高频对比搬运两三段固定数据时不污染主剪贴板。
- **NetClip 现状**：未实现。

### 2.6 局域网跨设备加密同步（Ditto Friends）
- **Ditto 实现**：内置 LAN P2P `Friends` 同步，支持配置局域网内多台电脑 IP/主机名、共享加密密码（对称加密传输），支持右键“发送给指定设备”或勾选“自动同步所有复制”。
- **NetClip 现状**：尽管项目名为 **NetClip**，但目前纯本地运行，尚无局域网发现（mDNS/UDP Broadcast）或端到端加密（AES-GCM / TLS）跨设备同步模块。

### 2.7 全局多热键与单条剪贴项专属热键
- **Ditto 实现**：
  - 分别支持独立全局热键：呼出悬浮窗、打开主窗口、直接粘贴最近 1~10 条（无需弹窗）、纯文本粘贴当前剪贴板；
  - 支持给**任意单条常用剪贴记录**绑定专属全局热键（例如给公司抬头/邮箱绑定 `Ctrl+Alt+M`，在任何软件按一下直接打出）。
- **NetClip 现状**：`WindowsGlobalHotkeyService.cs`（第 10 行）硬编码了单个 `HotkeyId = 0x4E43`，仅支持 1 个主呼出热键，无法为工作台、纯文本粘贴或单条常用片段绑定独立全局热键。

### 2.8 命令行控制接口（CLI Automation）
- **Ditto 实现**：支持外部脚本 / AutoHotkey / Stream Deck 通过命令行控制已运行实例：`/Open`、`/Close`、`/Disconnect`（暂停监听）、`/Connect`（恢复监听）、`/PlainTextPaste`、`/Paste:<clipId>`。
- **NetClip 现状**：`Program.cs` 仅通过 `SingleInstanceGuard` 唤醒已有实例主窗口，未解析并转发任何命令行参数。

### 2.9 便携模式、自定义数据库路径与数据导入/导出
- **Ditto 实现**：
  - 支持便携模式（同目录存在配置/可写权限时自动将数据库与配置存于程序同目录）；
  - 支持在设置中修改 SQLite 路径并展开 `%USERNAME%` / `%COMPUTERNAME%` 等环境变量（方便配合 Syncthing/OneDrive）；
  - 支持导入/导出剪贴板记录、数据库备份与 `VACUUM` 空间回收。
- **NetClip 现状**：`SqliteConnectionFactory.GetDefaultDataDirectory()` 固定写入 `%LocalAppData%\NetClip`，缺少便携模式、自定义路径、JSON/ZIP 导入导出、Ditto `.db` 迁移导入以及 `VACUUM` 压缩功能。

### 2.10 右键上下文菜单与拖拽（Drag & Drop）
- **Ditto 实现**：对列表项右键可快速执行特殊粘贴、查看属性、移动顺序、加入分组、导出图片/文本文件、发送给局域网好友；支持直接将条目拖入其他软件窗口（或把条目拖入左侧分组）。
- **NetClip 现状**：`QuickPasteView` 与 `WorkbenchView` 的列表项均无 `ContextMenu`，也不支持 Avalonia 拖拽交互。

### 2.11 脚本扩展（On-Copy / On-Paste Scripting）与生态分发
- **Ditto 实现**：内置 ChaiScript 在复制/粘贴事件时执行用户脚本（自动清洗追踪参数 UTM、脱敏手机号、格式化代码、阻止特定内容入库）；提供多语言 i18n、安装包、Winget / Chocolatey 分发。
- **NetClip 现状**：仅有声明式自动归类规则（`AutoRule`），尚无内容改写规则/脚本钩子，也未接入 i18n 与 Winget/安装包构建。

---

## 三、已实现但尚不完善 / 不健全的功能审计（含源码定位）

以下问题均为当前代码中**已经存在入口或已部分实现，但在真实长期使用中存在缺陷或未闭环**的环节：

### 3.1 设置项“已持久化但尚未真正生效”
1. **`PasteAsPlainTextByDefault` 未产生差异化行为**
   - 位置：`src/NetClip.Core/Models/AppSettings.cs:9`、`src/NetClip.App/Views/PreferencesView.axaml:82`、`src/NetClip.App/ViewModels/MainWindowViewModel.cs:951`
   - 现象：开关可以保存，但因系统目前只采集纯文本，尚未采集 HTML/RTF，且 `ActivateEntryAsync` 也未读取该字段，导致开启与关闭无实际行为差异。
2. **`BlurIntensity`（毛玻璃模糊强度）仅为占位配置**
   - 位置：`src/NetClip.Core/Models/AppSettings.cs:12`、`src/NetClip.App/Views/PreferencesView.axaml:238`
   - 现象：`高 (24px)` / `中 (16px)` / `低 (8px)` 可切换并写入 SQLite，但未绑定到任何实际的模糊半径或 `TransparencyLevelHint` 切换（如低强度切 `Blur` / 高强度切 `AcrylicBlur` / 关闭切 `None`）。
3. **“暂停监听 15 分钟”缺少到期自动刷新 UI 定时器**
   - 位置：`src/NetClip.Core/Services/ClipboardHistoryService.cs:40-67`、`src/NetClip.App/ViewModels/MainWindowViewModel.cs:873`
   - 现象：15 分钟到期后，捕获逻辑会通过惰性判断自动恢复采集，但托盘状态文字与绿/黄指示灯不会在到期瞬间自动刷新，需等到下一次 `RefreshAsync` 或复制事件触发后才更新。

### 3.2 自动粘贴在特殊应用与提权窗口下的兼容性不足
- 位置：`src/NetClip.Platform.Windows/WindowsForegroundWindowService.cs:58, 138`
- 问题：
  1. 粘贴动作硬编码发送 `Ctrl+V`（`SendCtrlV()`），对于 `cmd.exe`、部分 SSH 客户端（PuTTY / Xshell）、Vim/终端类应用需要 `Shift+Insert` 或 `Ctrl+Shift+V` 的场景会粘贴失败；缺少 Ditto 式的**按进程名自定义粘贴按键映射**。
  2. **Windows UIPI 权限隔离问题**：若目标窗口以管理员身份运行（如管理员权限的 PowerShell、任务管理器、提权 IDE），非管理员运行的 NetClip 调用 `SendInput` 会被系统静默丢弃，当前无提权检测或引导提示。
  3. 焦点恢复固定等待 `Task.Delay(70)`，对于 Electron/重型 IDE 在高负载时可能偶发按键过早发出，缺少可配置的粘贴延迟参数。

### 3.3 剪贴板采集缺乏体积保护与高并发/延迟渲染容错
- 位置：`src/NetClip.App/Services/AvaloniaClipboardGateway.cs`、`src/NetClip.Core/Services/ClipboardHistoryService.cs`
- 问题：
  1. **无单条内容大小上限**：若用户从 Photoshop / 4K 录屏 / 超大日志复制几十 MB 数据，PNG 编码与 SQLite 写入会瞬间拉高内存与磁盘占用，缺少类似 Ditto 的 `MaxClipSizeInBytes` 阈值保护。
  2. **大文本 FTS5 索引膨胀**：当前 `clipboard_entries_fts` 对完整 `text_content` 建 `trigram` 索引，若粘贴 2MB 日志文本，trigram 索引体积会急剧膨胀并拖慢插入速度（应对 FTS 索引文本做合理长度截断，如前 64KB，同时正文仍完整保留）。
  3. **孤儿图片文件缺乏启动期巡检清理**：若进程异常退出导致数据库回滚或手动删除库文件，磁盘 `images/` 目录可能残留未被引用的 PNG 文件，缺少定期垃圾回收。

### 3.4 列表硬截断（`Limit = 250`）与搜索模式单一
- 位置：`src/NetClip.App/ViewModels/MainWindowViewModel.cs:455`、`src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs:111-180`
- 问题：
  1. 默认历史上限已设为 `2000` 条，但 `BuildActiveQuery()` 写死了 `Limit = 250` 且未实现滚动触底增量加载（分页 `Offset` 未被 UI 消费），导致第 251 条之后的历史只能靠搜索才能看到，无法直接翻阅。
  2. 搜索仅支持固定子串匹配，不支持 Ditto 的**通配符 (`*`, `?`)**、**正则表达式开关**、**按来源应用/日期范围过滤**，搜索结果中也未高亮命中的关键词片段。

### 3.5 窗口定位、尺寸自由度与多屏适配不健全
- 位置：`src/NetClip.App/Views/MainWindow.axaml:10`、`src/NetClip.App/Views/MainWindow.axaml.cs:127-140`
- 问题：
  1. `CanResize="False"` 固定死了窗口宽高，高分屏/超宽屏或窄屏笔记本无法按需拖拽缩放尺寸，也不记忆用户上次拖动后的位置。
  2. `PositionOnScreen()` 仅在当前窗口所在屏幕居中显示，缺少 Ditto 极具口碑的 **跟随输入光标 (`At Caret`)** 与 **跟随鼠标位置 (`At Cursor`)** 两种呼出定位模式（对双屏/大屏用户效率提升极大）。
  3. `QuickPaste` 模式失焦必隐藏，缺少 Ditto 的 `Ctrl+Space` 一键切换“始终保持打开（Always on Top 锁定）”，在需要连续粘贴多条记录时需反复按 `Alt+V`。

### 3.6 分组、置顶与清理保护体系不够完整
- 位置：`src/NetClip.Infrastructure/Data/SchemaMigrator.cs`、`src/NetClip.Infrastructure/Data/SqliteClipboardRepository.cs:376-423`
- 问题：
  1. **清理保护范围偏窄**：`PruneOverflowAsync` 和 `ClearUnpinnedAsync` 仅保护 `is_pinned = 1` 的记录；而 Ditto 明确保护四类条目：**已置顶**、**已加入分组**、**已绑定独立热键**、**单独标记“永不自动删除”**。当前用户辛辛苦苦整理进“常用部署命令”分组的记录，若未手动置顶，仍可能在超上限或一键清空时被误删！
  2. **缺少按天数过期清理**（如“自动清理 30 天前未使用的普通记录”）。
  3. **分组层级受限**：`clip_groups` 仅支持单层目录，且每条记录只能归属 1 个分组（1:1），无法像标签一样多维度归类或建立子分组。
  4. **缺少手动排序**：无法在置顶区或分组内手动上移/下移条目顺序（固定 `^1`–`^9` 槽位）。

### 3.7 界面与可观测性细节瑕疵
1. **自动规则暂停态视觉未区分**：`src/NetClip.App/Views/GroupsRulesView.axaml` 中规则状态按钮的 `Background` 固定绑定为 `{DynamicResource AccentStrongBrush}`，导致“已暂停”的规则与“已启用”一样显示为实心蓝色胶囊（设计稿 `_2` 中已暂停应为柔和中性灰胶囊）。
2. **详情编辑页对图片/文件条目体验不完整**：`src/NetClip.App/Views/DetailEditView.axaml` 始终渲染大号代码文本框（编辑图片/文件时实际上是在修改 `PreviewText` 备注），未在左侧同步展示图片大图或文件路径列表，且顶部 JSON 工具条在非文本条目下仍可见。
3. **`WinExe` 模式下错误日志不可见**：`src/NetClip.App/App.axaml.cs:151, 170` 使用 `Console.Error.WriteLine` 记录捕获与启动异常，但桌面发布包为 `OutputType=WinExe`（无控制台窗口），线上用户遇到剪贴板锁冲突、SQLite 异常或热键冲突时无法留存排查日志，急需引入滚动文件日志（如 `%LocalAppData%\NetClip\logs\netclip-.log`）与全局未捕获异常兜底。

---

## 四、NetClip 相对 Ditto 的差异化优势（需持续保持）

在追齐 Ditto 成熟能力的同时，NetClip 已经建立起若干 Ditto 不具备的现代优势：
1. **现代 Apple Liquid Glass 视觉与 6 屏一体化体验**：原生的浅/深双主题玻璃视觉、三栏工作台与紧凑悬浮窗无缝切换、自定义玻璃托盘气泡窗，显著优于 Ditto 偏传统的 Win32/MFC 界面。
2. **开箱即用的语义内容识别与开发者友好编辑**：内置 JSON / Code / CLI / Link 语义分类、详情页内置 JSON 格式化/压缩/转义与实时语法校验、声明式自动归类规则（无需写 ChaiScript 即可上手）。
3. **精准的中英文混合检索**：SQLite FTS5 `trigram` + 1~2 字转义 `LIKE` 双路径策略，中文短词检索精准度高。
4. **清晰的分层与跨平台扩展架构**：`Core` / `Infrastructure` / `Platform.Windows` / `App` 解耦完善、具备完整 xUnit 自动化测试，后续扩展 macOS / Linux 成本远低于纯 MFC 项目。

---

## 五、分阶段补齐路线图（建议执行顺序）

```mermaid
flowchart LR
    P0["P0 健壮性与底线安全\n隐私格式拦截 / 分组免删保护\n文件日志 / 体积上限 / UI细节修复"]
    P1["P1 核心效率追齐 Ditto\nHTML+RTF多格式 / Special Paste\n光标跟随定位 / 无限滚动 / 终端自定义按键"]
    P2["P2 高级功率用户能力\n多选合并粘贴 / Copy Buffers\n多热键与单条热键 / 导入导出与便携模式"]
    P3["P3 迈向真正的 NetClip\n局域网加密 P2P 同步 (Friends)\nCLI 控制 / 脚本钩子 / Winget 发布"]

    P0 --> P1 --> P2 --> P3
```

### Phase P0 — 健壮性与零缺陷修复（最高优先级，1~2 天）
- [ ] **隐私剪贴板标准格式拦截**：检测 `ExcludeClipboardContentFromMonitorProcessing`、`CanIncludeInClipboardHistory`、`Clipboard Viewer Ignore`，彻底防止浏览器/密码管理器明文密码落库。
- [ ] **清理保护补齐**：`PruneOverflowAsync` 与 `ClearUnpinnedAsync` 同步保护**已加入分组的条目**，并新增单条 `never_auto_delete` 字段。
- [ ] **单条大小上限与 FTS 截断**：增加可配置的 `MaxClipSizeMB`（默认 25MB），FTS5 索引正文限制前 64KB 避免大日志拖慢库写入。
- [ ] **修复 4 处已知 UI/接线细节**：
  - `GroupsRulesView` 规则“已暂停”按钮切换中性灰样式；
  - `DetailEditView` 针对图片/文件条目显示预览与备注编辑区，并隐藏不适用的 JSON 工具条；
  - `BlurIntensity` 真实联动 `TransparencyLevelHint`（高=`AcrylicBlur` / 中=`Blur` / 低=`Transparent`）；
  - 15 分钟暂停补充到期定时器自动刷新托盘与主界面状态。
- [ ] **结构化文件日志与全局异常捕获**：写入 `%LocalAppData%\NetClip\logs\`，替换 `Console.Error.WriteLine`。

### Phase P1 — 核心效率全面追齐 Ditto（3~5 天）
- [ ] **多格式富文本架构（Schema v3）**：新增 `clipboard_formats` 表支持 `CF_HTML`、`CF_RTF` 与 `CF_UNICODETEXT` 共存，让 `Shift+Enter` 与 `PasteAsPlainTextByDefault` 真正实现“剥离富文本样式”。
- [ ] **Special Paste 与右键上下文菜单**：在列表与预览区加入完整右键菜单及 12+ 种常用粘贴转换（大小写、去换行、Trim、Posixify 路径、GUID、当前日期时间）。
- [ ] **窗口定位与自由度升级**：支持 **跟随输入光标 (`At Caret`)**、**跟随鼠标 (`At Cursor`)**、**记忆上次位置**、窗口可缩放与 `Ctrl+Space` 锁定常驻。
- [ ] **终端兼容与按应用自定义粘贴按键**：支持为 `cmd` / `WindowsTerminal` / `putty` 等配置 `Shift+Insert` 或 `Ctrl+Shift+V`，并检测目标窗口管理员权限（UIPI）给出友好提示。
- [ ] **分页加载与高级搜索**：突破 `Limit=250` 实现滚动触底分页加载；搜索栏支持通配符 (`*`/`?`)、正则模式开关与命中关键词高亮。

### Phase P2 — 高阶生产力特性（5~7 天）
- [ ] **多选批量操作与合并粘贴**：支持 `Ctrl/Shift` 多选，合并文本粘贴（可选换行/逗号分隔）、批量移入分组与批量删除。
- [ ] **多全局热键 + 单条剪贴项专属热键**：重构 `WindowsGlobalHotkeyService` 支持多 `HotkeyId` 注册（工作台热键、纯文本粘贴热键、单条片段专属热键）。
- [ ] **Copy Buffers（3 组独立缓冲区）** 与 **按天数自动过期清理**。
- [ ] **便携模式、自定义 DB 路径与数据维护**：自动识别程序同目录 `portable.flag`、支持 `VACUUM` 压缩与 JSON/ZIP 导入导出（含 Ditto `.db` 一键迁移导入器）。
- [ ] **拖拽支持**：支持从列表拖出文本/图片/文件到外部软件，以及拖入左侧分组。

### Phase P3 — 生态与跨设备联机（实现 `NetClip` 终极愿景）
- [ ] **局域网 P2P 加密同步（对标 Ditto Friends）**：基于 mDNS / UDP 广播自动发现局域网设备 + AES-256-GCM 共享密钥加密传输，支持“发送单条到指定设备”与“自动双向同步”。
- [ ] **命令行自动化参数**：支持 `/Open`、`/Workbench`、`/Pause`、`/Resume`、`/PlainTextPaste`、`/Paste:<id>`。
- [ ] **On-Copy / On-Paste 规则改写插件**（如正则自动去除 URL 追踪参数 `?utm_...`）与 **Winget / 安装包自动化发布**。
