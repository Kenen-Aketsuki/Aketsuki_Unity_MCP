---
name: unity-cmd
description: 向本项目的 Unity 编辑器下发 JSON 指令、查询编辑器状态、读取指令执行报告时使用。适用于"把某个界面/节点生成到 Unity 场景里"、"执行 ui_*.json"、"看 Unity 现在能不能收指令"、"刚才那条指令为什么失败"等场景。触发词：Unity 指令、下发指令、执行指令文件、ui_round_menu、Unity 状态、执行报告。
---

# unity-cmd：向 Unity 编辑器下发指令

本项目在 Unity 编辑器里跑着一个只监听本机的 HTTP 指令服务（`Aketsuki.UnityMcp`）。
本 Skill 是它的**客户端半边**：负责探活、发送、把执行报告读成人能看懂的样子。

> **⚠️ HTTP 200 ≠ 指令成功（DOC-001）。** 业务失败时服务端照样返回 200，
> 成败只在 body 的 `ok` / `records[].status` 里。**先看 `body.ok`，失败就立刻读 `summary` 与 `failures`**
> ——这两个字段是专门为避免"`ok:false` 被长上下文淹没"加的，都排在 `records` 之前。
> 想确认"这次是不是真的编译了"，查 `/v1/status` 的 `lastCompile.requestedUtc` 与 `rejectedReason`
> （被拒时 `rejectedReason` 非空，且 `requestedUtc` 会比 `finishedUtc` 新）。

服务端由 `CommandHttpServerBoot` 在编辑器启动和每次域重载后**自动拉起**，正常情况下不需要用户点任何按钮。
连不上通常是这三种情况：Unity 没开着、正在重编译（旧进程已断开、新域还没起来）、或用菜单
`Tools / 指令系统 / HTTP 指令服务` 手动关掉了。先 `status` 确认，再对症处理，不要反复重试。

## 快速开始

```bash
python scripts/send.py status                 # 探活 + 看编辑器状态（含当前指令与耗时）
python scripts/send.py commands               # 列出全部可用指令（联网，权威）
python scripts/send.py catalog                # 读本地清单（不联网，编辑器没开也能列）
python scripts/send.py resolve                # 端点定位诊断：列出所有候选并说明最终连哪个
python scripts/send.py send <文件>.json        # 下发并同步等执行报告
python scripts/send.py send <文件>.json --dry-run   # 只校验不真执行
python scripts/send.py send <文件>.json --request-id <ID>  # 幂等下发（重试不会二次执行）
python scripts/send.py cancel                 # 请求协作式取消当前批次
python scripts/send.py compile                # 编译 + 等待 + 回传错误（改 .cs 后的闭环）
python scripts/send.py seq <步骤>.json         # 顺序执行多步，步间由客户端等待（跨帧节奏）
python scripts/send.py status --target <工程>   # 跨工程：按工程全名/路径定位另一个工程的编辑器
python scripts/send.py prune [--dry-run]       # 清全局索引里指向已删工程的条目（不连编辑器）
```

客户端从 `<工作空间>/.workbuddy/UnityEditCommand/.http-info.<projectHash>` 读取端口与令牌，
**不要硬编码端口**——端口被占用时服务端会自动避让，写死必然连错。
文件名带工程 hash（工程路径 SHA1 前 8 位）：同一工作区下同时开着多个 Unity 工程时，
各自的信息文件互不覆盖。旧版无 hash 的 `.http-info` 仍被兼容读取（过渡期）。

### 跨工程选址（`--target`）

`.http-info` 是**按工作区**分散的，脚本默认只认自己所在的那个工作区。在一份 MCP 仓库里
跑 `send.py status`，看不到隔壁工程的编辑器 —— 报出来是「Unity 编辑器可能没开着」，
**这是假阴性**（2026-11-03 实际踩到：编辑器活得很好，在 57843，脚本却对着本仓库残留的
57831 扫了一圈说"没开"）。

`--target` 把 Unity 侧写的**全局索引**（`%LOCALAPPDATA%\Aketsuki\UnityMcp\targets\*.json`）
暴露给 CLI，三种写法等价，都能落到同一个工程根：

```bash
python scripts/send.py status --target MyUnityProject    # 工程名（**必须全名**，子串不认）
python scripts/send.py status --target D:/Work/MyUnityProject # 工程根路径（盘符随本机）
python scripts/send.py status --target ".../.http-info.df0c4d80"          # 信息文件
```

- 名字有歧义（两个同名 clone）时**报错并列出全部候选**，绝不猜一个 —— 猜错等于把指令发进别人工程。
- **只认全名**（2026-11-11 拍板）。子串/前缀**一律拒绝**，报错里会把"名字含这段字"的工程名列出来，
  让你照着改。
  起因：2026-11-07 `--target A` 而 A 的索引条目当时不在（正在重编译），脚本回落到名字以 `A` 开头的
  `A_back`，指令差点发进隔壁工程。当时只加了一句提示（还只写 stderr）——调用方照样会踩，
  所以改成硬拒绝：**宁可让你多打几个字，也不许静默换工程**。
- 名字以 **全局索引里写的那个为准**，它通常是**工程根目录名**，可能与自己记的别名（部署脚本里的
  `targets[].name`、平时口头叫的短名）并不相同。报错会把索引里的条目原样列出来——照着抄那一个，
  或者干脆给工程根路径。
- 全局索引条目**可能残留**：编辑器崩溃/被强杀时不撤条目。按名字选址会先滤掉磁盘上已不存在的工程根；
  想清干净用 `send.py prune`（服务端每次发布索引时也会顺手清一遍，判据都是"`projectPath` 指向的目录没了"）。
  注意 prune 只按"目录不存在"判死、**不按时间删**——"最近没打开但工程还在"的条目会保留。
  `unity_targets` 的 `probe=true` 才是判活的那一步。
- 指定后进入**严格选址**：只认 `projectPath` 完全一致的编辑器，连不上就失败，绝不降级到隔壁工程。
- `--target` 与 `--project-root` 是同一件事，同时给会直接报错。
- 不带 `--target` 且本工作区一个端点都连不上时，报错里会列出全局索引里的其它工程，
  提示你加 `--target` —— 别再把"别的工程开着"误读成"Unity 没开"。

### 端点定位（最重要的一件事）

同一个工程目录里可能同时跑着多个 Unity 进程，它们都会加载同一套 Editor 程序集并各自起监听。
典型的是资源导入工作进程 `AssetImportWorker0/1`（命令行带 `-batchMode`）——它们 `ping` 得通、
`status` 也正常，但**不跑 `EditorApplication.update`**，指令进了它们的队列就永远不被消费。
因此客户端在发指令前会先问一句「你是谁」（读 `/v1/status` 的 `identity` 块），**只往自证为
交互式编辑器（role=editor、interactive=true）的那个端口发**，其余一律避开。

耗时有两种：主信息文件那条同时满足「来自本工程信息文件 + `role=editor` 且 `interactive=true`
+ `projectPath` 与 `--project-root` 完全相等」时**立刻收手**（实测 `status` 0.13 秒）；
任一条件不满足就退回全量探测（老行为，约 18 秒）。`resolve` 子命令永远全量探测——
它的价值就是把候选列全。

判定完全依赖服务端自报的身份，**不查进程、不猜端口**：

1. 候选来源（按优先级，去重）：`--url` 显指 → 本工程信息文件 `.http-info.<hash>` →
   其它信息文件与各实例自述副本 `.http-info.<hash>.<pid>` → 信息文件给出的端口避让区间
   （默认 57831 起、向后 10 个）扫描。
2. 对每个候选 `GET /v1/status`，取出 `identity` 块。
3. 选择顺序：**`projectPath` 属于本工作区的交互式编辑器** > 其它交互式编辑器 > 身份不明的 > 明确不能执行的。
   第一档用 `projectPath` 比对，避免端口扫描扫到隔壁工程的编辑器（同机多工程时很常见）。
4. 万一最终选中的端点不是交互式编辑器，`send` 会拒绝下发（退出码 5），除非加 `--force`。

`resolve` 子命令只做定位、不下发，用来在"卡住"时看清到底连到了谁。怀疑连错进程时第一时间跑它，
而不是去翻 `netstat` / 进程命令行（那只是兜底手段）。

### 顺序执行（客户端侧等待，`seq`）

服务端**一条指令只占一帧、一个批次在一个 tick 内跑完**，所以"点一下 → 等动画 → 再看结果"
只能由客户端控节奏。`seq` 就是那个控制器：**一次一步、各自一个 HTTP 请求、步间自己 sleep**，
服务端零改动，随时可以不用它。

```bash
python scripts/send.py seq steps.json            # 人看的排版
python scripts/send.py seq steps.json --json     # 机读：{"ok":…,"total":…,"steps":[…]}
python scripts/send.py seq steps.json --dry-run  # 每步都只校验
```

步骤文件（顶层 `steps` 数组；也可以直接给普通的 `{"commands":[…]}`，那就当单步脚本）：

```json
{
  "steps": [
    { "label": "点开始按钮",
      "commands": [ { "id": "runtime.click", "params": { "target": "[scene:Level1]UIRoot/BtnStart" } } ],
      "waitAfterMs": 800 },
    { "label": "确认界面变了",
      "commands": [ { "id": "runtime.hierarchy", "params": { "root": "[scene:Level1]UIRoot" } } ] }
  ]
}
```

| 字段 | 默认 | 说明 |
| --- | --- | --- |
| `label` | `第 N 步` | 输出里的名字 |
| `commands` | 必填 | 与 `send` 的指令数组同构 |
| `waitAfterMs` | 0 | **这一步成功后**等多久再发下一步（最后一步不等待） |
| `stopOnError` | `true` | 这一步失败后是否停止后续步骤 |
| `waitBusy` | 取 `--wait-busy` | 发这一步前若编辑器在编译/刷新，最多等几秒 |

退出码：`0` 全部成功、`1` 某步失败或有步未执行、`3` 某步被协议层拒绝、`4` 等空闲超时、`2` 步骤文件本身不合法。
带 `--request-id X` 时每步派生 `X-1`、`X-2`……，重跑整份脚本不会把已成功的步骤再执行一遍。

**别把它当帧级同步用**：`waitAfterMs` 是墙上时间，帧率波动时不准。要确认状态，宁可在下一步
轮询 `runtime.hierarchy` / `editor.state` 看真实结果，而不是把 sleep 调长、调准。

## MCP 通道（推荐给 AI Agent 用）

除了 CLI（`send.py`），同一套能力还以标准 **MCP 服务器**形式提供：
`scripts/unity_mcp_server.py`（stdio 传输，**Unity 服务端零改动**）。

**为什么是 stdio 桥，而不是在 Unity 里原生实现 MCP HTTP 服务**：MCP 的 HTTP 传输要求在配置里
写死一个 URL，而本系统的核心价值是「端口避让 + 多工程共存」，写死端口就退化成抢端口；
stdio 桥把发现逻辑关在桥进程内部（复用 `send.py` 的 `.http-info.<hash>` / 身份自证），
宿主只看到一条干净的 stdio 通道。

### 启用

配置写在 `~/.workbuddy/mcp.json`，**一条 server 管所有工程**：

```json
{
  "mcpServers": {
    "unity-cmd": {
      "command": "<python 绝对路径>",
      "args": [
        "<任一工程>/.workbuddy/skills/unity-cmd/scripts/unity_mcp_server.py",
        "--tool-mode", "meta"
      ]
    }
  }
}
```

写完后**必须到连接器管理页点「信任」**，MCP 才会真正启动。

> 如果本项目是通过 **UnityPackage** 引入指令系统的，以上步骤可以跳过：
> 菜单 `Tools / 指令系统 / MCP / ① 安装桥到本工程` 会自动复制脚本并合并 mcp.json
> （保留文件里其它 MCP 服务、写前自动备份、**顺手清掉上一代按工程派生的 `unity-cmd-*` 条目**）。
> 装完仍需要手动点一次「信任」。

**为什么不再需要每工程一条**：桥会读全局索引
（`%LOCALAPPDATA%\Aketsuki\UnityMcp\targets\*.json`，由 Unity 侧 `GlobalTargetRegistry` 写入）
发现本机所有开着的工程。只开一个时自动选中；开多个时用 `target` 参数指定。
上一代每种工程一条 server 的做法，会让上下文成本 ×N，已废弃。

### 工具模式（`--tool-mode`）

| 模式 | 工具数 | 体积 | 适用 |
| --- | --- | --- | --- |
| `meta`（默认） | 6 | ~3.3k 字符 | 常态。模型按需用 `unity_list_commands` 查指令名 |
| `group` | ~21 | ~11k 字符 | 不想多一轮查询、又嫌全量太贵。按域折叠成 `unity_<域>`，`action` 用 enum 列全 |
| `full` | 全部（70+） | ~30k 字符 | 只在需要"一条指令一个细粒度 schema"时用。上一代的默认行为 |

也可以用环境变量 `UNITY_MCP_TOOL_MODE` 指定，优先级低于命令行参数。

### 工具集（`meta` 模式）

| 工具 | 用途 |
| --- | --- |
| `unity_status` | 编辑器状态 + 当前执行中的指令与耗时 |
| `unity_targets` | 列出本机开着的 Unity 工程（`probe=true` 时逐个探活） |
| `unity_execute` | 一次下发多条指令（服务端串行执行），支持 `dryRun` / `requestId` |
| `unity_list_commands` | 指令清单（`prefix` 收窄、`verbose` 看参数、`refresh` 强制重取） |
| `unity_cancel` | 协作式取消当前批次 |
| `unity_compile_and_wait` | 触发重编译并等到编辑器重新空闲（跨域重载自动重连） |

**除 `unity_targets` 外，所有工具都接受 `target` 参数**，三种写法等价：
工程名（`MyUnityProject`）、工程根绝对路径、`.http-info.<hash>` 绝对路径。
省略时的行为：唯一活工程 → 自动用；多个并存 → 报错并列候选；显式指定过一次 → 之后沿用。

`group` 模式下额外有 `unity_gameobject` / `unity_prefab` / `unity_scene` / `unity_ui` /
`unity_component` / `unity_asset` / `unity_editor` / `unity_runtime` / `unity_adb` /
`unity_file` / `unity_addressables` / `unity_consent` / `unity_var` / `unity_capture` /
`unity_misc`，调用形如 `{ "action": "find", "params": {...} }`。

`full` 模式下才有 typed 工具：`unity_asset_compile`、`unity_file_write`……
命名规则是「指令 ID 的点换成下划线」，schema 由服务端 `/v1/commands` 的 `usage` 实时解析
（单一来源，不在桥里手写，避免与 `CommandAttribute` 漂移）。

Unity 没启动时 `tools/list` 仍会在半秒内返回元工具，调用会得到清晰的中文提示，
不会卡住、也不会崩。`group` / `full` 模式下此时还会**退化成只有元工具**——
它们依赖服务端 `/v1/commands` 生成，编辑器不在就没有来源。这不是包丢了。
这条曾经真的坏过：`tools/list` 整个抛 `-32603`、客户端里一条工具都没有（BUG-011）。
现在桥有兜底，`unity_status` 永远调得到。

## 指令速查（`meta` 模式下先看这里，能省一次 `unity_list_commands`）

> **第一选择是读本地清单，不是这张表。** 服务端每次启动 / 域重载都会把当前指令集写成
> `<工作空间>/.workbuddy/UnityEditCommand/commands.<projectHash>.json`（与 `.http-info` 同目录）。
> `send.py catalog` 直接读它、**不发 HTTP**；MCP 的 `unity_list_commands` 在连不上编辑器时
> 也会自动退回它，并在输出里标注"这是快照"。
>
> 清单一律是**快照**：包升级、模块增删（`ProjectB` 不装 `adb.*`）都会让它过期。
> 真正下发前以服务端为准；刚部署完新指令时用 `unity_list_commands {refresh: true}`。

**清单里有什么**：每条指令的 `id` / `description` / `usage` / `editorOnly` /
`runtime` / `playState` / `requiresConsent`，与 `/v1/commands` 同一份字段（服务端同一段代码生成，
不会漂移）。清单顶层还有 `generatedUtc`、`protocolVersion`、`identity`（工程名与路径）。

下面是本仓库（`com.aketsuki.unity-mcp`）的完整指令集，供肉眼扫。目标工程可能没装某个模块
（如 `ProjectB` 不装 `adb.*`），也可能带着**未合入分支**的指令（`capture.*` 目前在
`develop_screen_viewer` 上），以清单或 `unity_list_commands` 的实际返回为准。

**GameObject**（`gameobject.*`）：`create` 建节点、`instantiate` 实例化 Prefab（保连接）、
`find` 按名/类型/路径找、`rename`、`setActive`、`setParent`、`setProperty`（layer/tag/isStatic）、
`duplicate`、`destroy`

**场景**（`scene.*`）：`list` / `hierarchy` / `inspect` / `state` / `open`※ / `reload`※ /
`save` / `create` / `delete`（※ 敏感操作，会弹确认框）

**Prefab**（`prefab.*`）：`tree` 看结构、`addNode` / `removeNode` / `delete` / `renameNode` /
`duplicateNode` 改结构、`setActive` 开关节点、`instantiatePrefab` 放场景、`replaceWithInstanceOf` 换成实例

> **同一个 prefab 的多条写指令可以放进同一个批次。** 以前每条都独立 `Load → Save → Unload`，
> 中间任何东西拿到旧副本（PrefabStage 的 Auto Save、异步导入）就会把新节点整体写没，
> 而返回全是 `ok:true`（BUG-018）。现在整批共用一份内存副本、逐条提交、批次结束统一卸载；
> `prefab.tree` / `component.get` 在批次里读到的也是内存态，不是磁盘旧值。**别再为了"稳"把它拆成 seq。**
> 反过来说：某条指令失败时，它改到一半的节点不会落盘（磁盘停在上一条成功指令的状态）。

> **改 prefab 里的激活态请用 `prefab.setActive`，别用 `gameobject.setActive`。**
> 后者只在当前已加载场景里找节点；在 prefab 编辑模式下同一个层级路径会命中**场景里的实例**，
> 改了场景文件还返回成功（IMPR-017）。现在给 `gameobject.setActive` 带 `prefab` 参数也能改资产，
> 且命中场景实例时会明确 warning。

**UI**（`ui.*`）：`canvas` / `uiRoot` / `node` / `button` / `image` / `text` / `tmpText` /
`savePrefab`

**组件**（`component.*`）：`add` / `remove` / `get` / `setField` / `setFields`（多字段原子写）

**资源**（`asset.*`）：`refresh` / `save` / `compile` / `compileReport` / `importSprite`

**动画**（`animator.*`，装状态机用）：`controller.create`（新建，缺省把首层权重写成 1——
`CreateAnimatorControllerAtPath` 建的层 `m_DefaultWeight` 是 0，权重 0 等于不参与混合）/
`parameter.add` / `parameter.remove` / `state.add` / `state.remove` /
`transition.add`（`from`/`to` 认 `AnyState` / `Entry` / `Exit` 保留字，`hasExitTime` 默认 false）/
`transition.remove` / `controller.get`（只读，别再去硬啃 `.controller` 的 YAML）

**编辑器**（`editor.*`）：`state` 只读、`play`※ / `stop`※ 进出 Play（敏感操作）

**运行时**（`runtime.*`，默认关闭，需在控制台开「启用运行时指令」）：
`play` / `stop` / `hierarchy` / `click` / `scroll` / `input`

**ADB**（`adb.*`，仅装了 adb 模块的工程）：`devices` / `logcat.start` / `logcat.read` /
`logcat.status` / `logcat.stop`

**其它**：`file.read` / `file.write` / `file.run`、`var.dump` / `var.set`、
`console.read`、`log`、`batch`、`commands.list`、`command.cleanup`、
`consent.list` / `consent.fetch`、`addressables.addEntry` / `addressables.removeEntry`

### 协议实现要点（改桥时别踩）

- **stdout 只允许 MCP 消息**：每行一条**紧凑** JSON（`separators=(",", ":")`），
  消息内不得含换行；所有日志走 stderr。Windows 上还必须 `reconfigure(encoding="utf-8", newline="\n")`，
  否则默认 cp936 / `\r\n` 会让客户端解析失败。
- **每请求独立线程**：慢的 `execute` 不能挡住 `cancel` / `status` 这类需要穿透的调用。
- **端点缓存**：显式目标（`project_root` / `info_path` / 全局索引）走
  `send.target_from_project_root`，只读该工程的信息文件，**不碰 `send` 的模块级全局状态**——
  这是能同时服务多个工程的前提。只有完全没有目标线索时才退回 `send.discover` 的端口扫描。
- **`target` 绝不能混进指令 params**：它是桥自己的寻址参数，混进去服务端会当成未知参数报错。

## 编辑-编译-纠错闭环（改 .cs 必须走这条）

改完脚本后的固定动作，不要跳过：

1. 写文件（CLI 用 `file.write` 指令；MCP 用 `unity_file_write`）
2. `python scripts/send.py compile`（MCP 用 `unity_compile_and_wait`）
3. 读返回结果：
   - 成功 → 继续下一步
   - 失败 → 按 `文件(行,列): error CSxxxx: ...` 改代码，回到第 1 步
4. 直到编译通过再下发任何依赖新代码的指令

**为什么必须读结果**：编译失败时 Unity 一样会回到空闲状态。只等"编辑器空闲"
就当成成功，会让 AI 误判，之后所有指令都跑在**旧程序集**上，行为与代码不符，然后开始胡乱归因。

三条读取途径：

| 途径 | 内容 | 用在哪 |
| --- | --- | --- |
| `send.py compile` / `unity_compile_and_wait` | 编译 + 等待 + 失败时回传错误（退出码 1 / isError=true） | 主流程 |
| `asset.compileReport` 指令 | 最近一次编译的完整列表（assembly / file / line / column / message） | 需要明细或单独复查 |
| `/v1/status` 的 `lastCompile` | 摘要：`ok` / `errorCount` / `warningCount` / `durationMs` | 一眼看"上次编译过没过" |

**"上一次编译成功"不等于"你这次的改动编译过了"**：Play 模式下发 `asset.compile` 会被拒
（编辑器不允许在预览状态编译），此时 `ok` / `finishedUtc` 仍然是**上一次**的值。
`asset.compileReport` 的摘要在这种情况下会明确写成「这一次编译请求被拒，代码没有被编译：…」，
并附上"最近一次真正完成的编译在何时"；`data.rejectedReason` 非空 / `requestedUtc` 比
`finishedUtc` 新，是同一件事的机读判据。**摘要说"成功"而 `rejectedReason` 非空时，以被拒为准。**

**要证明"这次真的编出来了"，看磁盘产物，别看 `Library/ScriptAssemblies/` 的时间戳**：
`compile --clean` 干净重编之后，如果产物与上一版逐字节相同，Unity 的增量复制会**跳过**
`Library/ScriptAssemblies/<程序集>.dll`，mtime 停在旧值——只看它会得出"编译压根没跑"的结论。
可信判据：`Library/Bee/artifacts/*.dag/`（含 `post-processed/`）下同名 dll 的 mtime、
`lastCompile.finishedUtc` 与 `durationMs`，再按 UTF-16LE 在二进制里搜新加的类型名 / 方法名，
确认符号真的进了程序集。三条对上才算"这次的代码编出来了"。

**离线编译工具（`unity_offline_compile.py`）只是参考，且它曾经假绿**：它对 asmdef 程序集是
「按 asmdef 目录实扫 + 并上 Unity 生成的 csproj 清单」，早期只扫 `Assets/`，
于是 `Packages/` 下的 UPM 包一个文件都扫不到、退回读那份**滞后的 csproj**，
把新写的类报成一屏假 `CS0103`（"当前上下文中不存在名称 Xxx"，而文件明明在盘上）。
看到这类"名称不存在"而文件确实存在时，先怀疑工具，不要怀疑代码。

**编译错误 vs 运行时错误**：上面管的是"编不编得过"。若编译通过但跑起来异常
（NullReferenceException、资源缺失等），用 `console.read`：

```json
{"commands":[{"id":"console.read","params":{"count":30,"type":"error"}}]}
```

`type` 可选 `all` / `error` / `warning` / `log`；`contains` 可做文本过滤；`clear:true` 读完清空。

> 已知限制：编译**失败**时不会发生域重载，服务仍然存活、能正常回答"错在哪"——这是闭环成立的前提。
> 编译**成功**会重载域，内存里的完整消息列表会清空，但摘要存在 `SessionState` 里，`lastCompile` 仍可查。

## Android 真机日志（`adb.*` 五条指令）

要验证"代码在设备上跑成什么样"，用这组指令。它们只是**适配层**：真正的设备扫描与抓取在
「ADB 调试台」（`Assets/Editor/AdbDebugger/`，一个可单独安装的包），指令通过反射调它的
`AdbExternalApi`。所以：

- **装了 ADB 调试台** → 五条指令可用，自动变成 MCP 工具 `unity_adb_devices`、
  `unity_adb_logcat_start` 等（`unity_list_commands` 里能看到）。
- **没装** → 这五条**根本不会注册**，`unity_list_commands` 里查不到 `unity_adb_*`，
  其余指令完全不受影响。看到它们不在，就是"用户没装那个包"这一个原因，
  不要反复重试、也不要猜参数——直接告诉用户要装 `Aketsuki_AdbDebugger` 那个包。
  （Unity 控制台的启动日志里会写明缺的是哪个包、装完菜单在哪。）

| 指令 | 用途 | 关键参数 |
| --- | --- | --- |
| `adb.devices` | 现场跑 `adb devices -l`，列序列号 / 状态 / 型号 | `refresh`（默认 true；false 用缓存） |
| `adb.logcat.start` | 开始抓，日志以 `[ADB] ` 前缀进 Unity 控制台 | `serial` / `tag`（默认 `Unity`，空 = 不过滤）/ `level` / `backfill` |
| `adb.logcat.stop` | 停止（缓冲里的日志不会丢） | — |
| `adb.logcat.status` | 在不在跑、连的哪台、各项计数、最近的错误 | — |
| `adb.logcat.read` | 取走缓冲里的日志（**取走即删**） | `max`（默认 200，上限 2000） |

> **`adb.devices` 返回空、用户又说自己在用模拟器时，不是设备坏了。** 模拟器不是 USB 设备，
> 没人 `adb connect` 它就不会出现在列表里。这五条指令**没有 connect 能力**，直接让用户打开
> `Tools / ADB 调试 / ADB 调试台`，在「连接本机模拟器」里填端口（MuMu 7555、MuMu 12 16384、
> 夜神 62001、通用 5555），连上后 `adb.devices` 立刻能看到。
> 不要反复重试 `adb.devices`，也不要建议用户手工敲 `adb connect`——窗口里那个按钮做的正是这件事。

典型流程：

```json
{"commands":[{"id":"adb.devices"}]}
```

多台可用设备时必须显式指定 serial（不指定 adb 会因不唯一直接失败）：

```json
{"commands":[{"id":"adb.logcat.start","params":{"serial":"emulator-5554","tag":"Unity","level":"W"}}]}
```

复现问题之后：

```json
{"commands":[{"id":"adb.logcat.read","params":{"max":200}}]}
```

三条纪律：

1. **`adb.logcat.read` 取走即删**：同一批不会返回第二次。要多留就一次读大一点。
2. **日志同时也进 Unity 控制台**，所以 `console.read contains:"[ADB]"` 也能读到；
   但控制台会滚动、会被其它日志稀释，需要干净的一批就用 `adb.logcat.read`。
   **两条路拿到的文本不一样**：`console.read` 里主内容带 `<b>…</b>`（给人看的加粗），
   `adb.logcat.read` 是纯文本。要程序化解析就用后者，或者先把标签剥掉；`contains` 按正文过滤两边都命中。
3. **`adb.logcat.start` 成功只代表进程起来了**，不等第一行日志。设备没连时 adb 会挂着
   `- waiting for device -`（`adb.logcat.status` 的 `notice` 能看到），此时一条日志都不会来。

参数语义、堆栈合并规则、两条节流与已知边界，全在 `Assets/Editor/AdbDebugger/README.md`。

## 截图：先看见，再判断（`capture.scene` / `capture.game` / `capture.prefab`）

### 什么时候必须用

**只要有"看起来对不对"的问题，就先截图，别靠文本推。**

| 症状 | 文本为什么看不出来 |
| --- | --- |
| 棋子 / 模型摆位歪了 | 坐标数字全对，但父节点缩放、锚点、Canvas Scaler 都不体现在数字上 |
| UI 重叠 / 字被裁 | `RectTransform` 的尺寸是"设计值"，实际渲染还取决于 Canvas 与 Scaler |
| 材质丢引用 / 过曝 / 后处理异常 | 字段值合法，渲染结果不对 |
| Prefab 里某部件被挡住 | 层级顺序正确，视觉上是错的 |

典型用法：

```bash
# 1) 先看一眼当前场景（固定写到 <工程根>/Temp/UnityMcpScreenshots/scene_<时间戳>.png）
send.py capture.scene

# 2) 只看画面、不要工具栏：crop=window 是整窗，frame 是相机视口
send.py capture.scene crop=frame

# 3) Play 中截游戏画面（含 Screen Space-Overlay 的 UI）
send.py capture.game

# 4) 截一个没打开的 Prefab（会切换编辑器当前编辑对象，有副作用）
send.py capture.prefab prefab=Assets/GameRes/.../ShopView.prefab openPrefab=true

# 5) 只框某个节点（frame 默认就是 true，这里点名要框谁）
send.py capture.prefab prefab=Assets/GameRes/.../ShopView.prefab frameTarget=Canvas/Panel/List
```

**`capture.prefab` 默认 `frame: true`（IMPR-024）。** prefab 写操作后 PrefabStage 的相机常被重置，
下一张图就是空白蓝底或"镜头吊到很远"；`select` 又救不回来（它不触发 FrameSelected）。
所以指令内部直接按包围盒设 `pivot` / `size`（UI 还会转正 + 正交），不依赖任何人按 `F`。
想保留自己调好的取景就显式传 `frame: false`；返回的 `data.frame` 会写清框了谁、用的什么投影。
（副作用：相机位置会被这次 framing 改掉。）

MCP 通道下**不需要自己去读那个 PNG**：结果里带 `path` + `mimeType` 的，桥会自动把图片内联成
image content（单张上限 2 MB，超了只回路径）。

### 读返回：`warnings` 先看，`width/height` 别当请求值

- `source: "printwindow"` = 窗口截屏（所见即所得）；`"camera-render"` = 降级路径，**一定少了东西**。
- `width` / `height` 是**实际像素**。截图分辨率由窗口大小决定，想让图更大就把窗口拉大或传 `scale`。
- `cropped` 是相对窗口的物理像素矩形，配合 `dpiScale` 可复算位置。

### 纪律（这几条踩过）

1. **`select` 拍不到选中高亮**。一条指令只跑一帧，指令内改的 `Selection` 来不及画进窗口表面。
   想要"带高亮圈的图"这条路不通，别反复试。
2. **编辑模式的 `capture.game` 一定没有 Overlay UI**。GameView 在编辑模式不渲染，只能相机渲染，
   而 Overlay Canvas 不走相机。**别拿这张图判断 UI 有没有显示**——要看 UI 就进 Play 再截。
   另外：如果场景里的相机全是 `clearFlags = Depth only` 的叠加相机（纯 UI 场景常见），
   相机渲染根本铺不出底色，指令会**明确失败**并列出每个候选的 `clearFlags/depth`——
   这是如实报告，不是坏了，出路同上（进 Play，或者用 `capture.scene` 看场景）。
3. **`crop=frame` 的上沿可能带一条工具栏**（GUI 叠加层剥不掉）。图里出现 `Center` / `Local` / `2D`
   这类按钮时，别把它当场景内容。
4. **窗口最小化 / 非 Windows 会直接失败**，这是设计，不是 bug；别试图"重试一次看看"。
5. **截图不能代替 `scene.inspect`**。截图告诉你"不对"，`scene.hierarchy` / `component.get` 才告诉你
   "哪个字段不对"。先截图定位，再用文本查值，比盲调字段快得多。
6. **`openPrefab:true` 会把编辑器当前编辑对象切走**，而且场景有未保存改动时本指令会拒绝执行
   （避免弹保存框把主线程卡住）。切完记得自己提醒用户回到原场景。
7. **`capture.*` 不接受 `path`**（2026-11-23）：输出固定到 `<工程根>/Temp/UnityMcpScreenshots/<targettype>_<时间戳>.png`。
   千万别把 Prefab 资产路径填到 `path` —— 旧版本会直接把 PNG 覆盖写到那个 `.prefab` 上（真出过事故）。
   现在即使传了也只会被忽略并记一条 warning；`prefab` 参数才是给截图指定目标的那个。

## 运行时指令（Play 模式干预，默认关闭）

`runtime.*` 这一组指令操作的是**正在运行的游戏**：进/出 Play、找运行时节点、点按钮、拖列表、写输入框。
它和 `asset.*` / `scene.*` / `gameobject.*` 这类改资产的编辑指令**分开管**，原因很直接——
点错一个按钮可能写存档、发网络请求、甚至退出游戏，不能跟只读指令共用一个默认放行策略。

### 两道门禁，顺序固定

1. **控制台开关**：Unity 菜单 `工具 / 指令系统 / 指令控制台` →「运行时指令（Play 模式干预）」→
   勾选「启用运行时指令」。**默认关闭**，按工程保存（换工程要各自打开）。
   关着时**这一组全部失败**，包括 `runtime.play` / `runtime.stop`。
2. **Play 状态**（每条指令各自声明，见 `playState` 字段）：
   `runtime.play` 要求**编辑模式**，`runtime.stop` **任意状态**（幂等），其余 `Play 模式`。

先判开关再判 Play：开关没开是配置问题，这时报"不在 Play"会把人带偏。
开关是**实时读**的，同一条请求里"先关开关、再调 runtime.*"也会立刻失败，不会拖到下一帧。

失败时**HTTP 仍是 200**（与 DOC-001 同一类坑），看这几处：

| 信号 | 含义 |
| --- | --- |
| `records[].message` / `failures[]` | 「运行时指令未启用：…」/「只能在 Play 模式执行：…」/「只能从编辑模式执行：…」 |
| `data.runtime` / `data.enabled` / `data.playing` / `data.requiredPhase` | 机器可读的同一事实，不必解析中文 |
| `/v1/status` 的 `runtimeCommands` | `enabled` / `playing` / `commandCount`，一眼看出为什么调不动 |
| `commands`（`/v1/commands`）的 `runtime: true` + `playState` | 该指令属于这一组，且需要哪种 Play 状态，可提前跳过 |

> 常规指令 `editor.play` / `editor.stop` **不受开关影响**，任何时候都能用——
> 它是"关掉开关后怎么把游戏停下来"的逃生口。

### 六条指令

| 指令 | 用途 | 关键参数 |
| --- | --- | --- |
| `runtime.play` | 进入 Play（受开关约束；会触发域重载） | `onDirty`: `abort`（默认）/ `save` |
| `runtime.stop` | 退出 Play（受开关约束；编辑模式下幂等返回成功） | — |
| `runtime.hierarchy` | 运行时层级快照（**含运行时实例、inactive、DontDestroyOnLoad**） | `root` / `scene` / `name` / `depth` / `includeInactive` / `limit` / `includeComponents` |

> **`limit` 在两种模式下量的东西不一样（BUG-010）**：不给 `name` 的树模式，limit 是**序列化节点数**
> 预算（防响应体爆炸）；给了 `name` 的命中模式，limit 是**命中条数**上限，遍历不限量——
> 早先两种模式共用「遍历节点数」预算，`limit=20` 等于「只看前 20 个节点」，
> 命中区在后面就必然查不到，还会被误读成「场景里没有这个节点」。
> 两种模式都在 data 里给 `visited`（实际遍历数）与 `limitAppliesTo`（`nodes` / `matches`）；
> 命中模式的 message 区分「确实没有」与「命中已达上限，可能还有」。
>
> **`components` 默认只含 Transform / RectTransform（IMPR-018）**：UI 工程里一次 `limit=400`
> 的快照能回 730 KB，几乎全是每个节点的组件名数组。要看完整组件清单就传
> `includeComponents: true`；节点上另有 `componentsComplete` 标明这份清单是不是全的，
> 别把「只剩 Transform」读成「这个节点没有别的组件」。`gameobject.find` 不受影响，
> 编辑期的 `scene.hierarchy` / `prefab.tree` 也**默认**带完整清单，只有显式传
> `includeComponents: false` 才裁剪。
>
> **编辑期的树也有 `limit` 和 `compact`（FEAT-022，2026-11-24）**：`scene.hierarchy` /
> `prefab.tree` 的参数是 `target`(或 `prefab`) / `maxDepth` / `limit` / `includeComponents` / `compact`。
> `limit`（默认 0 = 不限）量的是**写出的节点数**，走满即停、置 `truncated`，结论行给
> 「调大 limit 或加 maxDepth」的提示——`maxDepth` 造成的缺口不算 `truncated`，那是你要的深度。
> **`compact: true` 别忽视**：不出 JSON 树，改出缩进文本大纲 `outline`（每行
> `缩进 + name + [组件]`），实测 `prefab.tree` 154 节点 **86.6 KB → 10.6 KB**、
> `scene.hierarchy` 502 节点 **249 KB → 29 KB**，看一眼结构够用；
> 代价是没有 `path` / `selectPath` / `instanceId`，**要回喂给 `component.setField` 之类就得用非 compact**，
> 或者先用 `gameobject.find` 定位。`prefab.tree` 的 compact 会在实例根行尾标 `<Connected> Assets/X.prefab`。
> 结论是 `Prefab 大纲：N 行` 还是 `共 N 个节点`，一眼能看出走的是哪条路。
> 顺带一个实测结论：`includeComponents: false` 只省 **5%**（组件名本来只占 15% 上下，
> 大头是三个全路径串），**压体积要靠 `compact` 或 `limit`，不要指望裁组件**。
| `runtime.click` | EventSystem 注入点击 | `target` 或 `position` / `button` / `clicks` / `direct` |
| `runtime.scroll` | 向 ScrollRect 注入拖拽序列 | `target` / `direction` / `amount` / `mode` / `steps` |
| `runtime.input` | 写 TMP/UGUI 输入框并触发提交回调 | `target` / `text` / `append` / `submit` |

```json
{"commands":[
  {"id":"runtime.play","params":{}},
  {"id":"runtime.hierarchy","params":{"name":"BtnStart","limit":50}},
  {"id":"runtime.click","params":{"target":"[scene:Level1]UIRoot/HUD/Canvas/BtnStart"}},
  {"id":"runtime.scroll","params":{"target":"[scene:Level1]UIRoot/ShopPanel/List","direction":"vertical","amount":0.5}},
  {"id":"runtime.input","params":{"target":"[scene:UIRoot]LoginPanel/InputAccount","text":"tester01","submit":true}},
  {"id":"runtime.stop","params":{}}
]}
```

`runtime.hierarchy` 给的 `qualifiedPath` 可以原样回喂给另外三条的 `target`（跨场景也唯一）。

### 多场景叠加：必须点名场景

叠加加载下「常驻引导 + 关卡 + UI」各会有一份 `UIRoot` / `Canvas` / `BtnStart`。
`runtime.hierarchy` 会按场景分组（每组带 `label` / `selector` / `handle` / `buildIndex` / `active`），
节点带 `qualifiedPath`：

```
[scene:Level1]UIRoot/BtnStart
```

两种等价写法：

| 形式 | 例子 |
| --- | --- |
| 字符串前缀 | `[scene:Level1]UIRoot/BtnStart` |
| 对象字段 | `{"scene":"Level1","path":"UIRoot/BtnStart"}` |

选择器语法（都写在 `[scene:...]` 的括号里）：

| 写法 | 含义 |
| --- | --- |
| `Level1` | 场景名（大小写不敏感，须完整匹配） |
| `Level1#0` / `Level1#1` / `Level1#last` | 同名场景的第 N 个（两个不同资产的场景重名时会这样；同名时**每个**都带序号，含 `#0`） |
| `handle:-5270` | 场景 handle（直接从 `runtime.hierarchy` 抄） |
| `path:Assets/Scenes/Level1.unity` | 资产路径，也接受后缀 / 文件名 |
| `active` | 当前激活场景 |
| `DontDestroyOnLoad` | 常驻对象所在的合成场景（它不在 `SceneManager` 列表里，但可以点名） |

**不给场景时，多命中一律失败**，不给"猜一个"的机会：

```json
{"failures":[{"message":"'UIRoot/BtnStart' 命中 2 个节点，无法确定点哪个……把下面任一条原样作为 target 重试：
  [scene:SceneA]UIRoot/BtnStart（…instanceId=-5346）
  [scene:SceneB]UIRoot/BtnStart（…instanceId=-5544）"}],
 "data":{"candidates":[...],"candidateCount":2}}
```

改 `target` 时就抄 `candidates[].qualifiedPath`。候选顺序是**稳定**的（场景加载序 → 同名兄弟序），
不要拿 `candidates[0]` 当唯一解——那正是要避免的"猜"。

> `runtime.click` 用 `position` 时**没有场景概念**：叠加场景的同屏 UI 会按渲染顺序叠在一起，
> 命中谁取决于谁在上面（返回里的 `warning` 会指出"命中的不在目标分支上"）。
> 要精确定位就用 `target`，别用坐标。

两条容易搞错的语义：

- `runtime.scroll` 的 `amount` 是 **normalizedPosition 的位移量**（`1` = 从头滚到尾，`0.5` = 滚一半），
  正数往后翻、负数往回翻；它不是"像素"也不是"几屏"。
- `runtime.click` 的 `position` 是**屏幕像素**（左下角原点），与 `target` 二选一；
  两个都给时以 `position` 为准，`target` 只用来做遮挡比对。

### 三条硬边界（别硬扛）

1. **没有跨帧等待**。一条指令只占一帧，所以"点一下 → 等动画 → 再点"要客户端自己控节奏：
   用 `send.py seq`（客户端侧 sleep，见上文「顺序执行」），或两次 HTTP 之间自己轮询
   `runtime.hierarchy` 观察状态变化。`runtime.scroll` 也因此**没有松手惯性**。
   注意服务端的 `batch` 指令解决不了这件事——它在一个 tick 内顺序跑完，中途不会让帧推进。
2. **拿不到键盘/摇杆的硬输入**。游戏代码里 `Input.GetKeyDown`、新 Input System 直接读设备的部分，
   EventSystem 注入碰不到——这属于要改项目输入抽象才能解决的事，不是指令能绕过的。
3. **点击有真实副作用**。开开关前的确认、用完关掉，都是纪律问题不是技术问题。

### 排查"点了没反应"

按顺序看 `runtime.click` 的返回：

- `raycast.hitCount = 0` → 坐标上根本没有可交互元素（Canvas 缺 GraphicRaycaster / `raycastTarget=false`）
- `raycast.hits[0]` 不是你的目标 → 被挡住了，返回里 `warning` 会直说命中者和目标不在同一分支
- `dispatch.pointerClick` 为空 → 按到了但没人实现 `IPointerClickHandler`（纯装饰节点）
- `button.listenerCount = 0` → 按钮存在但没绑回调
- 被透明层挡住却确实要点 → `direct: true`，跳过射线直接对目标触发点击

## 敏感操作确认（`editor.play` / `editor.stop` / `scene.open` / `scene.reload`）

这三条**默认不会立刻执行**：它们会改变用户手上的现场（退出 Play = 游戏没了、换场景 = 当前场景没了），
所以要先由人点一次「允许」。控制台勾了「全权委托」才直接放行。

**弹的是编辑器级真模态对话框**（2026-11-03，IMPR-010）：必然抢焦点、必须人点一下才走。
代价是**对话框开着期间编辑器主线程会阻塞** —— 不点就一直等，**没有自动超时**。
所以看到 `pending` 就老实等人在场，别把"没反应"当成失败去重试。
（`consent.fetch` 在窗口开着时会返回 `countdownPaused: true`，`/v1/status` 也会用
`consent.modalOpen` + `pump.note` 说明"主线程停在确认框上，点掉就恢复"。）

**想先知道现在开的是哪个场景**：用 `scene.state`（只读、不问人），返回
`activeScenePath` / `activeSceneName` / `dirtyCount` / 逐场景 `isDirty` / `isLoaded`。
判断"要不要换场景""重载会不会丢东西"先查它，比翻 `scene.hierarchy` 的大输出靠谱。

**例外（IMPR-011）：`scene.open` 打开的就是当前场景时不问人。** 判定条件是三条同时成立
——非叠加（`additive=false`）、目标是当前**唯一**打开的场景、并且没有任何未保存改动。
这时直接返回 `ok` + `「已是当前场景，无需切换：…」`（`data.noop=true`），
既不弹确认窗也不重载场景。**这解决的是"先保险 open 一次"的常见写法**：调用方不知道编辑器现在开着
哪个场景时可以先 `scene.open` 探一下，命中当前场景是零代价的；知道 `scene.state` 的话直接查更省。
反过来，`additive=true`、还有别的叠加场景、或场景有未保存改动（此时"打开自己"其实是保存语义），
都仍然照常弹窗——别指望用这条规则绕过确认。

四条里 `editor.play` 还多一道：**进 Play 前先采样内存水位**（工作集 > 24 GB 或系统可用 < 4 GB
会直接拒绝并说明代价，超 16 GB / 可用 < 8 GB / 已运行 > 8 h 只提示）。被拒时报文明写
"OOM 不是指令失败，是 HTTP 服务消失 + MCP 全断 + 人工重启"，确认要带险就加 `force: true`。
`editor.state` 的 `memory` 块可以随时查水位，不必等 `editor.play` 拒绝才知道。
这道检查**只作用于指令**，编辑器自己的 Play 按钮不受任何影响。

### 两段式调用（必须按这个来）

```jsonc
// ① 直接下发
{ "id": "editor.play" }
```

返回长这样（**指令没有执行**，批次已中止）：

```
#0 editor.play [跳过] 'editor.play' 是敏感操作，已弹出模态确认框，等待人工点「允许」。
                     注意：对话框会一直等、主线程在此期间阻塞（不点不会自动拒绝）。
                     用 consent.fetch id="c1005130120ae" 取结果；……
data: { "pending": true, "consentId": "c1005130120ae", "timeoutSeconds": 30, "remainingSeconds": 30 }
```

```jsonc
// ② 轮询结果（人点完才有结论）
{ "id": "consent.fetch", "params": { "id": "c1005130120ae" } }
// data.state: pending | allowed | rejected | expired | failed
```

### 纪律

1. **别重复下发**。看到 `pending` 就去轮询，不要连发三条 `editor.play` —— 那会弹三个确认窗，
   全等着人点，而且每个都阻塞编辑器主线程。
2. **`consent.fetch` 返回成功 ≠ 指令执行成功**。成功只代表查到了记录，结论看 `data.state`。
   `rejected` / `expired` 都是"没执行"，别当成失败去重试（重试又是一次弹窗）。
3. **批次被中止了**：待确认那一条之后的所有指令都会 `Skipped`（即使 `stopOnError=false`），
   拿到 `allowed` 后要重新下发后续步骤。
4. **别自己去点那个窗**（也点不到）。等 `allowed`，或者提示用户开「全权委托」。
5. 记录只保留最近 20 条，且 pending 项不跨域重载保留——`consent.list` 查不到就是太旧了。

> 用户明确说过"别每次都问我"时，让他自己开：控制台 →「敏感操作确认」→「全权委托」。
> 你不能替他开（那等于自己给自己授权）。

## 端点与语义

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/v1/ping` | 存活检测，返回协议版本与端口 |
| GET | `/v1/status` | 编辑器状态：`compiling` / `updating` / `queue` / `busy` / `last` / `currentCommandId` / `currentElapsedMs` / `lastCompile` / **`pump` + `stale`** |
| GET | `/v1/commands` | 已注册指令列表（含 `usage` 参数说明与 `editorOnly` 标记） |
| POST | `/v1/execute` | 下发指令；body 就是指令文件的 JSON 文本。查询串可带 `requestId` 做幂等重放 |
| POST | `/v1/cancel` | 请求协作式取消：当前批次在**下一条指令前**干净退出 |

请求头必须带 `X-Cmd-Token`（值取自信息文件）。服务端只绑 `127.0.0.1` 并校验 Host 头，
所以本 Skill 不能被用于访问远端机器。

### 判断「编辑器泵是不是死了」：先看 `pump.alive`

`compiling` / `updating` / `busy` 都是**每帧快照**（`EditorPrefs` 与 `EditorApplication.isPlaying`
只能在主线程读），由 `EditorApplication.update` 刷新。**泵一停摆，这些值就冻在旧值上**，
而 HTTP 监听线程照样应答——于是 `status` 看起来"一切正常、不忙、没在编译"，
AI 会拿着过期状态傻等到超时（2026-10-30 实测：`queue` 卡住半小时，`status` 始终报 `busy:false`）。

`/v1/status` 因此多带一组**新鲜度事实**（顶层 `stale` 是同一件事的布尔缩写）：

| 字段 | 含义 |
| --- | --- |
| `pump.alive` | 主线程泵是否还在推进（**唯一该先看的值**） |
| `pump.snapshotAgeMs` | 当前这份快照有多旧（毫秒）；`-1` = 泵从没跑过 |
| `pump.snapshotUpdatedUtc` | 快照最后一次刷新的时刻 |
| `pump.frames` | 泵累计跑了多少帧（两次采样相减即可判断是否推进，不受时钟影响） |
| `pump.executing` | 是否有指令正在同步执行（有则快照冻结是正常忙碌，不判停摆） |
| `pump.note` | 停摆时的一句人话结论 |
| `stale` | 顶层布尔，`pump.alive` 取反，方便脚本一行判出来 |

判据（**顺序固定，别跳步**）：

1. `stale: true` → 这份 `compiling` / `updating` / `busy` **都不可信**，队列里的指令也永远不会被消费。
   此时该看的不是 `queue`，而是**重启该工程的 Unity 编辑器**——停摆原因通常是主线程被阻塞或卡进模态循环，
   客户端这边没有任何自愈手段。
2. `stale: false` 但 `queue` 长时间不降 → 回到"连错了进程"那条排查（见下方纪律），或看 `currentCommandId`
   是否有指令真的在跑（此时 `currentElapsedMs` 会持续增长，是真实进展，不是卡死）。
3. 两者都不是 → 正常。

`send.py status` 会在 `stale` 为真时往 stderr 打一行 `⚠` 提示；`send` / `seq` / `compile` 在下发前
也会先说一句再动手，不至于让你对着一个必然超时的请求干等 `--timeout` 秒。
旧版服务端没有 `pump` 块——那时这条判据不可用，只能靠 `queue` + 进程 CPU 增量（6 秒内 ≈0 秒基本就是死了）。


### 幂等重放（`requestId`）

`POST /v1/execute?requestId=xxx` 会缓存**成功**的报告 5 分钟（LRU 上限 100 条）。
同一 ID 再次提交直接返回缓存结果、**不产生二次副作用**——批处理重试时用它避免"已成功的步骤被重复执行"。
失败/中止的结果不入缓存（重试语义由调用方决定）；不带 `requestId` 时行为与以前完全一致。

### 取消语义（重要限制）

取消是**协作式**的：`/v1/cancel` 只是置一个标记，执行器在**下一条指令之前**看到它才退出。
正在同步执行的**单条**指令（如 `scene.save`、大场景导入）**无法被打断**——.NET 没有安全的线程中止，
这是 Unity 主线程模型的硬约束，不是本系统能解决的。若某条指令真卡死，**只能重启编辑器**。

### 看门狗

单条指令耗时超过阈值（`WatchdogSeconds`，默认 120 秒，0 为关闭）会在 Editor.log 记一条 warning。
这同样是"事后可见"，不能中断已卡住的指令。执行进度可随时 `status` 查看：`currentCommandId` 为当前指令 ID、
`currentElapsedMs` 为实时耗时（空闲时为空串 / 0）。

## 响应该怎么读

HTTP 状态码只表示"请求是否被处理"，**业务结果看 body 里的 `ok`**：

| 状态码 | 含义 | 该怎么办 |
| --- | --- | --- |
| 200 且 `ok:true` | 全部指令成功 | 完事 |
| 200 且 `ok:false` | 有指令失败 | 先读 `summary`（一句话结论）与 `failures`（只含失败项），再按下面的自愈流程走 |
| 400 `bad_json` | body 不是合法指令 JSON | 修 JSON；报错带行列号 |
| 401 `unauthorized` | 令牌缺失或错误 | 重新读 `.http-info`，别手改令牌 |
| 404 `not_found` | 路径写错 | 只应打上表五个路径 |
| 405 | 方法用错 | GET 端点别用 POST |
| 413 | body 超过 4 MB | 拆分指令文件 |
| 503 `compiling` / `updating` | Unity 正在编译或刷新资源 | **等**，见下方纪律 |
| 连接失败 | 服务没启动 | 让用户去菜单开启，不要重试轰炸 |

`records` 里每条含 `index` / `id` / `status` / `message` / `data`（有警告时多一个 `warnings` 数组）。
`status` 取值：`Success` / `Failed` / `Skipped` / `UnknownCommand`。
`UnknownCommand` 说明指令 ID 拼错或未注册，用 `commands` 子命令核对。

> **失败时先读 `summary` 和 `failures`。** `summary` 是一句话结论
> （如 `⚠ 1/2 条指令失败：#1 asset.compile（明细见 failures，逐条见 records）`），
> `failures` 是只含失败项的精简数组（`index` / `id` / `status` / `message`，不含 `data`）。
> 两者都排在 `records` 之前，就是为了让"有东西失败了"这件事不可能被忽略——
> 别跳过它们直接翻 `records`，records 可能有几十条。

> **`ok:true` 也可能带 `warnings`（IMPR-013，2026-11-05）。** 典型是参数名写错：
> `scene.hierarchy` 的参数叫 `target` / `maxDepth`，写成 `root` / `depth`（那是 `runtime.hierarchy` 的叫法）
> 时两个都被静默丢弃，指令按默认语义回了整个场景（实测 2.9 MB），调用方只看到成功的 `[OK]`。
> 现在这种情形会在响应顶层 `warnings[]` 里给一条
> `未知参数：root, depth（本指令可用：target, maxDepth）`，结论行也会变成
> `"1 条指令全部成功；另有 1 条警告（见 warnings）"`。
> **结论行出现"另有 N 条警告"时，先去看 warnings，别当成没问题。**

## 自愈流程（本 Skill 的核心价值）

拿到失败报告后，按这个顺序走，**不要直接把报错丢回给用户**：

1. 读 `summary` 拿到失败条数，再读 `failures` 逐条看 `message`（没有这两个字段的旧服务端，退回翻 `records`）
2. 常见成因与对策：
   - `找不到父节点 'X'` → 把 `parent` 改成 `type:Canvas` 或 `type:节点所在类型`；
     也可能该父节点还没创建，把创建它的指令移到前面
   - `未注册的指令 ID` → `send.py commands` 查正确 ID
   - `场景中找不到 Canvas` → 先下发 `ui_main_root.json` 建出 `MainUIRoot`
   - 切图 `sprite` 加载不到 → 先跑文件里的 `asset.importSprite` 指令，或确认目标路径
3. 改完对应 JSON 文件，重新 `send`
4. 最多重试 2 轮；仍在同一处失败就停下，把报告原文和你的判断交给用户

## 纪律（这些是踩过的坑，别绕）

- **先 `status` 再 `send`**。`compiling` 或 `updating` 为真时主线程泵不推进，
  发过去也是等到超时。要么等，要么先告诉用户。**同时看一眼 `pump.alive`**（见上文）：
  它为 `false` 时那两个 flag 是冻结的旧值，"看起来不忙"不代表能收指令。
- **`queue` 只增不减、或卡在"执行中"时**：先用 `pump.alive` 把"泵死了"和"连错了进程"分开——
  前者 `stale:true`（只能重启编辑器），后者 `identity.role` 不是 `editor`。
  确认泵还活着，再按下面的清单排"连错进程"这条（2026-10-16 实测结论，
  此前写的"失焦导致停摆"是误判，已更正）。
  Unity 的**资源导入工作进程**（`AssetImportWorker0/1`，命令行带 `-batchMode`）也会加载 Editor 程序集、
  执行 `[InitializeOnLoad]`，于是同样会起监听、并写自己的信息文件。
  这类进程没有编辑器主循环，`EditorApplication.update` 不跑，指令就永久卡在它的队列里。
  表现与"失焦"一模一样：`ping` 正常、`compiling/updating` 都是 false、`queue` 却不降。
  **现在的客户端已自动规避**：发指令前会读每个候选端点的 `identity` 块，只连 `interactive=true` 的编辑器、
  且优先 `projectPath` 属于本工作区的，所以正常情况不会连错。若仍卡住，按下面排查：
  1. 先跑 `python scripts/send.py resolve`——它会列出全部候选端点并标出最终选择，
     一眼能看出有没有连到 `role=assetImportWorker` / `batchMode` 的冒牌货。
  2. 信息文件里的 **`pid`** 是不是那个窗口标题带工程名的 Unity 进程；
     `netstat -ano -p TCP | findstr 5783` 看这些端口分别归谁（Unity 本体应占首选端口 57831）。
  3. `Get-CimInstance Win32_Process -Filter "ProcessId=<pid>"` 看命令行：
     带 `-batchMode -name AssetImportWorkerN` 的就是冒牌货。
  4. 代码侧护栏：`CommandHttpServerBoot` 检测到 `-batchMode` 直接返回，不启动服务；
     每个交互式编辑器写两份信息文件（`.http-info.<hash>` 主文件 + `.http-info.<hash>.<pid>` 自述副本），
     客户端据此枚举全部候选；编辑器每秒自检主文件，被别的进程删掉会自动补写。
  5. 应急：用 `--url http://127.0.0.1:<真实端口>/` 直连编辑器本体（令牌通用，因为存在 EditorPrefs 里）；
     确认要发给非编辑器端点就加 `--force`。
- **诊断「泵死了」时不要用抢焦点 / 置顶的方式去"唤醒" Unity。** 实测 `SetForegroundWindow`、`SetWindowPos(HWND_TOPMOST)`
  都唤不醒一个不跑主循环的进程，反而有副作用（TOPMOST 会挡住 Win+Tab，且被超时中断时恢复代码可能跑不到）。
  要诊断就看进程命令行与端口归属，不要用这个当诊断手段。
  **例外（IMPR-030）**：泵活着、只是编辑器在后台不重绘时，`prefab.*` 写批次结束会把编辑器提到前台——
  那是有意为之，不是用来救死进程，且只在「PrefabStage 正开着刚写过的那个 prefab」时触发。
- **编译期间发指令会导致连接被断**。Unity 重编译会重建 AppDomain，
  服务端会把队列里的请求以「正在重新编译」终结。遇到连接中断就重发一次，不要连续重发。
- **`asset.importSprite` 之后立刻引用该 sprite 可能拿到 null**。
  资源导入是异步的，中间夹一条无关指令或稍等再发。
- **一次只发一个指令文件**。文件内部指令按顺序执行，文件之间没有保证；
  有依赖就合并进同一个文件，或用 `run_file` 指令串起来。
- **`execute` 之间按 FIFO 串行执行**，但查询类请求（`status` / `commands` / `cancel`）可以在指令执行期间并发访问
  ——服务端每个请求独立线程，执行统一经队列交给主线程。所以执行中也能查进度、发取消。
  不要靠并发 `execute` 来"加速"，它们只会排队。
- **`file.*` 只能读写工程目录内**。默认允许根是 `ProjectRoot` 与 `WorkspaceRoot`；
  `.git/`、`ProjectSettings/`、`Library/`、`Temp/`、`Assets/Editor/ExternalCommandSystem/` 是黑名单，
  即使在根内也禁止。越界会返回"路径越界 / 路径受限"并列出允许的根。
  确实需要访问工程外目录时，在 `EditorPrefs` 的 `CivilRev.CommandSystem.FileAccessRoots`
  （分号分隔的绝对路径）里显式追加。
- **拿不准就先 `--dry-run`**。它走完整条解析与注册表查找，但不真正执行，
  能在零副作用的前提下验证 JSON 和指令 ID 是否正确。
- 新写的指令文件先用 `--dry-run` 验一遍，再正式发。

## 只有 HTTP 这一条通路

下发指令**只有 HTTP 一条路**。曾经存在过的「把 JSON 存进指令目录、`FileSystemWatcher` 自动执行」
那条通路已经彻底移除（`AutoWatchEnabled` / `HttpDisableFileWatch` 等设置项也一并删了），
**不存在"保存文件即自动执行"**。

指令目录 `.workbuddy/UnityEditCommand/` 现在只是**存放 JSON 的地方**：在这里写好文件后，
必须显式 `send` 才会执行。想批量执行用控制台窗口的「扫描目录」，或逐条 `send`。
写在这里的好处是可人工审查、可版本管理，执行走 HTTP 拿回结构化报告。

## 文件位置

| 内容 | 路径 |
| --- | --- |
| 服务信息（端口 + 令牌） | `<工作空间>/.workbuddy/UnityEditCommand/.http-info.<projectHash>` |
| 指令清单（离线副本） | `<工作空间>/.workbuddy/UnityEditCommand/commands.<projectHash>.json` |
| 指令文件 | `<工作空间>/.workbuddy/UnityEditCommand/*.json` |
| 本 Skill | `<工作空间>/.workbuddy/skills/unity-cmd/` |
| 服务端源码 | `Packages/com.aketsuki.unity-mcp/Editor/CommandHttpServer.cs` |
| 协议层源码 | `Packages/com.aketsuki.unity-mcp/Editor/Core/HttpProtocol.cs` |
| 路径策略源码 | `Packages/com.aketsuki.unity-mcp/Editor/Core/CommandPathUtil.cs` |
