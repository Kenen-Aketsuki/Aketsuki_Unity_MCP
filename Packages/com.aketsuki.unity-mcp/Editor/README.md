# 指令系统（CommandSystem）

一个"用 JSON 文件驱动 Unity 执行操作"的**编辑器专用**扩展。
核心目标：**新增一种操作 = 新增一个类**，不需要改动任何已有代码。

> **⚠️ 判成败只看一件事：`ok` 字段（DOC-001）。**
> **HTTP 200 ≠ 指令成功**：业务逻辑失败时服务端**照样返回 200**，失败信息在 body 的 `ok` 与
> `records[].status`（`Success`/`Failed`/`Skipped`/`UnknownCommand`）里。
> 判据顺序：**先看 `body.ok`，再读 `summary`（一句话结论，失败时 `⚠` 开头）和 `failures`
> （只含失败项，排在 `records` 前）**，最后才翻 `records`；HTTP 状态码只用来识别网络与协议层错误。
> 典型坑：Play 模式下 `asset.compile` 被拒，返回 `200 + ok:false`，只盯状态码会误判成"编译过了"。
> 这种"请求被拒、根本没编译"的情况，可查 `/v1/status` 的 `lastCompile.requestedUtc` 与
> `lastCompile.rejectedReason`——`requestedUtc` 比 `finishedUtc` 新就是没编译成。
> 状态码本身**不会**用于表达业务失败（不做 409），需要"看状态码即失败"的客户端请在本地把 `ok:false` 转成异常。

- Unity 版本：2021.3（仅依赖 `System.IO` / `UnityEngine` / `UnityEditor`，无第三方库）
- 命名空间：`Aketsuki.UnityMcp`（编辑器扩展为 `Aketsuki.UnityMcp.Editor`）
- **整套代码位于 `Editor/` 目录下，不会打进游戏包**（见 [1.1 打包隔离](#11-打包隔离编辑器专用)）

> **本仓库形态（2026-10-23 从游戏工程剥离）**：仓库里只有这套指令系统 + MCP 桥，
> **不含任何工程运行期代码**，`Project/` 为空占位。下文举例出现的 `GameProject` / `Demo` /
> `UIManager` / `Assets/GameAssets/...` 都是剥离前的历史背景，在本仓库中不存在；
> 指令目录、信息文件位置一律按本文 §2.1 / §3 的路径规则在运行时推导，与本仓库无关。

---

## 1. 整体结构

```
Assets/Script/ExternalCommandSystem/
├── README.md
└── Editor/                     # ← 关键：Unity 的 Editor 特殊目录，整体不参与打包
    ├── Json/                   # 自研轻量 JSON（JsonUtility 无法表达任意结构参数包）
    │   ├── JsonValue.cs        值模型（对象/数组/字符串/数值/布尔/null）
    │   ├── JsonParser.cs       递归下降解析（支持注释、尾随逗号）
    │   ├── JsonWriter.cs       序列化
    │   └── JsonMapper.cs       JSON <-> C# 对象反射映射（含 Vector2/3/4、Color）
    ├── Core/
    │   ├── EditorOnlyGuard.cs  【打包保险】万一被挪出 Editor 目录，打玩家包时直接编译报错
    │   ├── CommandAttribute.cs 指令 ID 标记
    │   ├── ICommand.cs         指令接口
    │   ├── CommandArgs.cs      参数包（强类型读取 / 必填校验）
    │   ├── CommandContext.cs   上下文（参数、变量表、层级、DryRun）
    │   ├── CommandResult.cs    执行结果
    │   ├── CommandRegistry.cs  【注册表】ID -> 指令类
    │   ├── CommandReader.cs    【模块一】读取 .json 指令文件
    │   ├── CommandRunner.cs    【模块二】解析并执行指令
    │   ├── RuntimeCommandGate.cs  运行时指令门禁（开关 + Play 状态，失败即拒）
    │   ├── ConsentGate.cs      敏感操作门禁（未开全权委托则挂起等人工确认）
    │   ├── CommandPathUtil.cs  路径解析（绝对 / 工作空间 / 项目根 / Assets 相对）
    │   ├── SceneQuery.cs       场景节点查找（名字 / 层级路径 / 组件类型，含 inactive 与多场景）
    │   ├── HttpProtocol.cs     【HTTP 协议层】路由 / 令牌校验 / 响应构造（纯托管，可离线测试）
    │   └── CommandLog.cs       日志出口（可重定向）
    ├── Commands/               # 内置指令（全部）
    │   ├── LogCommand.cs        log
    │   ├── BatchCommand.cs      batch（嵌套执行）
    │   ├── RunFileCommand.cs    file.run（含循环引用检测）
    │   ├── FileIoCommands.cs    file.write / file.read
    │   ├── VariableCommands.cs  var.set / var.get / var.dump
    │   ├── GameObjectCommands.cs  gameobject.create / gameobject.destroy / gameobject.instantiate
    │   ├── SceneQueryCommands.cs  gameobject.find / scene.hierarchy（场景查询）
    │   ├── ComponentCommands.cs   component.setField（含节点引用解析）
    │   ├── ListCommandsCommand.cs commands.list
    │   ├── EditorCommands.cs    asset.refresh / asset.save / scene.save / asset.compile
    │   ├── SceneCommands.cs     scene.open（敏感操作，需人工确认）/ scene.reload（敏感操作，从磁盘重载）/ scene.state（当前场景只读快照）/ scene.list
    │   ├── ConsentWindow.cs     敏感操作确认：ConsentModalPrompt 真模态框（EditorUtility.DisplayDialog）+ 批处理用的非模态兜底窗
    │   ├── ConsentCommands.cs   consent.list / consent.fetch（查确认结果）
    │   ├── AssetImportCommand.cs  asset.importSprite（项目外图片导入为 Sprite，支持九宫格）
    │   ├── DiagnosticsCommands.cs  asset.compileReport / console.read（编译反馈闭环）
    │   ├── PrefabCommands.cs     ui.savePrefab（场景节点保存为 Prefab）
    │   ├── PrefabEditCommands.cs  prefab.addNode / duplicateNode / instantiatePrefab / replaceWithInstanceOf / renameNode / setActive / tree / removeNode / component.add（Prefab 资产编辑）
    │   ├── PrefabEditSession.cs  批次内的 Prefab 编辑会话（同 prefab 只 Load 一次、逐条提交、失败丢弃）
    │   ├── LayoutDriveProbe.cs   布局驱动字段写入提示（m_SizeDelta / m_AnchoredPosition 会被布局重建打回）
    │   ├── EditorStateCommands.cs  editor.play / editor.stop / editor.state（Play 模式受控进出与状态查询）
    │   ├── ComponentGetCommands.cs  component.get / scene.inspect（字段读取，SerializedObject 全量快照）
│   ├── CleanupCommand.cs        command.cleanup（清理指令目录下已执行/归档的文件）
    │   ├── AddressablesCommands.cs  addressables.addEntry / removeEntry + AddressablesBridge 反射桥（未装包的工程报错不炸编译）
    │   ├── UiCommands.cs        ui.canvas / ui.uiRoot / ui.node / ui.image / ui.text / ui.button
    │   ├── TmpTextCommand.cs    ui.tmpText（TextMeshPro 文本）
    │   ├── UiAssetUtil.cs       按 Assets 路径加载 Sprite / Font / TMP 字体
    │   └── UiNodeFactory.cs     UI 节点构建工具（布局、配色、字体、撤销收尾）
    ├── CommandAutoRunner.cs     编辑器入口：指令注册（TypeCache）+ 手动执行（控制台 / 菜单）
    ├── CommandHttpServer.cs     HTTP 指令服务：监听 / 跨线程队列 / 主线程泵（含生命周期挂钩）
    ├── CommandSystemSettings.cs 设置（EditorPrefs 持久化）
    └── CommandToolsWindow.cs    控制台窗口
```

### 1.1 打包隔离（编辑器专用）

本工具依赖 `UnityEditor`（`Undo` / `AssetDatabase` / `EditorApplication` / 场景操作），
且设计目标就是"给编辑器用"，因此做了三层隔离：

| 层 | 机制 | 作用 |
| --- | --- | --- |
| 一 | 所有源码都在 `ExternalCommandSystem/Editor/**` 下 | Unity 把 Editor 目录编译进 `Assembly-CSharp-Editor`，**永不参与打包**（这是主要保证） |
| 二 | `Core/EditorOnlyGuard.cs` 里的 `#if !UNITY_EDITOR #error` | 万一有人把源码挪出 Editor 目录，打玩家包时会**直接编译报错**，而不是静默进包 |
| 三 | `CommandRegistry` 里的 `#if !UNITY_EDITOR` 分支 | 极端情况下仍会跳过依赖 UnityEditor 的指令注册 |

> 原 `Core/CommandRuntimeBootstrap.cs`（`[RuntimeInitializeOnLoadMethod]` + `StreamingAssets/commands/startup.json`
> 的运行期启动钩子）**已删除**——它是唯一有意在包内运行的部分，与"编辑器专用"冲突。
> 需要编辑器启动时自动执行，请用控制台窗口的 **扫描目录** 或设置里的"脚本重载后执行"。

新增文件时请务必放进 `Editor/` 目录下；如果为了复用把某段代码搬到 Assets 其它位置，
它就会被打进包里，届时需要自行剥离 UnityEditor 依赖。

两个模块的分工是严格的：

| 模块 | 职责 | 不做什么 |
| --- | --- | --- |
| 指令读取 `CommandReader` | 路径解析、`File.ReadAllText`、JSON -> `CommandScript` | 不知道任何指令怎么执行 |
| 指令执行 `CommandRunner` | 查注册表、建实例、传参、捕获异常、统计报告 | 不知道任何具体业务 |

---

## 2. 快速开始

1. 打开菜单 **Tools / 指令系统 / 控制台**。
2. 在"文件路径"里填入 `ui_modal.json`（相对路径会自动定位到默认指令目录），点 **执行**（可先点"空跑"预览）——会在当前场景里生成一个经典模态框。也可以点窗口里的 **打开指令目录** 按钮直接跳到目录。
3. 或者：由外部客户端（例如 AI 助手用的 Skill）通过 **HTTP 指令服务** 直接 POST 指令；文件监听已被移除，不再有"保存即执行"。

命令行 / 代码内调用：

```csharp
using Aketsuki.UnityMcp;

// 读取并执行一个文件（相对默认指令目录、相对项目根、绝对路径都可以）
var report = new CommandRunner().RunFile("ui_modal.json");
Debug.Log(report.ToSummary());

// 直接执行单条指令
new CommandRunner().RunSingle("log", JsonValue.Parse("{\"message\":\"hello\"}"));
```

---

## 2.1 HTTP 指令服务（文件监听的替代通路）

除了"改文件触发"，还可以把编辑器变成一个**只监听本机的 HTTP 端点**，由外部程序直接 POST 指令、
同步拿回结构化执行报告。这是给 AI / 脚本客户端用的高速通路。

### 怎么开

控制台窗口（**Tools / 指令系统 / 控制台**）的「HTTP 指令服务」区有 **启用 HTTP 监听** 开关（持久化，按工程记忆）：
打开即尝试拉起监听并写回本工程设置，关闭即停止并清掉启用标记。开关下方另有一个 **启动/停止** 按钮，
用于在不改变长期开关的情况下对当前实时监听做即时启停。也可以用菜单 **Tools / 指令系统 / HTTP 指令服务** 切换。

编辑器启动与每次域重载后，会**按本工程的「启用」设置自动恢复**（`CommandHttpServerBoot` 的静态构造调用
`RestoreFromSettings`，仅当 `HttpServerEnabled` 为 true 时才拉起），正常情况下无需人工点击；
想彻底关掉就用上面的开关（关掉后即使重载也不会自启）。
启动时会自动生成访问令牌，并写进
`<工作空间>/.workbuddy/UnityEditCommand/.http-info`——**客户端从那里读端口和令牌，不要硬编码**，
端口被占用时服务端会自动向后避让。

同一个目录里还会落一份**指令清单** `commands.<projectHash>.json`（与 `/v1/commands` 同一段代码生成，
`count` / `generatedUtc` / `protocolVersion` / `identity` / `commands` 五块），供客户端**不联网**列出
可用指令；服务停止时与 `.http-info` 一起删掉。写它的时机是"每次写 `.http-info`"，因此跟编辑器状态自愈。

> **启动顺序陷阱（2026-11-04 实测，已修）**：`CommandHttpServerBoot` 与 `CommandAutoRunner`
> 都是 `[InitializeOnLoad]`，Unity 不保证谁先跑。服务先起来时注册表还是空的，
> 旧代码"空就不写"于是清单**永远不出现**（客户端只能退回联网）。现在改成空则排队一次
> `delayCall` 重试（那时注册已完成），最多 3 次；连续失败才记一条告警。
> 排障：清单不存在但服务在跑 → 先看 Console 有没有「指令集仍为空」。

> 旧的「文件状态监听」（FileSystemWatcher + 去抖 + 去重）已被移除，下发指令改走 HTTP 通路，
> 不再有"保存即自动执行"；需要批量执行目录里的文件时，用控制台窗口的 **扫描目录**。

### 端点

| 方法 | 路径 | 用途 |
| --- | --- | --- |
| GET | `/v1/ping` | 存活检测，返回协议版本（当前 **2**）与端口 |
| GET | `/v1/status` | `compiling` / `updating` / `queue` / `busy` / `last` / `pump` / `stale` |
| GET | `/v1/commands` | 已注册指令列表（含 `editorOnly`） |
| POST | `/v1/execute` | 下发指令；body 就是指令文件的 JSON 文本 |

> 协议版本 2026-11-03 从 1 提到 **2**：只是 `status` 多了 `pump` 块与顶层 `stale`，
> 属**纯附加**改动（新客户端读旧服务端按"字段缺失"降级，旧客户端忽略新字段），
> 提版本号是为了让"响应结构确实变了"在握手时可见。

请求头必须带 `X-Cmd-Token`。`/v1/execute` 支持 `?dryRun=1` 只校验不执行。

HTTP 状态码只表示"请求是否被处理"，**业务结果看 body 里的 `ok`**：

| 状态码 | 含义 |
| --- | --- |
| 200 + `ok:true` | 全部指令成功 |
| 200 + `ok:false` | 有指令失败，先看 `summary` 与 `failures`（都排在 `records` 之前） |

响应体形状（失败时）：

```json
{"ok": false,
 "summary": "⚠ 1/2 条指令失败：#1 asset.compile（明细见 failures，逐条见 records）",
 "dryRun": false, "source": "<memory>",
 "total": 2, "succeeded": 1, "failed": 1, "skipped": 0, "elapsedMs": 12.3,
 "failures": [{"index": 1, "id": "asset.compile", "status": "Failed",
               "message": "编辑器正处于预览状态，不允许编译与刷新"}],
 "records": [ ... ]}
```

`summary` / `failures` 是 DOC-001 后续加的：`ok` 是布尔值，混在几十行 JSON 里容易被调用方（尤其 LLM）
忽略，所以额外给一句话结论和只含失败项的精简数组，且都排在 `records` 前——按顺序读就先看到失败。
`batch` 的 `data` 也是同样的结构化报告（不再是类型名字符串）。

| 400 `bad_json` | body 不是合法指令 JSON（报错带行列号） |
| 401 `unauthorized` | 令牌缺失或错误 |
| 404 / 405 / 413 | 路径错 / 方法错 / body 超 4 MB |
| 503 `compiling` / `updating` | Unity 正在编译或刷新，**等**，别重试轰炸 |

### 为什么这样设计

| 关注点 | 做法 |
| --- | --- |
| 主线程约束 | HTTP 回调只做解析与鉴权；执行请求入 `ConcurrentQueue`，由 `EditorApplication.update` 泵在主线程取出，后台线程用 `TaskCompletionSource` 阻塞等待结果 |
| 域重载 | `beforeAssemblyReload` 先把队列里所有等待方以"正在重新编译"终结，避免后台线程永久挂起；新域按设置自动恢复监听 |
| 端口占用 | 从首选端口起逐次 +1，最多试 10 个；信息文件同时写入 `portRangeStart` / `portRangeCount`，客户端据此扫描候选，无需硬编码 |
| 多进程 / 连错端点 | 同一工程可能同时跑编辑器与 `AssetImportWorker` 等 batchmode 进程，后者也加载 Editor 程序集、会起监听但**不跑主循环**，指令会石沉大海。服务端在 `/v1/status` 自报 `identity` 块（pid / role / interactive / projectName），并写 `.http-info.<pid>` 自述副本；客户端据此只连 `interactive=true` 的编辑器，其余避开。batchmode 进程自身检测到 `-batchMode` 直接不启动服务 |
| 安全 | 只绑 `127.0.0.1` + Host 头校验（挡 DNS rebinding）+ 强制令牌 + 默认关闭 |

协议层（`Core/HttpProtocol.cs`）是**纯托管**的，不依赖 `System.Net` 与 Unity API，
因此路由、令牌校验、报告序列化全部能在离线测试工程里验证；真正起监听和管线程的
`CommandHttpServer.cs` 则只做"转换 + 生命周期"。

### 客户端

配套 Skill 在 `<工作空间>/.workbuddy/skills/unity-cmd/`：

```bash
python scripts/send.py status                  # 探活 + 编辑器状态
python scripts/send.py commands                # 列出可用指令
python scripts/send.py send ui_round_menu.json # 下发并等执行报告
python scripts/send.py send ui_round_menu.json --dry-run   # 只校验
python scripts/send.py status --target <工程名|路径>        # 跨工程：连另一个工程的编辑器
```

`--target` 是「我不在这个工程目录里，但我要连它」的唯一正解。`.http-info` 按工作区分散，
不带 `--target` 时脚本只看自己所在工作区——报「Unity 编辑器可能没开着」是假阴性。
它走 Unity 侧写的全局索引（`GlobalTargetRegistry`），三种写法等价：工程名 / 工程根路径 /
`.http-info` 文件路径；名字有歧义时报错列候选，指定后进入严格选址（只认 `projectPath`
完全一致的编辑器，绝不降级到隔壁工程）。

---

## 3. 指令文件格式

三种写法都支持：

```jsonc
// A. 顶层数组（最简洁）
[
  { "id": "log", "message": "第一条" },
  { "id": "log", "message": "第二条", "level": "warn" }
]

// B. 完整对象（推荐：可带 name / once / version）
{
  "version": 1,
  "name": "示例",
  "once": false,
  "commands": [
    { "id": "log", "message": "hello" }
  ]
}

// C. 单条指令
{ "id": "log", "message": "hello" }
```

### 一条指令的字段

| 字段 | 说明 |
| --- | --- |
| `id` | **必填**，指令唯一字符串 ID（大小写不敏感）；别名 `command` / `type` |
| `params` | 参数对象；别名 `args` / `parameters`。**也可以省略**：此时除保留字段外的所有同级字段都作为参数 |
| `enabled` | 默认 true，false 时跳过 |
| `comment` / `note` | 备注，不参与执行 |

保留字段：`id` `command` `type` `enabled` `disabled` `comment` `note` `description` `params` `args` `parameters`。
（注意 `name` **不是**保留字段，会作为参数传给指令，例如 `var.set` 就要用 `name`。）

也就是说下面两种写法等价：

```json
{ "id": "log", "params": { "message": "hi" } }
{ "id": "log", "message": "hi" }
```

JSON 里可以写 `//` 与 `/* */` 注释，也允许结尾多一个逗号。

### 路径规则（`CommandPathUtil`）

| 写法 | 解析结果 |
| --- | --- |
| `D:/proj/a.json` | 原样使用 |
| `@ws/a.json` | 工作空间根（项目根的上一级，即 `.workbuddy` 所在层） |
| `~/Commands/a.json` | 项目根目录（Assets 的上一级） |
| `Assets/Cfgs/a.json` | 项目根/Assets/Cfgs/a.json |
| `Cfgs/a.json` | 依次尝试 **引用它的指令文件所在目录 → 默认指令目录 → Assets 目录**，取第一个命中的 |

**默认指令目录 = `<工作空间根>/.workbuddy/UnityEditCommand`**（如 `<工程>/.workbuddy/UnityEditCommand`，
位于 Unity 项目之外，既不参与资源导入、也不会生成 .meta，且与编辑器工作空间放在一起管理）。

判定规则：项目根的上一级若存在 `.workbuddy` 子目录，则它为工作空间根；否则退化为项目根，
此时默认目录回落到 `<项目根>/Commands`，老工程不受影响。

由 `file.run` / `file.write` / `file.read` 触发的相对路径，会优先相对**引用它的那个 .json 所在目录**解析，
因此同一目录下的指令文件可以直接用文件名互相引用。

---

## 4. 扩展一个新指令

只需两步：写一个类，加一个特性。注册表会在程序集加载时自动发现它。

```csharp
using Aketsuki.UnityMcp;

[Command("piece.spawn", Description = "在指定格子生成棋子", Usage = "id: string, x:int, y:int")]
public sealed class SpawnPieceCommand : ICommand
{
    public CommandResult Execute(CommandContext context)
    {
        // 必填参数：缺失会自动抛出 CommandArgumentException，运行器捕获为失败
        var id = context.Args.RequireString("id");

        // 选填参数：缺失返回默认值
        var x = context.Args.GetInt("x", 0);
        var y = context.Args.GetInt("y", 0);
        var position = context.Args.GetVector3("position", UnityEngine.Vector3.zero);

        // 复杂参数：直接映射成对象（嵌套、List、Dictionary、Vector3 都支持）
        var options = context.Args.GetObject("options", new SpawnOptions());

        // 跨指令传递数据
        context.SetVariable("lastSpawn", id);

        // ... 真实业务逻辑 ...

        return CommandResult.Ok($"生成 {id} @ ({x},{y})");
    }
}
```

对应 JSON：

```json
{ "id": "piece.spawn", "params": { "id": "warrior", "x": 3, "y": 5, "options": { "level": 2 } } }
```

约定：

- 指令类必须实现 `ICommand`，且是**非抽象、非泛型**的类；
- ID 全局唯一，重复注册时保留先注册者并输出警告；
- 指令类应无状态：参数从 `context.Args` 读，跨指令数据放 `context.Variables`；
- 依赖 `UnityEditor` 的指令建议加 `EditorOnly = true`（用于控制台分组展示；整套系统已是编辑器专用，不再承担剔除职责）：

```csharp
[Command("asset.refresh", EditorOnly = true)]
```

不想被自动扫描时，也可以手动注册实例（便于依赖注入）：

```csharp
CommandRegistry.Default.RegisterInstance("my.cmd", new MyCommand(dependency));
```

---

## 5. 内置指令

| ID | 说明 | 主要参数 |
| --- | --- | --- |
| `log` | 打印日志，支持 `{变量名}` 替换 | `message`(必填), `level`, `variable` |
| `commands.list` | 列出已注册指令 | `filter` |
| `batch` | 顺序执行内联子指令 | `commands`(必填), `stopOnError` |
| `file.run` | 执行另一个指令文件 | `path`(必填) |
| `file.write` | 写文本文件 | `path`(必填), `content`, `append` |
| `file.read` | 读文本文件 | `path`(必填), `variable`, `log` |
| `gameobject.create` | 创建 GameObject | `name`, `position`, `primitive`, `parent`, `tag` |
| `gameobject.destroy` | 删除 GameObject | `target`(必填) |
| `gameobject.setActive` | 设置节点激活状态（"老模块留着不删只隐藏"的常态需求）；`includeChildren` 可连同下一级子节点。带 `prefab` 参数时转投 Prefab 资产（与 `component.setField` 同口径）——**没这个参数时它会去找场景**，prefab 编辑模式下极易误改场景实例（IMPR-017），现在命中场景实例会给 warning | `target`(必填), `active`(默认 true), `includeChildren`(默认 false), `prefab`(可选) |
| `gameobject.rename` | 重命名节点 | `target`(必填), `name`(必填) |
| `gameobject.setProperty` | 设置 **GameObject 自身**属性（`layer` / `tag` / `isStatic`）——这些不在任何组件上，`component.setField` 够不着。`layer` 可传数字 0-31 或层名（`"UI"`），`includeChildren` 可连同整棵子树一起刷；返回受影响节点数 | `target`(必填), `layer`, `tag`, `isStatic`, `includeChildren`(默认 false) |
| `gameobject.setParent` | 改变节点父级（RectTransform 用 `worldPositionStays` 语义） | `target`(必填), `parent`(必填), `keepWorldPosition`(默认 true) |
| `gameobject.duplicate` | 在场景内复制节点（含子树，引用默认指向原节点，不做重映射，与 `prefab.duplicateNode` 口径一致） | `target`(必填), `name`(默认 `原名_Copy`), `parent`(默认同级), `includeChildren`(默认 true), `keepWorldPosition`(默认 true) |
| `gameobject.instantiate` | 实例化 Prefab 到场景（保留 Prefab 连接） | `asset`(必填), `parent`, `name`, 布局参数, `select` |
| `gameobject.find` | 按名称/类型/路径查找节点，返回完整路径与组件清单（绑字段前先用它确认目标）；每个节点带 `layer`/`layerName`/`tag`/`isStatic` | `query`(必填), `all`, `maxCount` |
| `scene.hierarchy` | 列出某节点子树（含组件类型、激活状态、`layer`/`layerName`/`tag`/`isStatic`）；不给 `target` 列出所有场景根。`compact:true` 改出缩进文本大纲（`outline`，实测 502 节点：249 KB → 29 KB）；`limit` 是**写出节点数**预算，走满置 `truncated` 并给调参提示；`includeComponents:false` 时组件只留 Transform/RectTransform（与 `runtime.hierarchy` 同口径，实测只省 5%，大头是 path），默认 true 保持旧行为 | `target`, `maxDepth`, `limit`(默认 0 不限), `includeComponents`(默认 true), `compact`(默认 false) |
| `component.setField` | 给任意组件的字段/属性赋值（含 `[SerializeField]` 私有字段）；解析失败**绝不静默置零**。`field` 支持 **`m_` 前缀自动兼容**（写 `m_Enabled` 或 `enabled` 等价）与 **`A.B.C` 嵌套路径**（如 `m_Colors.m_PressedColor`）。`value` 支持：节点/类型选择器/ `asset:` 引用、数字/布尔/字符串/枚举/向量（`[x,y,z]` 或 `{"x":1,"y":1}`）、颜色（`#RRGGBB` / `[r,g,b,a]`）；**数组 / `List<T>` 字段传 JSON 数组**（逐元素按同一套规则转换，
元素可以是枚举、向量、颜色、结构体，也可以是节点/资源引用；见 IMPR-007）；**结构体整体赋值**（`Color`/`Vector*`/`Rect`/ `ColorBlock`/`SpriteState`/`Navigation`/`AnimationTriggers` 等，传对象按子字段名逐个灌，失败信息会列出可写子字段）。**反射写不进的只读属性**（典型：`ParticleSystem` 的 `main`/`shape`/`emission` 等模块）会自动退到 **SerializedObject 写入通道**，可直接写 `main.startSize.scalar`、`shape.radius` 这类"模块名 + 属性路径"（`component.get` 读回来的 `InitialModule.startSize.scalar` 这类原生序列化路径同样可用）。 | `target`(必填；Prefab 模式下空串=Prefab 根), `component`(必填), `field`(必填), `value`, `prefab` |
| `component.get` | 读取组件字段当前值（与 setField 对称）；`field` 省略返回全部可序列化字段；`field` 支持**点号嵌套路径**（`m_Colors.normalColor`，也自动补 `m_` 前缀，写 `colors.normalColor` 同样命中）与旧口径的尾段名；引用返回 `{path,name,type}`；**Play 模式运行时值也读得到** | `target`(必填), `component`(必填), `field`, `prefab` |
| `component.setFields` | 一次写入同组件多个字段（原子：先全部解析/校验，**任一失败整体不生效**，不会留半成品）；`data` 是 `{"old": {...}, "new": {...}}`，两侧都按 `component.get` 的口径给结构化值（Color / Vector / 数组 / 枚举可直接比对），**写入前后都在同一个返回里**，不必再发一条 `component.get`。字段语法与 `component.setField` 完全一致（支持 `m_` 前缀、`A.B.C` 嵌套、结构体整体赋值、只读模块属性的序列化兜底） | `target`(必填；Prefab 模式下空串=Prefab 根), `component`(必填), `fields`(必填, 对象: 字段名→值), `prefab` |
| `scene.inspect` | 目标节点全组件快照（每个组件的全部可序列化字段），UI/运行时盲调的解药 | `target`(必填) |
| `component.add` | 给节点挂组件（场景或 Prefab 资产，类型名反射解析，已存在时幂等跳过）。**Prefab 模式下 `target` 可写空串表示根节点**。注意：Prefab 模式的目标解析已统一到 `setField`/`remove` 那套（同名节点**报歧义**而不是静默取第一个），旧 JSON 里靠重名蒙混的写法会失败 | `target`(必填；Prefab 模式下空串=Prefab 根), `component`(必填), `prefab`, `require`(默认 false) |
| `component.remove` | 从节点移除组件（场景走 `Undo.DestroyObjectImmediate`；Prefab 走 `LoadPrefabContents` 生命周期）。类型名按反射解析，缺失报错。**Prefab 模式下 `target` 可写空串表示根节点** | `target`(必填；Prefab 模式下空串=Prefab 根), `component`(必填), `prefab` |
| `prefab.addNode` | 往 Prefab 资产里添加节点（可选复制源节点组件、按类型名追加组件）。`copyFrom` 支持**跨 Prefab**：写 `Assets/.../Other.prefab/节点/路径`（省略节点路径取该 Prefab 根）；跨 Prefab 只搬组件数据，对象引用需另行重指（结果里带 `warning`） | `prefab`(必填), `name`(必填), `parent`(默认根), `copyFrom`, `components`, `active` |
| `prefab.duplicateNode` | 在 Prefab 资产内复制节点（**默认含子树与组件**，引用不重映射）。返回 `childCount` / `subtreeCount` / `subtreePaths` 便于核对层级；`includeChildren:false` 只要节点自身 | `prefab`(必填), `target`(必填), `name`, `parent`, `active`, `includeChildren`(默认 true) |
| `prefab.instantiatePrefab` | 在 Prefab 资产内嵌一个**真正的嵌套 Prefab 实例**（`PrefabUtility.InstantiatePrefab`，结果 `instanceStatus=Connected`，源资产改了它跟着变）。`prefab.duplicateNode` 复制嵌套实例得到的是**展开的普通节点树**（断链），要保连接就用这条 | `prefab`(必填), `asset`(必填), `parent`(默认根), `name`, `index` |
| `prefab.replaceWithInstanceOf` | 把已有的**展开节点**（断链平铺树）一步替换成 Prefab 实例：原地实例化 → 复用旧节点布局 → 删旧节点，省掉「建新的 + 手工搬布局 + 删旧的」三步。`layout` 默认 `rect`（RectTransform 时搬 anchors/pivot/sizeDelta/anchoredPosition，另外 localPosition/Rotation/Scale 一律搬），`transform` 只搬 TRS，`none` 不动。`keepChildren:true` 把旧子节点搬到新实例下；旧节点已是 `Connected` 实例时默认拒绝（会丢 override），`force:true` 放行。不支持替换根节点 | `prefab`(必填), `target`(必填), `asset`(必填), `name`(默认沿用旧名), `layout`(默认 rect), `keepChildren`(默认 false), `force`(默认 false) |
| `prefab.renameNode` | 给 Prefab 资产内的节点改名（`gameobject.rename` 只认当前场景，prefab 域要用这条）。返回 `oldName`/`oldPath`，并提示按名字 `Find` 的代码会失效 | `prefab`(必填), `target`(必填), `name`(必填) |
| `prefab.setActive` | 开关 Prefab 资产内节点的激活态（`prefab` 域的 `gameobject.setActive`，IMPR-017）。`includeChildren` 与场景版同口径（只切一级子节点），结果回显 `changedCount` | `prefab`(必填), `target`(必填), `active`(默认 true), `includeChildren`(默认 false) |
| `prefab.tree` | 列出 Prefab 资产的节点树（路径/组件/激活态，只读）。嵌套实例节点带 `isPrefabInstance`/`isPrefabInstanceRoot`/`instanceStatus`/`sourceAsset`，顶层另有 `instanceCount`（**只数实例根**）。与 `scene.hierarchy` 同款 `limit`/`includeComponents`/`compact`；compact 大纲的实例根行尾标 `<Connected> Assets/X.prefab` | `prefab`(必填), `maxDepth`, `limit`(默认 0 不限), `includeComponents`(默认 true), `compact`(默认 false) |
| `prefab.setParent` | 把 Prefab 资产内**已有**节点挂到另一个父节点下（`prefab` 域的 `gameobject.setParent`）。`gameobject.setParent` 只在当前已加载场景里找节点，Prefab Stage 的预览场景不在 `loadedScenes` 里，所以 prefab 资产内挪节点必须用这条。与「duplicateNode + 重绑字段 + removeNode」的区别：`SetParent` 不换 GameObject 本体，fileID 不变，**所有指向它的序列化引用原样保留**。`index` 决定在兄弟里的落点（UI 绘制顺序=兄弟顺序，后来者在上），缺省 -1=追加末尾。禁止移动根节点，禁止挂到自身或自身子孙（成环） | `prefab`(必填), `target`(必填), `parent`(必填；空串=Prefab 根), `keepWorldPosition`(默认 true), `index`(默认 -1) |
| `prefab.removeNode` | 删除 Prefab 资产内节点（含子树）；`keepChildren:true` 把子节点上移到父再删自身；禁止删根节点 | `prefab`(必填), `target`(必填), `keepChildren`(默认 false) |
| `prefab.delete` | 删除 Prefab 资产文件（`AssetDatabase.DeleteAsset`，路径过白名单） | `prefab`(必填) |
| `addressables.addEntry` | 把资产注册为 Addressable 条目（地址缺省=资产路径，组缺省 Default Group；未装 Addressables 的工程报友好错误不炸编译，全部走反射） | `asset`(必填), `address`, `group`, `labels` |
| `addressables.removeEntry` | 移除 Addressable 条目（不动资产文件；条目不存在时报错） | `asset`(必填) |
| `animator.controller.create` | 新建 `AnimatorController` 资产（`cleanup` 缺省清掉自动生成的空默认状态，使状态机从空开始）。**实测坑**：`CreateAnimatorControllerAtPath` 建出来的层 `m_DefaultWeight` 是 **0**，权重 0 的层等于不参与混合（动画"完全没生效"且不报任何错），所以本指令**无条件**把首层权重写成 `weight`（默认 1） | `path`(必填), `layer`, `weight`(默认 1), `overwrite`(默认 false), `cleanup`(默认 true), `addressable`(默认 false) |
| `animator.parameter.add` | 加参数（`Trigger` / `Bool` / `Float` / `Int`），可同时给默认值。Trigger 没有默认值，传了 `default` 会 warning 而不是静默吞掉 | `controller`(必填), `name`(必填), `type`(默认 Trigger), `default` |
| `animator.parameter.remove` | 删参数，**先清掉引用它的过渡条件**再删（Unity 直接删会留下"永远不触发"的条件）；回报 `removedConditions` / `touchedTransitions` | `controller`(必填), `name`(必填) |
| `animator.state.add` | 往某一层加状态，可同时绑工程内已有的 `.anim`、设默认状态、给图位置（不给 `position` 时按状态数自动往右排）。同名状态直接报错并列出该层现有状态 | `controller`(必填), `name`(必填), `layer`, `motion`, `default`, `position`, `tag`, `speed`, `writeDefaultValues` |
| `animator.state.remove` | 删状态；是默认状态时先清 `defaultState` 再删，并 warning 提醒重新指定 | `controller`(必填), `name`(必填), `layer` |
| `animator.transition.add` | 加过渡。`from` / `to` 支持保留字 `AnyState` / `Entry` / `Exit`：`AnyState→状态`、`Entry→状态`（**不支持条件**，传了 warning）、`状态→Exit`、`状态→状态` 四种组合都走这条。**`hasExitTime` 默认 false**（条件满足即切；默认 true 会让"加了 trigger 却没反应"变成常态）。条件在创建**之前**全部校验（参数存在 + 模式与参数类型兼容），不合法直接失败、不留半条过渡 | `controller`(必填), `from`(必填), `to`(必填), `layer`, `conditions`, `hasExitTime`, `exitTime`, `duration`, `hasFixedDuration`, `canTransitionToSelf` |
| `animator.transition.remove` | 删过渡（默认删**全部** `from→to` 匹配项；`index` 只删第 N 条）。0 命中报错并提示先用 `controller.get` 看实际结构 | `controller`(必填), `from`(必填), `to`(必填), `layer`, `index` |
| `animator.controller.get` | **只读**：参数 / 层 / 状态 / 过渡 / 条件全量读回（替代"把 `.controller` 当 YAML 硬啃"）。`layer` 省略读全部层；`maxTransitions` 默认 200 防爆量，截断时标 `truncated` | `controller`(必填), `layer`, `includeTransitions`(默认 true), `maxTransitions` |
| `editor.play` | 进入 Play 模式（会触发域重载，服务随后自动恢复）。**敏感操作：默认需人工确认**，见 §5.6。进 Play 前先采样内存水位，超阈值直接拒绝并说明代价，`force:true` 放行（**只作用于本指令**，编辑器自己的 Play 按钮不受影响），见 §5.7 | `force`(默认 false) |
| `editor.stop` | 退出 Play 模式（幂等）。**敏感操作：默认需人工确认**，见 §5.6 | - |
| `editor.state` | 查询编辑器状态（isPlaying/isPaused/isCompiling/isUpdating/willChangePlayMode）；另附 `memory` 内存水位采样，可进 Play 前先查 | - |
| `var.set` | 设置共享变量 | `name`(必填), `value`(必填) |
| `var.dump` | 打印所有共享变量 | `level` |
| `asset.refresh` | 刷新 AssetDatabase（仅编辑器）；**Play 模式下阻断**并报错「编辑器正处于预览状态，不允许编译与刷新」 | - |
| `asset.save` | 保存资源（仅编辑器） | - |
| `asset.importSprite` | 把项目外的 PNG 拷进工程并设为 Sprite（可配九宫格）；**Play 模式下阻断**（会触发 AssetDatabase 刷新） | `source`(必填), `destination`, `pattern`, `pixelsPerUnit`, `filterMode`, `maxSize`, `overwrite`, `border` |
| `scene.save` | 保存当前场景（仅编辑器） | - |
| `scene.open` | 打开指定场景；**敏感操作：默认需人工确认**（见 §5.6）。确认被拒/超时会中止当前批次（后续指令标记 Skipped，即使 `stopOnError=false`）。Play 模式下直接拒绝 | `path`(必填，完整 Assets 路径或场景名), `additive`(默认 false), `saveCurrent`(默认 true) |
| `scene.reload` | **从磁盘重载场景**：关掉内存里的场景、按路径重新打开，以 `.unity` 文件为准。有未保存改动时**默认拒绝**并列出脏场景清单，`force:true` 才真的丢弃。返回 `diskModifiedUtc`（磁盘 mtime，便于判断值不值得重载）。**敏感操作：默认需人工确认**（见 §5.6）；Play 模式下直接拒绝 | `path`(可选，默认当前活跃场景), `force`(默认 false) |
| `scene.list` | 枚举场景：Build Settings 中启用的场景 + 磁盘 Assets 下全部 `.unity`（标注 `inBuildSettings`） | - |
| `scene.state` | **只读**：当前打开的场景快照 —— `activeScenePath` / `activeSceneName` / `activeSceneIndex` / `sceneCount` / `dirtyCount` / `playing`，以及逐场景 `path/name/index/isActive/isDirty/isLoaded/rootCount/buildIndex`。用来回答"现在开的是哪个场景、改过没保存吗"，决定要不要 `scene.open`、`scene.reload` 会不会丢东西；不需要人工确认，Play 模式同样可查 | - |
| `scene.create` | 新建场景资产：用 `NewScene(Additive)` 加载空场景再 `SaveScene` 到目标路径（**不关当前场景，杜绝丢档**），父目录逐层 `CreateFolder`；`path` 可只写名字/相对路径，自动补 `Assets/` 与 `.unity` 并过白名单；已存在则报错。`open:true` 留在新场景，`addToBuildSettings:true` 加入 Build Settings | `path`(必填), `open`(默认 false), `addToBuildSettings`(默认 false) |
| `scene.delete` | 删除场景资产文件（`AssetDatabase.DeleteAsset`，路径过白名单）；目标场景当前已打开则拒绝 | `path`(必填，完整 Assets 路径或场景名) |
| `asset.compile` | 请求 Unity 重新编译脚本程序集（默认先 `AssetDatabase.Refresh()` 同步资源数据库，否则外部直写的 .cs 不被 ADB 感知，用户随后 Ctrl+R 会再补编一次；`clean:true` 做干净重建）；**Play 模式下阻断** | `clean`, `refresh`(默认 true) |
| `asset.compileReport` | 读取最近一次编译结果（错误/警告明细，结构化） | `clear` |
| `console.read` | 读取最近的编辑器/运行时日志（异常、报错） | `type`, `contains`, `clear` |
| `ui.canvas` | 确保场景有 Canvas（含 Scaler 与 EventSystem）；复用时取最外层那个，并写入变量 `ui.canvas`（名字）与 `ui.canvasPath`（完整路径） | `name`, `reuseExisting`, `createEventSystem`, `referenceResolution` |
| `ui.uiRoot` | 生成 UI 根节点（自带 Canvas，结构与运行期 `uiRoot` 约定一致） | `name`, `referenceResolution`, `createEventSystem`, `reuseExisting` |
| `ui.node` | 空 RectTransform 容器（只做父节点/坐标系） | `name`, `parent` + 布局参数 |
| `ui.image` | Image 节点（纯色或指定 Sprite） | `name`, `parent`, `color`, `sprite`, `type`, `preserveAspect`, `nativeSize` + 布局参数 |
| `ui.text` | Text 节点（内置字体） | `name`, `parent`, `text`, `fontSize`, `color`, `align`, `bold`, `font` + 布局 |
| `ui.tmpText` | TextMeshPro 文本节点（中文等复杂字形首选）；**父节点下已有同名子节点时改为"改属性"** | `name`, `parent`, `text`, `fontSize`, `color`, `align`, `bold`, `wrap`, `font` + 布局 |
| `ui.button` | Button 节点（Image+Button+子标签，不绑事件）；布局参数与 `ui.image` 通用，因此能锚到任意角落 | `name`, `parent`, `label`, `size`, `color`, `textColor`, `fontSize`, `tmp`, `tmpFont` |
| `ui.savePrefab` | 把场景节点（含子树）保存为 Prefab（保留 Prefab 连接，可选删除场景实例）；缺省落到 `Assets/GameAssets/UI/` | `target`(必填), `path`, `overwrite`(默认 false), `removeSceneInstance`, `select` |
| `command.cleanup` | 清理指令目录下"用过"的文件与缓存截图，防膨胀。作用域严格限制在指令目录（含任意层子目录）内，删前二次校验，绝不越界。`target`：`done`(默认，只清 `_done`)/`files`(只清根下未归档 `.json`)/`screenshots`(只清子目录里的 `*.png/jpg`)/`all`(三者都清)；`olderThanMinutes` 按修改时间过滤（**截图默认 60**，按时间差豁免、不看自然日）；`dryRun` 只统计不删 | `target`, `olderThanMinutes`, `dryRun` |
| `consent.list` | 列出敏感操作确认记录（pending / allowed / rejected / expired / failed），新的在前 | `limit`(默认 10，上限 50) |
| `consent.fetch` | 查询某次确认的结果；返回成功只代表"查到了记录"，结论看 `data.state` | `id`(必填，即上一条指令返回的 `consentId`) |
| `capture.scene` | 截 SceneView 当前画面（**含 Gizmos / 网格 / Overlay**），存 PNG；结果里带 `path` + `mimeType`，MCP 桥会自动把图片内联回给 AI | `crop`, `view`, `select`, `scale` |
| `capture.game` | 截 GameView：Play 中走窗口截屏（所见即所得）；**编辑模式下降级为相机渲染，不含 Overlay UI**（`warnings` 会明说） | `crop`, `select`, `scale` |
| `capture.prefab` | 截 Prefab 编辑模式的画面（复用 SceneView 截屏，含 Gizmos）；未打开时 `openPrefab:true` 可自动进入编辑模式（**有副作用**）。`frame` 默认 **true**：截图前直接把 SceneView 相机框到 Prefab 内容（或 `frameTarget` 指的那个节点）上，不再依赖人手按 `F`——prefab 写操作会把 Stage 相机重置成空白 / 吊远，写后立刻截图必踩（IMPR-024） | `crop`, `view`, `select`, `scale`, `prefab`, `openPrefab`, `frame`(默认 true), `frameTarget` |

> **指令文件生命周期（防膨胀）**：`command.cleanup` 用于事后批量清理已攒下的指令文件；控制台窗口另有「执行后删除文件」(`DeleteAfterRun`) 开关——开启后 `CommandAutoRunner` 在指令文件执行成功后**直接删除该文件**，且**优先于**「归档到 `_done`」。`DeleteAfterRun` 是全局偏好（默认关），与 `ArchiveAfterRun` 同处控制台；HTTP 下发路径本就不落盘文件，无需清理。
>
> **清理不会碰服务端自有的文件**（2026-11-05）：指令目录里除了指令 json，还躺着 `commands.<hash>.json`（指令清单快照，FEAT-020）和 `consent-results.json`（确认结果落盘，IMPR-010）——它们删掉会打断运行期功能，所以 `target=files|all` 一律跳过。截图只清**子目录**里的图片（`screenshots/`、`Temp/` 等），根目录的 png 不动。

> **歧义与消歧规则（重要，2026-10-22 修复）**：场景里**同名 / 同类型节点很常见**（旧模块留着不删 + 新模块先建后切），所以查找一律遵循：
> - 名字 / 层级路径匹配**始终含未激活节点**（全树遍历，不会"有时找得到有时找不到"）。
> - 凡是**会改节点/组件**的指令（`component.setField`/`get`/`remove`、`gameobject.destroy`/`setActive`/`rename`/`setParent`/`duplicate`、`scene.inspect`），遇到**多个命中会直接报错**，并在错误信息里列出每个候选的 `type:X#N` / 路径 / `activeSelf`，要求你显式消歧——**绝不静默选一个**，否则会改错节点。
> - 消歧有三种可靠写法（任选其一）：
>   1. **类型 + 序号**：`type:CurrencyPanelController#0`（0-based；`#last` 取最后一个）。越界（如 `#9` 但只有 2 个命中）会明确报错「只有 N 个命中」，绝不兜底到最后一个（修 BUG-2）。
>   2. **`gameobject.find` 输出的 `selectPath`**：形如 `Canvas/.../Panel_Currency#2`，`#2` 是同名兄弟中的排序下标，能原样回喂给任何 `target`（修 BUG-3 不可回喂）。
>   3. **`gameobject.find` 输出的 `instanceId`**：同一 Unity 会话内 `id:12345` 可精确回喂（跨会话失效，改用前两种）。
> - 纯查询 `gameobject.find`（`all:false`）仍返回"最佳一个"（激活优先），但会在结果里带 `ambiguous:true` / `matchCount` / `alternatives`，提示你存在多个同名节点——此时务必换上面的消歧写法再发写指令。
> - 附：`gameobject.find` 的 `all:true` 与 `all:false` 现在**语法一致**（都支持 `type:X#N` 的 `#N` 剥离，返回该类型的全部命中），不再出现"加 all 反而 0 命中"（修 BUG-5）。

> **场景诊断（C4）**：所有场景类指令返回都带 `scenePath` / `sceneName`（当前已加载场景）；`gameobject.find` 0 命中或写指令找不到目标时，消息里会附「当前已加载场景：…」，便于一眼看出是否"场景开错了"而非"节点名写错"。



---

## 5.1 UI 指令与模态框

目标：在当前打开的场景中直接搭出 UI，且**不需要任何美术资源**（纯色 Image + Unity 内置字体），**只建节点不接逻辑**（Button 只挂组件，不注册 onClick）。

### 布局参数（`ui.node` / `ui.image` / `ui.text` / `ui.tmpText` / `ui.button` 通用）

| 参数 | 说明 |
| --- | --- |
| `parent` | 父节点：支持**名字 / 层级路径 / 组件类型**三种写法，详见下方「父节点写法」；不填则退回 `canvas` 参数，再退回场景中最外层的 Canvas |
| `canvas` | 指定挂到哪个 Canvas（名称或路径） |
| `size` `[w,h]` | 给了 size 就按 **size + anchoredPosition** 摆放，锚点默认居中 |
| `anchoredPosition` `[x,y]` | 配合 size 使用 |
| `polar` `[radius, angleDeg]` | **极坐标布局**：`angleDeg` 0° 指向正上方，**顺时针**为正；自动换算成 `anchoredPosition` |
| `rotation` `deg` | 局部欧拉角 Z（不写默认 0；若切图本身已经预旋转过就不要再加） |
| `scale` `number` 或 `[x,y]` | 局部缩放；挂到根节点上可以当作整体尺寸的单一旋钮 |
| `anchorMin` / `anchorMax` `[x,y]` | 显式锚点；**不给 size / nativeSize / polar 时**按锚点拉伸，默认 (0,0)-(1,1) 全拉伸 |
| `offsetMin` `[left,bottom]` / `offsetMax` `[right,top]` | 拉伸模式下四边内缩量，right/top 取负值表示向内收缩 |
| `pivot` `[x,y]` | 可选，默认 (0.5, 0.5) |

> `polar` 与 `size` / `anchoredPosition` 可以共存：`polar` 只负责算出 `anchoredPosition`，
> 尺寸仍由 `size` 或 `nativeSize` 决定。`rotation` / `scale` 与任何摆放方式都兼容。

### 父节点写法（`parent` / `canvas` 通用）

| 写法 | 示例 | 说明 |
| --- | --- | --- |
| 节点名 | `"parent": "RoundMenu"` | 遍历**所有已加载场景**查找，且**包含 inactive 节点**；同名时取"激活的、层级更浅的"那个 |
| 层级路径 | `"parent": "UIRoot/HUD/Canvas"` | 后缀匹配，不必从根写起 |
| 组件类型 | `"parent": "type:Canvas"` | 按类型查找；多个命中时按"层级由浅到深、同层按名字"排序 |
| 类型 + 序号 | `"parent": "type:Canvas#1"` | 取第 2 个（从 0 开始） |
| 画布简写 | `"parent": "@canvas"` | 等价于 `type:Canvas` |
| 对象形式 | `"parent": { "type": "Canvas" }` | 也支持 `{ "path": "..." }` / `{ "name": "..." }` / `{ "type": "...", "index": 0 }` |

> **强烈建议把根节点的 `parent` 写成 `type:Canvas` 而不是写死名字。**
> `ui.canvas` 在场景里已有画布时会**直接复用**那个画布，它的名字由场景决定（不一定叫 `Canvas`），
> 后续按名字写 `parent` 就会报"找不到父节点"。
> 实测踩过：场景画布叫别的名字 → `ui.canvas` 成功、`ui.node` 失败。
>
> `type:Canvas` 还会优先复用 `ui.canvas` 刚解析到的那个画布，场景里有多个 Canvas 时前后一致。
> 查找失败时日志会把场景里真实存在的 Canvas 路径列出来，可直接照抄。
>
> 同一套查找规则也被 `gameobject.create` 的 `parent` 和 `gameobject.destroy` 的 `target` 复用，
> 实现见 `Core/SceneQuery.cs`（只依赖 CoreModule，不涉及 UI 程序集）。

### Image 专属参数

| 参数 | 说明 |
| --- | --- |
| `sprite` | 资源路径或资源名（如 `"Assets/GameAssets/UI/RoundMenu/RM_01_off.png"` 或 `"RM_01_off"`）；找不到会报错并说明"文件不存在 / 类型不对" |
| `type` | `simple`(默认) / `sliced` / `tiled` / `filled`；`sliced` 需配合导入时设置的九宫格 border |
| `preserveAspect` | `true` 时保持 Sprite 原始宽高比 |
| `nativeSize` | `true` 时按 Sprite 原始像素尺寸（再除以 `pixelsPerUnit`）设置 `sizeDelta`，**不用手写 size** |

### Button 专属参数

| 参数 | 说明 |
| --- | --- |
| `label` | 标签文字，默认「按钮」；渲染成一个填满按钮的子节点 `Label` |
| `textColor` | 标签颜色，默认白 |
| `fontSize` | 标签字号，默认 22 |
| `tmp` | `true` 时标签改用 **TextMeshPro** 渲染（字体按默认解析，见 `ui.tmpText`） |
| `tmpFont` | 指定 TMP 字体资源路径；给了它等价于 `tmp: true` |
| `font` | 仅在**不用** TMP 时生效：给内置 `Text` 指定字体资源 |

> **中文标签请务必写 `"tmp": true`。**
> 默认走的是内置 `Text`（Unity 内置 Arial 字体），中文会掉字或显示成方块；
> 项目里有思源宋体的 TMP 字体资源，`tmp: true` 会自动用它。
> 这也是"让现有指令更泛用"而非新增指令的例子：`ui.button` 仍然只是一块积木，
> 只是现在它既能配内置字体、也能配 TMP 字体，于是中文按钮不必再单独造一条指令。

### "存在即复用"：用建节点的指令改已有节点

`ui.tmpText` 在父节点下**已经有同名子节点**时，不再新建，而是复用那个节点并改属性。

三个要点：
- **只改明确传了的属性**。传 `font` 就只换字体，不会把文案清成空串、不会把字号颜色重置。
  （新建时仍按默认值初始化：字号 48、深色、居中。）
- **只有传了布局参数才会重新摆放**。没传 `size` / `anchorMin` 等参数时跳过布局，
  否则"只想改个字体"会顺手把节点重置成全拉伸。
- 因此本指令是**幂等**的：同一份指令文件重跑不会堆出重名节点。

换字体的典型写法（5 个文本节点一次改完，结构与文案都不动）：

```json
{ "id": "ui.tmpText", "params": { "name": "TitleText",
  "parent": "MainUIRoot/Window_Confirm/Dialog/TitleBar",
  "font": "Assets/TextMesh Pro/Fonts/FontAssets/SourceHanSerifCN-Regular SDF.asset" } }
```

> `ui.button` 的标签是它自己创建的子节点 `Label`，
> 所以改按钮标签字体时把 `parent` 指到那个按钮、`name` 写 `Label` 即可。

### 颜色写法

三种都可以：`"#RRGGBB"`、`"#RRGGBBAA"`、`[r,g,b,a]`（0~1，写 0~255 也会自动换算）。

### 建出来的节点落在哪一层（`layer`）

`ui.*` 建出的节点**继承父级的 layer**；新建的画布根（`ui.canvas` / `ui.uiRoot`）落在内置 `UI` 层。

> 这条是 2026-11-05 修的（BUG-014，真机实测）：`new GameObject()` 恒为 `Default(0)`，
> 而 `SetParent` 不会跟着改 layer，于是整条 `ui.*` 链路建出来的 UI 全在 0 层。
> Overlay Canvas 不看 layer，所以**肉眼与截图都正常**，只有 `gameobject.find` 才会露出 `"layer": 0`；
> 一旦工程用了相机 `cullingMask` 或按层过滤的 Raycaster，新建的 UI 就会不显示/点不到，
> 而且几乎不可能怀疑到"建出来那一刻就错了"。以前得靠补一条 `gameobject.setProperty layer=5` 兜住。
>
> 想显式指定就照旧用 `gameobject.setProperty`（`includeChildren:true` 可整棵子树一起改）。

### 示例文件

| 文件 | 内容 |
| --- | --- |
| `.workbuddy/UnityEditCommand/ui_modal.json` | 一步式：`ui.canvas` + `ui.modal`，3 条指令出结果 |
| `.workbuddy/UnityEditCommand/ui_modal_detailed.json` | 细粒度：用 `ui.image` / `ui.text` / `ui.button` 逐条拼同样的结构，示范指令的可组合性 |
| `.workbuddy/UnityEditCommand/ui_round_menu.json` | 主界面轮盘菜单：先用 `asset.importSprite` 导入外部切图（含九宫格），再用 `ui.node` + `polar` 极坐标排布 8 个扇形按钮，配 `ui.tmpText` 文案 |
| `.workbuddy/UnityEditCommand/ui_main_root.json` | 把运行期 `UIManager` 代码生成的 `MainUIRoot` 画布直接生成到当前场景 |
| `.workbuddy/UnityEditCommand/ui_confirm_window.json` | 纯色块确认窗口：深色遮罩 + 白底 + 棕色顶栏 + 右上角关闭 + 中间一行提示 + 底部确定/取消。只用 `ui.node` / `ui.image` / `ui.tmpText` / `ui.button` 四种积木拼出来，没为此新增任何指令 |

`ui.modal` 生成的层级：

```
Modal_Confirm              (铺满全屏)
├── Overlay                (半透明遮罩)
└── Dialog                 (居中 520x280)
    ├── TitleBar           (贴顶，高 56)
    │   └── TitleText
    ├── Content            (标题栏与底栏之间)
    │   └── MessageText
    └── Footer             (贴底，高 76)
        ├── Button_Cancel  (120x44，右对齐)
        └── Button_Confirm (120x44，右对齐)
```

常用可调参数：`width`/`height`、`titleHeight`、`footerHeight`、`buttonSize`、`buttonPadding`、
`buttonGap`、`contentPadding`、`fontSize`，以及配色 `overlayColor` / `panelColor` / `titleBgColor` /
`contentBgColor` / `footerColor` / `confirmColor` / `cancelColor` 等。

需要更自由的排布时，直接改 `ui_modal_detailed.json` 里的某一条指令即可，不必改代码。

### 5.2 用外部美术资源搭界面（轮盘菜单）

`ui_round_menu.json` 示范了「先导入资源、再摆界面」的完整流程，分三段：

1. **导入切图**（`asset.importSprite`）——把项目外的 PNG 拷进工程并按 Sprite 设好导入参数：

```json
{ "id": "asset.importSprite", "params": {
    "source": "<工程外美术资源目录>/UI/主界面-切图资源/轮盘菜单",
    "destination": "Assets/GameAssets/UI/RoundMenu",
    "pattern": "*.png", "pixelsPerUnit": 100, "filterMode": "Point", "overwrite": true } }

{ "id": "asset.importSprite", "params": {
    "source": "<工程外美术资源目录>/UI/主界面-切图资源/轮盘菜单/RM_info_keyBG.png",
    "destination": "Assets/GameAssets/UI/RoundMenu", "border": [44, 44, 44, 44] } }
```

   成功后会写入变量 `asset.importSprite`（导入路径）和 `asset.importedCount`（数量）。
   `border` 接受 `[l,b,r,t]` 数组或 `{ "all": 20 }` 对象，用于九宫格（`type: sliced`）。

2. **建根节点 + 用极坐标排布**（`ui.node` + `polar`）——8 个扇形按钮一步到位：

```json
{ "id": "ui.node",  "params": { "name": "RoundMenu", "size": [1400, 1700], "anchoredPosition": [0, 0], "scale": 0.42 } }
{ "id": "ui.image", "params": { "name": "RM_BG", "parent": "RoundMenu", "sprite": "RM_mainBG", "nativeSize": true } }
{ "id": "ui.image", "params": { "name": "Slot_1", "parent": "RoundMenu", "sprite": "RM_05_off", "nativeSize": true, "polar": [465, 22.5] } }
```

   `polar` 的 0° 是正上方、顺时针为正，所以 8 等分的槽位就是 `22.5 + 45 × k`。

3. **写文案**（`ui.tmpText`）——内置 `Text` 在中文上依赖系统字体，UI 文案建议一律走 TMP：

```json
{ "id": "ui.tmpText", "params": { "name": "CenterLabel", "parent": "RoundMenu", "text": "地图",
    "fontSize": 96, "color": "#3D3049", "align": "center" } }
```

**关于整体尺寸**：根节点 `RoundMenu` 的 `scale` 是唯一的尺寸旋钮，子节点全部写**美术原始像素坐标**，
所以对照切图改起来不用做任何换算；想整体放大/缩小只改这一个数。

**关于切图是否预旋转**：本套 `RM_01~08` 的图标在美术侧已经按各自槽位方向画好了（主惯性轴实测
`±24° / ±70°`），因此指令里**不要**再加 `rotation`，否则会歪两次。若之后换成"图标统一朝上"的切图，
再给每个槽位补 `"rotation": <该槽位的角度>` 即可。

---

## 5.2 截图（`capture.scene` / `capture.game` / `capture.prefab`）

### 为什么需要它

`scene.hierarchy` / `scene.inspect` / `prefab.tree` 给的是 **YAML 级真相，不是画面**。
摆位歪了（父节点缩放、锚点、Canvas Scaler 都不体现在数字上）、UI 遮挡、字被裁、
材质丢引用、光照过曝——文本里一个字段都不报错，截图一眼就能看出来。

### 实现：窗口截屏，不是离屏渲染

三条指令都用 Win32 `PrintWindow(PW_RENDERFULLCONTENT)` 抓**整个编辑器窗口**，再按目标视图的
矩形裁出来。原因（2026-10-28 实测，详见 `Feedback/已实现/FEAT-019-三视图截图能力.md`）：

| 路径 | 能拿到 | 拿不到 |
| --- | --- | --- |
| `camera.Render()` → RenderTexture | 场景几何、材质、光照、后处理 | **没有 Gizmos、没有网格**、没有 Overlay |
| `Handles.DrawGizmos`（在 `onPostRender` 里） | 3D 图标 + 选中高亮 | 线框类不保证；**只能叠加**，不能替代场景渲染 |
| **`PrintWindow` + 按窗口矩形裁剪** | **所见即所得**：Gizmos、网格、Overlay、Play 中的 GameView | Windows 专用；窗口不能最小化；分辨率受窗口尺寸限制 |

底层工具类 `Core/WindowCapture.cs`：`user32 !PrintWindow` + `gdi32 !CreateDIBSection` 拿 BGRA 像素，
**不依赖 `System.Drawing`**——Unity 2021/2022 的 .NET Standard profile 里那份 `System.Drawing.dll`
只是十几 KB 的类型转发壳，真去 `new Bitmap()` 是运行期崩。

### 参数

| 参数 | 适用 | 说明 |
| --- | --- | --- |
| `crop` | 全部 | `frame`(默认，相机视口) / `window`(整个 EditorWindow) / `full`(整个 Unity 窗口) |
| `view` | scene / prefab | `SceneView` 索引；缺省取 `lastActiveSceneView`。没有打开任何 SceneView 时**直接失败**，不替你开窗 |
| `select` | 全部 | 截图前临时选中某节点，截完还原。**注意下面这条限制** |
| `scale` | 全部 | 后置缩放（0.1–4，默认 1）。CPU 双线性，不走 `Graphics.Blit`（线性色彩空间下 Blit 会改颜色） |
| `prefab` | prefab | Prefab 资产路径或名字；不给则要求当前已在 Prefab 编辑模式 |
| `openPrefab` | prefab | `true` 时自动 `PrefabStageUtility.OpenPrefab` 进入编辑模式（**有副作用**，默认 false） |

**输出路径不再接受参数**（2026-11-23）：一律写到 `<工程根>/Temp/UnityMcpScreenshots/<targettype>_<时间戳>.png`，
时间戳精确到毫秒，同毫秒重名追加序号，不覆盖旧图。`Temp` 不入库也不被 Unity 当资产导入。
旧版 `path` 参数已从 schema 移除；即使强传也**只忽略 + 写 warning**，绝不拿来当输出目标
——曾有人把 `path` 误填成 Prefab 资产路径，一张 22KB 的 PNG 直接覆盖了 `.prefab`。
`command.cleanup target=screenshots` 只清指令目录里的旧截图，不会碰这个新目录。

**不提供 `width` / `height`**：窗口截屏的分辨率由窗口决定，声称能设尺寸只会骗人。
要固定尺寸就用 `scale` 后置缩放，或者看返回里的实际像素。

### 返回

```jsonc
{
  "path": "D:/…/Temp/UnityMcpScreenshots/scene_20261123-171234-567.png",
  "mimeType": "image/png",              // 有这个字段的，MCP 桥会自动内联图片
  "view": "scene",
  "width": 1070, "height": 509,         // 实际像素，不是请求值
  "bytes": 40677,
  "source": "printwindow",              // printwindow | camera-render（降级时说明）
  "cropped": { "x": 352, "y": 132, "w": 1070, "h": 509 },  // 相对窗口（物理像素，左上原点）
  "dpiScale": 1,
  "warnings": []
}
```

`warnings` 不是装饰：**没说清"少了什么 / 多了什么"的截图比没有截图更危险**。

### 五条必须知道的限制（都是实测出来的）

1. **`select` 拍不到 selected gizmo**。选中高亮是渲染结果，而一条指令只跑一帧；
   指令内改的 `Selection` 还来不及画进窗口表面。别指望用 `select` 拍高亮圈，
   它只适合"顺便把选中改成某个对象，方便后续指令接手"。
2. **`crop=frame` 的上沿/左沿可能压着工具栏与 Overlay**。矩形取自相机 `pixelRect`，
   而 SceneView 工具栏、左侧 Overlay、GameView 顶部工具条都是**画在视口之上的 GUI 叠加层**，
   窗口截屏没法把它们剥掉（实测 Unity 2022.3 上沿会带进约 19px 工具栏）。
3. **编辑模式下的 `capture.game` 拿不到 Screen Space-Overlay 的 UI**：GameView 不渲染，
   只能退到相机渲染，而 Overlay Canvas 不走相机。返回的 `warnings` 会明写这一条。
4. **编辑模式的 `capture.game` 还要求场景里有一个"会清屏的相机"**。
   `clearFlags = Depth only` 的叠加相机单独 `Render()` 到一张空 RT，没有任何人清颜色缓冲，
   输出就是黑的——**而且不报错**。2026-11-04 实测踩到：某场景两个相机都是 Depth only，
   指令返回 1920×1080 纯黑图还报成功，这比失败更危险（调用方会以为"场景里就是黑的"）。
   现在的做法是：候选相机按「会清屏的优先、同组内 depth 小的优先」排序，**逐个渲染并做全黑检测**
   （`WindowCapture.IsNearlyBlack`，0.1% 亮像素阈值），见黑图换下一个；
   全都黑就**明确失败**并列出每个候选的 `名称(clearFlags, depth)`，不再交出黑图。
   纯 UI 场景（画面全在 Overlay Canvas 里）属于这一类，只能进 Play 再截。
5. **窗口最小化时直接报错**，不产出黑图；`crop=frame` 的矩形算空时同样报错并给出窗口尺寸。
6. **Windows 专用**：`PrintWindow` / `CreateDIBSection` 是 Win32 API。非 Windows 编辑器直接返回明确失败。

### 裁剪矩形的算法（改之前先读）

`EditorWindow.position` 是**逻辑像素（GUI 点）**，`GetWindowRect` 是**物理像素**，125% / 150% 缩放下不等：

```csharp
var scale = EditorGUIUtility.pixelsPerPoint;
int left = Mathf.RoundToInt(view.position.x * scale) - windowRect.x;   // 先把 GUI 点换成物理像素，再减窗口原点
```

**别写成 `(view.position.x - windowRect.x) * scale`**：`windowRect.x` 是物理像素，先减再乘等于多减了
`windowRect.x * (scale - 1)`，高 DPI 下整幅图会偏移。

`crop=frame` 用相机 `pixelRect` 定位。它的参照系**跨版本不一致**（2022.3 实测是"相对视口"，
2021.3 的记录像"屏幕坐标"），所以 `CaptureSupport.TryGetFrameRect` 会按
**相对视口(物理) → 相对视口(GUI 点) → 屏幕坐标(GUI 点)** 顺序试三个候选，取第一个能完整落进视口矩形的；
三个都不成立就退回整窗裁剪并给 warning，**不硬算一张偏移的图**。

### 行序（最容易踩的一个坑）

两个翻转是**两个独立问题**，混在一起调会反复颠倒：

1. GDI 写进 DIB 的是**自下而上**（第 0 行 = 图像底行）。`WindowCapture.TryGrabWindow` 把它翻成
   `Frame` 约定的**自上而下**，这样裁剪矩形里的 `y` 才能照"向下增长"直读。
2. Unity 的 `Texture2D.LoadRawTextureData` 又是**自下而上**（第 0 行 = 图像底行）。
   `WindowCapture.ToTexture` 送进去之前要再翻一次。

少翻/多翻任意一次，PNG 就是整幅上下颠倒。PNG 是自上而下的，所以最终给到文件的一定是"第 0 行 = 顶部"。



游戏运行时的 UI 根节点由工程自己的 `UIManager.EnsureUIRoot()` 确保（序列化引用缺失时自动查找/创建
MainUIRoot 并赋值，见工程内 `MainUIRootBuilder`）：

```
MainUIRoot                      DontDestroyOnLoad
├── Canvas        ScreenSpaceOverlay，sortingOrder 0
├── CanvasScaler  ScaleWithScreenSize，参考分辨率 1920x1080，match 0.5
└── GraphicRaycaster
```

`BaseActivity` / `BaseDialog` 都带 `[RequireComponent(typeof(Canvas))]`，且全部实例化在这个根节点下，
**没有这一层画布 UI 一个都不会渲染**。

`ui.uiRoot` 指令在场景里生成**完全相同**的结构（同一个名字、同一套组件、同样的参数），
并且会记住这块画布，让后续指令的 `"parent": "type:Canvas"` 落到它上面：

```json
{ "id": "ui.uiRoot", "name": "MainUIRoot", "referenceResolution": [1920, 1080],
  "createEventSystem": true, "reuseExisting": true }
```

| 参数 | 说明 |
| --- | --- |
| `name` | 根节点名字，默认 `MainUIRoot` |
| `referenceResolution` | CanvasScaler 参考分辨率，默认 1920x1080 |
| `createEventSystem` | 场景里没有 EventSystem 时创建一个（挂在根节点下）；已有则不重复创建 |
| `reuseExisting` | 场景里已有同名节点则复用并补齐缺失组件，默认 true，重复执行不会造出第二个根 |

> 运行时侧 `UIManager` 的 EventSystem 是挂在 `AfterSceneLoad` 上补的，不是 `OnGameStart`：
> 早于场景加载时场景自带的 EventSystem 还没出现，先建就会同一个场景里出现两个。

### 5.3.1 工程结构挂钩（可选，MCP 与工程保持编译期零耦合）

本指令系统**不引用任何工程运行期类型**。工程若想让 MainUIRoot 的结构定义只有一份
（运行期 `EnsureUIRoot` 与编辑器指令共用），提供一个静态类即可，指令按**类型名**反射发现：

```csharp
// 任意命名空间；名字必须是 MainUIRootBuilder，方法签名必须完全一致
public static class MainUIRootBuilder
{
    public static Canvas Ensure(string name, Vector2 referenceResolution,
                                bool reuseExisting, bool createEventSystem)
    { /* 工程自己的结构定义 */ }
}
```

- 找到且签名匹配 → `ui.uiRoot` 转调工程定义（结构唯一事实来源在工程）；
- 找不到（如导入到没有此类的工程）→ 使用本节的内置默认结构，行为与过去完全一致；
- 发现范围只扫工程程序集（跳过 Unity/System 等前缀），结果按进程缓存。

> 沿用这一约定的是有的工程自定义的 `MainUIRootBuilder`（`UIManager.EnsureUIRoot`
> 运行期也调它）。没定义该接口的工程走内置默认，互不影响。

### 5.3.2 工程客制化内容（`Project/` 目录）：允许存在，但绝不进包

指令系统**允许**出现与工程代码耦合的客制化内容（挂钩实现、工程专用指令、工程配置等），
约定统一放在本目录下的 `Project/` 子目录：

```
Assets/Editor/ExternalCommandSystem/
├── Core/  Commands/  ...        ← 通用部分，随包分发
├── Project/                     ← 工程客制化专区，绝不进包
└── McpBridge/                   ← 桥脚本，随包分发
```

**铁律：`Project/` 下的任何文件都不允许出现在 `.unitypackage` 里**——客制化内容
依赖工程运行期代码，随包分发到别的工程必然编译失败。打包与校验两端强制把关：

- `Tools/build_unitypackage.py`：收集阶段整体跳过 `Project/`、目录条目阶段排除、
  打包前终检（发现漏排直接报错终止，宁可打不出包）；
- `Tools/verify_unitypackage.py`：对成品包独立断言，发现 `Project/` 路径即判失败。

**通用部分与客制化部分之间的调用方向**：通用代码（`Core/` / `Commands/`）**不得引用**
`Project/` 内的类型（否则去掉 Project/ 的工程编译不过）；反向无限制——客制化代码可以
随便引用通用类型，也可以经 §5.3.1 的反射约定被通用代码发现。打包进包里的内容必须
保持对工程**零编译依赖**，这一点不因客制化目录的存在而放宽。

---

## 5.4 ADB logcat（本体在独立工具，本工具只提供 `adb.*` 适配指令）

ADB 抓取在**完全独立的第二个工具** `Aketsuki_AdbDebugger`（目录 `Assets/Editor/AdbDebugger/`）里，
与本工具**零依赖**：独立 asmdef（`references: []`，物理上引用不到本工具）、独立窗口与菜单、
独立 `.unitypackage`。**它自己不带 MCP、不带端口、不带桥**——AI 侧入口就是本工具的这五条指令：

| 指令 | 用途 |
| --- | --- |
| `adb.devices` | 现场跑 `adb devices -l`（`refresh:false` 读缓存） |
| `adb.logcat.start` | 开始抓，可顺手改 `serial` / `tag` / `level` / `backfill` |
| `adb.logcat.stop` | 停止（缓冲里的日志不丢） |
| `adb.logcat.status` | 状态、设备、各项计数、`notice` / `lastError` |
| `adb.logcat.read` | 取走缓冲里的日志（**取走即删**，`max` 默认 200 / 上限 2000） |

实现位置 `Commands/Adb/`，**里面没有一行 ADB 逻辑**：`AdbBridgeAdapter` 只声明"我要调谁"
（一个 `OptionalDependency`：类型全名 + 方法名 + 签名 + 装包提示），
`AdbCommandBase` 把它的可用性接到注册表上；调通后把 `AdbExternalApi.Invoke(string, IDictionary<string,string>)`
返回的 JSON 交给 `JsonValue.Parse`，再作为指令 `Data` 结构化返回。

**为什么必须是反射**：本工具跑在预定义程序集（没有 asmdef），ADB 是独立 asmdef。直接引用会让
"没装 ADB 就编译失败"，连带整个指令系统不能用。反射把它降级成运行时依赖。

**没装时这五条根本不注册**（机制见 §5.5）：

- `/v1/commands`、控制台窗口、MCP 工具列表里**都没有** `unity_adb_devices` —— 列表里挂一个必然失败的工具，
  比它不出现更误导人；
- 启动时控制台留一条汇总日志，说明少的是哪个包、装完在哪；
- 硬调 `adb.devices` 也不是干巴巴的"未注册的指令 ID"，而是
  `指令 'adb.devices' 当前不可用，已从指令列表里剔除：<装什么、装完在哪>`；
- 装了 → 自动出现 MCP 工具 `unity_adb_devices` / `unity_adb_logcat_start` …（服务端按已注册指令生成，桥不用改）。

参数、输出形态、堆栈合并规则、已知边界，都在 `Assets/Editor/AdbDebugger/README.md`。

---

## 5.5 可选插件（`ICommandAvailability` + `OptionalDependency`）

指令系统里有一类指令只是**适配层**：本体在可以单独安装、也可以完全不装的包里
（目前是 `adb.*` → 「ADB 调试台」；以后可能是录屏、真机截图、Profiler 采样之类）。

### 5.5.1 两条规则

| | 协议 | 工具 |
| --- | --- | --- |
| 类型 | `Core/ICommandAvailability.cs` | `Core/OptionalDependency.cs` |
| 谁用 | 注册表 | 适配层自己 |
| 作用 | 注册期问一次"这条能用吗"，不可用就**不注册** | 反射调外部程序集，封装 `Type.GetType` / `GetMethod` / 异常包装 / 缓存 |
| 必须用吗 | 想剔除就必须实现 | 可用可不用（判定逻辑不一定来自反射） |

**为什么必须在**注册期**判定，而不是执行期报错**：注册表是唯一事实来源。
只要不进 `CommandRegistry.All`，`/v1/commands`、编辑器控制台窗口、`unity_mcp_server.py` 生成的 MCP 工具列表
就自动一致——不需要在四个出口各写一遍过滤，也不会出现"某处的列表和实际能力对不上"。

**判定必须便宜且无副作用**：每次程序集扫描（域重载后各一次）都会调用，实现里只该做
"类型在不在""文件存在不存在"这类检查，不要跑进程、不要读大文件。

### 5.5.2 加一个同类插件：三步

```csharp
// ① 适配层：声明"调谁"（就这一个字段，反射样板都在 OptionalDependency 里）
internal static class FooBridge
{
    internal static readonly OptionalDependency Plugin = OptionalDependency.Static(
        "Foo.BarApi",                    // 类型全名（不含程序集）
        "Foo.Bar.Editor",                // 程序集名（不含 .dll）
        "Invoke",                        // 静态方法名
        new[] { typeof(string) },        // 参数签名
        "本体要另装「Foo 面板」那个包；装好后菜单在 Tools / Foo。");   // 装什么、装完在哪

    internal static CommandResult Run(string verb) { /* TryInvoke + 解析返回值 */ }
}

// ② 基类：把插件的可用性接到注册表上
public abstract class FooCommandBase : OptionalDependencyCommand
{
    protected override OptionalDependency Dependency => FooBridge.Plugin;
}

// ③ 指令：只写业务分发
[Command("foo.run", Description = "…", EditorOnly = true)]
public sealed class FooRunCommand : FooCommandBase
{
    public override CommandResult Execute(CommandContext context) => FooBridge.Run("run");
}
```

不需要改 `CommandRegistry`、`CommandHttpServer`、`unity_mcp_server.py`：注册表会自动剔除/注册，
HTTP 与 MCP 侧按已注册指令生成。

### 5.5.3 边界

- **一次域重载判一次**。装包 → Unity 重新编译 → 域重载 → 重新扫描，指令自动出现，不用重启编辑器。
- 判定本身抛异常时**按不可用处理**（连"能不能用"都问不出来的指令，放进去只会在执行期炸同一个异常），
  原因会写成 `可用性判定失败（类型名）：…`。
- 剔除记录只用于日志与报错文案（`CommandRegistry.Skipped` / `SkipReason`），**不要拿它拼指令列表**。
- 插件版本过旧（类型在、方法签名对不上）同样算不可用，`OptionalDependency` 会指出缺哪个签名。


## 5.6 敏感操作确认（`RequiresConsent` + 全权委托）

目标：**AI 不能自作主张改动用户的"现场"**。

进/出 Play、切换场景这三件事，一旦被误调，用户手上的工作会直接消失，且没有任何撤销手段。
所以它们默认要人点一次「允许」；嫌烦就在控制台开「全权委托」，之后直接放行。

### 三道摆放

| 位置 | 作用 |
| --- | --- |
| `[Command(..., RequiresConsent = true, ConsentMessage = "...")]` | 声明这条指令是敏感操作，并给出"会发生什么"的一句话 |
| `ConsentGate`（`Core/ConsentGate.cs`） | 在 `CommandRunner.ExecuteEntry` 里统一拦：未开全权委托就登记请求 + 弹窗，**不执行** |
| 控制台「敏感操作确认」区 | 「全权委托」开关 + 确认超时（默认 30s，最小 5s），按工程隔离 |

`ConsentMessage` 要写清后果（"退出 Play 模式：运行中的游戏会立即结束……"），
别只写指令描述 —— 人判断要不要点是靠这句话。

### 为什么曾经是异步的（`EditorWindow.ShowModal()` 实测卡死）

第一版用 `EditorWindow.ShowModal()` 同步等人点，结果**把编辑器彻底卡死**：

1. 模态循环期间 `EditorApplication.update` **不再触发**；
2. 自定义窗的 `OnGUI` 也不会主动重绘；
3. 倒计时同时依赖这两个源 → 两个都死 → **超时永远不走**；
4. 指令和主线程一起僵住，HTTP 队列堆积，`/v1/status` 还能返回但任何指令都不执行。

实测：发一条 `editor.stop`，卡了 180 秒仍未超时，只能人工点掉窗口。
旧版 `scene.open` 所谓"30s 超时"因此从未真正生效过——用户点得快，没撞上而已。

### 2026-11-03 起：确认框改「真模态」（IMPR-010）

**为什么改**：中间那版用的是非模态 `ShowUtility()` 浮窗，反馈太弱 —— 会被别的 Unity 窗口压住、
不抢焦点、没有声音，Console 里那条 warning 也可能被折叠。结果是人**根本没看见窗口**，
30 秒后静默按拒绝。2026-11-02 在 `MyUnityProject` 连踩两次：AI 等到 `expired`，
用户说"可能是弹窗弹了，但我没看到"。

**现在**：`ConsentModalPrompt` 用 `EditorUtility.DisplayDialog` 弹**编辑器级模态框**，
必然抢焦点，人必须点一下才走。好处是"绝不可能被忽略"，代价是**阻塞主线程**（这是接受的：
HTTP 早已返回 `pending`，客户端不依赖编辑器同步响应）。

三件配套（改这块时别删）：

| 配套 | 原因 |
| --- | --- |
| **停表** `ConsentGate.PauseCountdown` | 模态期间 `EditorApplication.update` 不推进，`ExpireOverdue` 也不跑；窗口关掉后把这段时长补回 deadline，否则人刚看完就被判超时，排队中的记录也会被别人的思考时间吃掉 |
| **`/v1/status` 的 `consent.modalOpen`** | 主线程停在对话框上时 `pump.stale` 会变 true，`pump.note` 据此说明"这是预期的等待、点掉就好"，避免被误判成编辑器死了 |
| **逐条排队** | 一次弹一条（队列头），点完下一帧再弹下一条；一批里出现多条敏感指令极罕见（门禁在第一条处就中止整批），不值得为它做列表视图 |

**行为差异（重要）**：真模态**没有超时**——对话框不点就一直等（主线程阻塞）。
`consent.fetch` 在模态期间会返回 `countdownPaused: true` 且 `remainingSeconds` 报满值，
别把它当成"还没开始倒计时"。`-batchmode` 下没有可交互界面，仍走原来的非模态窗 + 超时自动拒绝。

**为什么不在 `update` 回调里直接开模态**：先跳到 `delayCall`，避免在 Unity 遍历更新列表时
进入嵌套模态循环。

现在的语义（两段式）：

```jsonc
// ① 下发敏感指令 → 立即返回"待确认"，批次中止，编辑器不阻塞（对话框随后弹在编辑器上）
{ "id": "editor.play" }
// → 跳过：已弹出模态确认框，等待人工点「允许」
//   data.consentId = "c1005130120ae"

// ② 人点完 允许/拒绝 之后，查结果
{ "id": "consent.fetch", "params": { "id": "c1005130120ae" } }
// → data.state: pending | allowed | rejected | expired | failed
```

要点：

- **指令不会被自动重放**：人点「允许」后由确认框单独执行那一条，
  原来那一批的其余指令已经中止，AI 要重新规划后续步骤。
- **`consent.fetch` 返回成功 ≠ 那条指令执行成功**：成功只代表"查到了记录"，
  结论看 `data.state` 与 `data.resultMessage`。
- **记录会落盘**：`<指令目录>/consent-results.json`。因为允许 `editor.play` 后立刻域重载，
  内存里的静态列表会被清空；落盘后 `ConsentGate` 启动时重新加载，AI 才查得到"到底执行了没有"。
  Pending 项不落盘（其上下文本来就不能跨域重载恢复）。
- **`/v1/status` 有 `consent` 块**：`fullDelegation` / `timeoutSeconds` / `pendingCount` / `modalOpen`，
  客户端据此解释"指令为什么没执行"。

> `PermissionWindow.cs`（旧的自定义模态许可窗）已删除。它正是上表那个卡死的来源，
> 留着只会有人再调一次。交互场景走 `ConsentGate` + `ConsentModalPrompt`，
> `ConsentWindow` 只剩批处理兜底这一条路。

### 加一条新的敏感指令

打一个标记就够，不需要改任何门禁代码：

```csharp
[Command("scene.saveAll", EditorOnly = true,
    RequiresConsent = true,
    ConsentMessage = "保存所有打开的场景（会写盘，覆盖未保存的改动）")]
```

---

## 5.7 进 Play 前的内存水位检查（`PlayModeMemoryGuard`）

连续跑了十几个小时的编辑器，工作集能涨到几十 GB。此时进 Play 会弹 Unity 原生 OOM 框，
后果远不止"指令失败"：编辑器卡在弹框上、`.http-info` 消失、HTTP 服务没了、MCP 全部工具失联，
**只能人工重启**。所以进 Play 之前先采样一次水位。

| 档位 | 条件 | 结果 |
| --- | --- | --- |
| 提示（`level=warn`） | 工作集 > 16 GB，或系统可用 < 8 GB，或已运行 > 8 h | 照常进 Play，`data.memory` 带回采样 |
| 拒绝（`level=block`） | 工作集 > 24 GB，或系统可用 < 4 GB | **指令失败**并说明代价；`force:true` 放行并回 `memoryNotice` |

**这五个阈值可在控制台「进 Play 前的内存水位检查」里改**（按机器存，不按工程——它们是机器属性）：
工作集提示/拒绝档、系统可用提示/拒绝档、已运行时长提示档，**填 0 表示关掉该条判据**
（小内存机器上 16 GB 的提示档几乎永不触发，可以直接关掉或调低）。
判定每次实时读，改完下一次执行即生效，不需要重启编辑器。

- **只作用于指令路径**：检查写在 `editor.play` / `runtime.play` 的处理逻辑里，
  编辑器自己的 Play 按钮、菜单、快捷键一条都不碰。
- `editor.state` 的 `memory` 块可以随时查水位与阈值，不必等 `editor.play` 拒绝才知道。

> **踩过的坑**：`Process.GetCurrentProcess().WorkingSet64` 在部分 Unity 编辑器上**返回 0**
> （同一个对象的 `StartTime` 却正常），只看它这道检查会形同虚设。
> 现在先走 PSAPI 的 `GetProcessMemoryInfo`，取不到才退回 `WorkingSet64`，最后兜 `GC.GetTotalMemory`。
> 别把它改回只读 `WorkingSet64`。

---

## 5.8 动画资产（`animator.*`）：状态机装配

补这块的起因：把一个面板从 `MonoBehaviour` 换成项目标准基类（要 Animator 上四个 Trigger +
五个状态 + `Exit` 末帧把 `CanvasGroup` 拉到 0）时，**指令集里一条都做不到**——
`Animator` 只能当普通组件读写（`component.setField` 换 `m_Controller` 正常），
但没有任何指令能创建或编辑 `AnimatorController` / `AnimationClip` 本身。
最后的解法是"撞"：全工程扫带 `OnEnter`/`OnExit` 的 controller，找到一个 clip 绑定路径恰好和
自己的子节点同名的，再把子节点改名去凑 —— 纯属巧合，换个面板就没退路。

为什么不手写 `.controller` YAML：它靠一堆 `fileID` 互相引用（StateMachine ↔ State ↔ Transition ↔
Condition），还要和 `m_DefaultState` / `m_AnyStateTransitions` / 每个 State 的 `m_Transitions` 四方对齐。
错一个 fileID **不报错**，表现只是"controller 打开是空的"或"过渡永远不触发"——
和后文"控制台诊断"里那些静默失效一样难查。走编辑器 API，交叉引用由 Unity 自己维护。

**范围：只做状态机装配，不做 clip 曲线写入。** `AnimationUtility.SetEditorCurve` 的 binding
（`type` / `propertyName` / `path` 三元组）写错同样是静默不生效，需要单独的验证面；
当前工程里能复用的现成 clip 足够用，等真有需求再单开一条。

### 两个实测出来的坑（改代码前先读）

1. **`CreateAnimatorControllerAtPath` 建出来的层 `m_DefaultWeight` 是 0**（2026-11-19 实测，2022.3）。
   权重 0 的层等于不参与混合：动画看起来"完全没生效"，控制台一个字都不报。
   `animator.controller.create` 因此**无条件**把首层权重写成 `weight`（默认 1）——
   这段不要优化成"值不同才写"，上一版就是那么写的，结果默认值恰好是 1，短路后照样留下 0。
2. **Trigger 是可以做过渡条件的**，且模式恒为 `If`。所以别按"Trigger 不能当条件"去校验——
   那会把最常用的 `Empty --OnEnter--> Enter` 直接拦死。反过来 Bool 只能 `If` / `IfNot`，
   Float / Int 只能比较类（`Greater` / `Less` / `Equals` / `NotEqual`），写反了 Unity 也是静默不触发，
   所以指令在创建过渡**之前**就校验，不合法直接失败、不留半条过渡。

### `hasExitTime` 为什么默认 false

Unity 新建过渡默认 `hasExitTime = true`：条件满足了还得等当前动画播到 `exitTime` 才切。
对"trigger 一到就切"这类需求，表现就是"加了 trigger 却没反应"，而这正是这套指令要消灭的坑。
所以本指令口径是**条件满足即切换**，要等动画播完请显式传 `hasExitTime:true`（配 `exitTime` / `duration`）。

### 已知边界

- `AnyState → Exit` 不支持：`AnimatorStateMachine.AddAnyStateTransition` 只接受具体状态，
  没有通向 `Exit` 的重载。要"任何状态都能收尾"，给需要收尾的状态各加一条 `状态 → Exit`，
  或统一进一个 `Exit` 状态。
- `Entry → 状态` 的过渡**没有条件**（Unity 模型如此），传了 `conditions` 会 warning 并忽略。
- 只处理**层内的顶层状态**与顶层状态机：嵌套子状态机（`ChildAnimatorStateMachine`）里的状态
  读写不到，`controller.get` 只回报 `subStateMachineCount`。
- 不新建 `AnimationClip`：`state.add` 的 `motion` 只接受工程内已有的 `.anim`，找不到直接报错。
- `controller.create` 的 `addressable` 默认 **false**（要注册才传 true）。工程的传统做法就是
  "controller 不单独进 Addressable、跟着引用它的 prefab 走"，所以这里刻意不跟 `ui.savePrefab`
  的"默认注册"对齐——每建一个 controller 就改一次 Addressables settings 属于噪音。
  2026-11-19 已确认这条口径（同批确认：`hasExitTime` 默认 false 照旧、`AnyState → Exit` 维持不支持）。

---

## 6. 自动激活机制（重点：低开销）

`Editor/CommandAutoRunner.cs` 用 `[InitializeOnLoad]` 自动启动，只做一件事——指令注册：

1. **注册**：只在程序集重载时执行一次，使用 Unity 的 `TypeCache`（内部有缓存，不需要全量反射遍历程序集），并做一次 `ScanAssemblies` 兜底。
2. **执行**：全部由控制台窗口或菜单**手动触发**，没有常驻监听、没有轮询、没有后台线程，空闲时零开销。
   > ADB logcat 曾是这个例外，**现已拆出为独立工具**（见 §5.4）：它的 stdout 读取线程与每帧出队
   > 都在 `Assets/Editor/AdbDebugger/` 里，本工具打开时不产生任何后台线程。

> 旧的「文件状态监听」（`FileSystemWatcher` + 去抖 + 去重）**已被移除**；现在下发指令改走
> **HTTP 指令服务**，不再有"保存文件即自动执行"。需要批量执行目录里的 `.json` 时，用控制台窗口的 **扫描目录**。

其它入口：

- 菜单 **Tools / 指令系统 / 执行指令文件...**：手动选文件执行；
- 菜单 **Tools / 指令系统 / 打开指令目录**：打开默认指令目录；
- 菜单 **Tools / 指令系统 / 重新扫描指令类**：新增指令类后强制重新扫描；
- 控制台窗口的 **扫描目录**：执行目录下所有未归档的 `.json`。

> 已移除运行期（打包后）启动钩子：原先会在 `AfterSceneLoad` 检查 `StreamingAssets/commands/startup.json`，
> 与"编辑器专用、不进包"的约束冲突，现已删除。

---

## 7. 运行器行为

| 行为 | 说明 |
| --- | --- |
| 未知 ID | 记为 `UnknownCommand` 失败，不会中断其它指令的注册 |
| 指令抛异常 | 被捕获，记为失败，日志输出完整堆栈摘要 |
| `StopOnError`（默认 true） | 失败后中止后续指令，剩余指令标记为"因前序指令失败而中止" |
| `DryRun` | 只记录将要执行的指令，不产生副作用 |
| 嵌套 | `batch` / `file.run` 最多 8 层，且 `file.run` 有循环引用检测 |
| 未知参数 | **不改行为、只警告**：参数传了但指令没读、`usage` 里也没声明时，回一条"未知参数：root, depth（本指令可用：target, maxDepth）"。落在响应顶层 `warnings[]` 与 `records[].warnings`，结论行也会带"另有 N 条警告"。刻意不抛异常——多塞 `note` 这类上下文字段的老调用方不该因此失败 |
| Prefab 写指令的批次会话 | 同一批次（一次请求 / 一个 `batch`）内对**同一个 Prefab** 的多条写指令共用一份 `LoadPrefabContents` 结果：每条成功后提交一次（`SaveAsPrefabAsset`），批次结束统一 `Unload`（`PrefabEditSession`，BUG-018）。指令失败即丢弃会话——该条指令改到一半的节点不会跟着落盘，磁盘停在上一条成功指令的状态。收益：① 不会再出现"后一条重新从磁盘加载 → 整文件写回时把前一条的新节点写没"（返回全是 `ok:true`，只有 `git diff` 看得出来）；② 60 条同 prefab 指令从 60 次加载降到 1 次。`prefab.tree` / `component.get` 在批次内读的是会话里的内存态，不是磁盘旧值。若该 Prefab 正开在 Prefab 编辑模式，写指令结果里会带 warning（Stage 的 Auto Save 会用旧副本覆盖资产） |
| 报告 | `CommandRunReport` 提供 成功/失败/跳过 计数、逐条记录与耗时 |

---

## 8. 验证状态

> ⚠️ **离线编译检查已退役（2026-10-19 删除）**：原 `.verify/` 离线编译工程已移除。现改用**运行中的 Unity + HTTP 指令 `asset.compile`** 做真实全量编译验证——经 `unity-cmd` 技能 `python scripts/send.py send '{"id":"asset.compile"}' --json` 触发，再用 `/v1/status` 的 `compiling` 字段轮询结果。该方式覆盖整个工程（而非仅 `ExternalCommandSystem/Editor`），本次即借此抓出 `DemoScript/Managers/FacilityManager/RoadLogic.cs` 的缺分号编译错误。

重构后按**依赖关系**拆分（不再按目录名，因为现在全在 `Editor/` 下）：

- **core**（26 个文件：Json + Core + 通用指令 + HTTP 协议层，只依赖 `UnityEngine.CoreModule`）：0 错误 0 警告；
- **editor**（core + CommandAutoRunner / CommandHttpServer / 窗口 / 设置 / `asset.*` 指令，引用完整 `UnityEngine.dll` + `UnityEditor.dll`，定义 `UNITY_EDITOR`）：0 错误 0 警告；
- **ui**（core + `ui.*` 指令，单独建工程：因为 `UnityEditor.dll` 要的是程序集名 `UnityEngine`，而 `UnityEngine.UI.dll` 依赖的是 `CoreModule` / `UIModule` / `TextRenderingModule`，两者不能混在同一工程里）：0 错误 0 警告；
- **guardcheck**（只编译 `EditorOnlyGuard.cs`，且**故意**不定义 `UNITY_EDITOR` / `COMMANDSYSTEM_VERIFY`）：预期失败，实测报 `CS1029`，证明打包保险真的会拦住；
- **tests**：163 项行为测试全部通过，覆盖 JSON 解析（注释/转义/科学计数/异常定位）、序列化往返、对象映射（含 Vector3）、注册表扫描与去重、三种文件格式读取、执行流程（未知指令/异常/禁用/失败中止/空跑/嵌套/循环引用）、文件读写指令、路径解析（默认指令目录 / `@ws/` 前缀 / 绝对路径 / 基准目录优先），并校验默认指令目录下每个示例 json 都能被正确解析；
  另外新增三组回归测试：
  - **轮盘菜单几何**：直接解析 `ui_round_menu.json`，校验 8 个槽位的极坐标角度为 `22.5+45k`、半径 465、槽位→切图映射正确、图标外缘与轮盘外径吻合（容差 20px）、引用的切图在源目录或工程内存在、TMP 字体资源存在、源目录 PNG 数量与记录的切图尺寸未漂移；
  - **父节点引用可解析**：扫描默认指令目录下所有示例，要求每条 `parent` / `canvas` 要么是 `type:` 之类的类型查找、带路径，要么能在同一文件里找到对应的创建指令（`ui.canvas` 的 `name` 不算，因为复用时它不生效）——专门盯"按名字找画布"这类必现故障；
  - **HTTP 协议层**：用假 `IHttpEnvironment` 直接驱动 `HttpProtocol.Handle`，校验四个端点的响应结构、令牌门禁（缺/错/空三种情况）、方法校验（405）、未知路径 404 并列出手动端点、execute 的空 body / 坏 JSON / dryRun query / 编译中 503 / 超大 body 413，以及报告序列化的字段完整性与 data 兜底。

> 注：`Application.dataPath` 是 Unity 内部调用（ECall），脱离 Unity 宿主时"包含它的方法"连 JIT 都过不去。
> 因此 `CommandPathUtil` 把该调用单独隔离进 `ReadUnityDataPath()`，并留出 `RootOverride` 注入点供离线测试使用。

注意：UI 指令中 `#if UNITY_EDITOR` 分支内的几行（Undo 注册、MarkSceneDirty、Selection）未包含在离线编译中，属于标准 UnityEditor API 用法。

### 8.1 Skill 客户端验证

`skills/unity-cmd/scripts/send.py` 是纯标准库客户端（与离线编译检查无关，仍保留可用），其端到端行为用本地 mock 服务端验证，覆盖：

- 信息文件读取、令牌头、四个子命令的退出码与输出排版
- 成功下发 / dry-run / `--json` 原始输出 / 业务失败（退出码 1 且失败条目被标出）
- 坏 JSON（400 + 行列号）、错令牌（401）、503 与 `--wait-busy` 自动轮询等待
- 服务未启动时的提示（引导去菜单开启，而不是报一堆连接错误）

`CommandHttpServer.cs` 本身依赖 `UnityEditor` 与 `System.Net`，无法离线编译验证，
需要在 Unity 里编译确认；它的可测部分（路由、鉴权、响应构造）已全部前移到 `HttpProtocol.cs`。

---

## 9. MCP 集成与打包分发

本包除了 HTTP 指令桥，还自带一个 **MCP（Model Context Protocol）服务器**，
让 AI Agent 以标准工具调用的方式驱动 Unity，不必再拼 HTTP 请求。

### 9.1 为什么是"Python stdio 桥"

MCP 的 HTTP 传输要求在客户端配置里**写死一个 URL**，而本系统的核心价值是
「端口避让 + 多工程共存」，写死端口就退化成抢端口。因此 MCP 一侧采用
**stdio 桥**（`McpBridge/unity_mcp_server.py`）：

```
MCP 客户端 ──stdio(JSON-RPC)──> unity_mcp_server.py ──HTTP──> Unity 指令服务
                                        ↑
                              复用 send.py 的端点发现
                              （.http-info.<hash> / 身份自证 / 端口扫描兜底）
```

桥进程内部 `import send`，发现逻辑与 CLI 完全同一份代码，不重复实现。
**Unity 服务端零改动**——它仍然只提供原来那 5 个 HTTP 端点。

### 9.2 包内容

```
Assets/Editor/ExternalCommandSystem/
├── README.md                  本文
├── McpBridge/                 ← MCP 桥（Unity 不会编译/执行它们，只作为资产携带）
│   ├── send.py                CLI 客户端（也是桥的依赖）
│   ├── unity_mcp_server.py    stdio MCP 服务器
│   └── SKILL.md               Agent 使用说明
└── ...                        C# 服务端（其余文件）
```

> `.py` 在 Unity 里会显示为灰底的未知资产（`DefaultAsset`），这是正常的：
> 它们只需要被复制到磁盘上的运行位置，不需要 Unity 导入。

### 9.3 安装到新工程

导入本包后，菜单栏会出现：

| 菜单 | 作用 |
| --- | --- |
| `Tools / 指令系统 / MCP / ① 安装桥到本工程` | 复制脚本 + 注册 MCP 配置（一步到位） |
| `② 查看将要写入的 MCP 配置` | 只打印，不写盘 |
| `③ 只写入 MCP 配置（不复制脚本）` | 脚本已手动放好时用 |
| `④ 从 MCP 配置中移除` | 摘掉 `unity-cmd` 条目（其它服务保留） |
| `⑤ 卸载本工程的桥文件` | 删除本工程的桥目录 |

安装器做的事：

1. 把 `McpBridge/*.py` 复制到 `<工程根>/.workbuddy/skills/unity-cmd/scripts/`；
   `SKILL.md` 复制到 `.workbuddy/skills/unity-cmd/`。
2. 把启动项合并进 `~/.workbuddy/mcp.json`（**保留文件里其它 MCP 服务**，写前自动备份为 `.bak.<时间戳>`）。
3. 弹窗提示你去连接器管理页点「信任」——**这一步必须手动做**，安装器无法代劳。

生成的条目形如：

```json
{
  "mcpServers": {
    "unity-cmd": {
      "command": "<Python 解释器绝对路径>",
      "args": [
        "<工程根>/.workbuddy/skills/unity-cmd/scripts/unity_mcp_server.py",
        "--tool-mode", "meta"
      ],
      "env": { "PYTHONIOENCODING": "utf-8", "PYTHONUTF8": "1" }
    }
  }
}
```

**注意这里没有 `--project-root`**，这是刻意的：桥能跨工程发现，一条 server 管本机所有工程。
写入时还会顺手清掉上一代按工程派生的 `unity-cmd-<工程名>` 条目——它们各自拉起一个进程、
各自把几十个工具铺进客户端上下文，留着只会让成本翻倍。

Python 解释器按以下顺序选取：`EditorPrefs` 里的 `CivilRev.CommandSystem.McpPython` →
WorkBuddy 托管的 `~/.workbuddy/binaries/python/versions/*/python.exe` → PATH 上的 `python`。
想换解释器就设那个 `EditorPrefs` 键。

### 9.4 工具集与折叠模式

`--tool-mode` 三档（也可用环境变量 `UNITY_MCP_TOOL_MODE`，命令行优先）：

| 模式 | 工具数 | `tools/list` 体积 | 说明 |
| --- | --- | --- | --- |
| `meta`（默认） | 6 | ~3.3k 字符 ≈ 1.7k token | 元工具 only，靠 `unity_list_commands` 按需查 |
| `group` | ~21 | ~11k 字符 | 按指令 ID 前缀折叠成 `unity_<域>`，`action` 用 enum |
| `full` | 全部（70+） | ~30k 字符 | 一条指令一个工具，旧行为 |

为什么默认改成 `meta`：75 条指令全量铺开是 29k 字符 ≈ 1 万 token，**每个工程各一条 server 时
这份成本还要乘 N**。上一代 5 条 server 的实测常驻成本接近 5 万 token，且工具选择准确率随数量下降。
折叠后固定成本降到 ~1.7k token，代价只是首次用某个域时多一次 `unity_list_commands`。

元工具：`unity_status` / `unity_targets` / `unity_execute` / `unity_list_commands` /
`unity_cancel` / `unity_compile_and_wait`。除 `unity_targets` 外都接受 `target` 参数
（工程名 / 工程根 / `.http-info` 绝对路径），省略时自动选唯一活工程，多工程并存则要求指明。

`full` 模式下 `tools/list` 时会拉 `/v1/commands`，把**每条指令动态映射成一个工具**
（`asset.compile` → `unity_asset_compile`，schema 由 `usage` 解析生成）。
所以**新增一条 `[Command]` 指令，MCP 就自动多一个工具，桥不用改**。

### 9.4.1 跨工程发现（全局目标索引）

`.http-info` 是按工作区分散存放的，桥只能看自己那个工作区——这正是"必须每工程配一条 server"
的根因。现在 Unity 侧会把同一份信息额外写一份到固定目录：

```
Windows  %LOCALAPPDATA%\Aketsuki\UnityMcp\targets\<projectHash>.json
macOS    ~/Library/Application Support/Aketsuki/UnityMcp/targets/
Linux    $XDG_DATA_HOME/Aketsuki/UnityMcp/targets/（默认 ~/.local/share）
```

C# 在 `GlobalTargetRegistry.DirectoryPath`，Python 在 `send.py:global_targets_dir()`
——**两端口径必须一致**，改一端要同时改另一端。

条目内容与 `.http-info` 同构。桥启动时扫这个目录，`probe` 判活（连不上就当它不存在），
所以残留条目不会造成误连。服务停止时 `DeleteInfoFile` 会撤掉自己的条目。

### 9.5 打包（维护者用）

```bash
python Tools/build_unitypackage.py                 # 输出到 Tools/UnityPackage/
python Tools/build_unitypackage.py -o D:/tmp/x.unitypackage
```

打包器把 C# 目录 + `McpBridge` 脚本一并收进 `.unitypackage`（tar.gz 格式），
GUID 取自现有 `.meta`；新增的 `.py`/`.md` 会生成新 GUID 与 `DefaultImporter` 的 meta。

### 9.6 移植注意

- **命名空间**是 `Aketsuki.UnityMcp`（编辑器扩展 `Aketsuki.UnityMcp.Editor`），程序集名
  `Aketsuki.UnityMcp.Editor`（`Editor/Aketsuki.UnityMcp.Editor.asmdef`），包名 `com.aketsuki.unity-mcp`。
- **`EditorPrefs` / `SessionState` 的键前缀仍是 `CivilRev.CommandSystem.`**，这是**故意的**：
  键名是磁盘上的存储契约，跟着命名空间改会让所有工程已有的端口、令牌、开关一次性失效。
  看到旧名不要"顺手统一"。
- **信息文件目录**规则两端必须一致：`<工程根>/.workbuddy/UnityEditCommand/.http-info.<hash>`，
  其中 hash 是「工程路径规范化 → 分隔符统一为 `/` → 小写 → SHA1 前 4 字节」。
  C# 在 `CommandHttpServer.ComputeProjectHash`，Python 在 `send.py:project_hash`。
  **改一端必须同时改另一端**，否则"怎么都连不上"。
- 若工程根的上层目录也含 `.workbuddy`，工作区根取上层（多工程共用一个工作区时的行为）；
  否则工作区根就是工程根。`send.py:workspace_root_for` 复刻了这条规则。
- Python 侧只用标准库（`urllib` / `json` / `hashlib` / `threading`），无需 `pip install`。

---

## 10. AI 编辑反馈闭环

这一节解决的问题：**AI 改完 `.cs` 之后，怎么知道编译过没过。**

### 10.1 为什么必须专门做

Unity 编译是异步的，而且**编译失败时编辑器同样会回到"空闲"状态**。
如果调用方只看 `compiling` 变回 `false` 就认为成功，会漏掉编译失败——
后续所有指令都跑在旧程序集上，行为与代码不符，排查方向会完全跑偏。

真实缺陷记录：2026-10-20 之前的 `unity_compile_and_wait` 就只等空闲、不读结果，
AI 拿到的是"编译已完成"，实际编译早已失败。

### 10.2 实现

| 组件 | 作用 |
| --- | --- |
| `CommandCompileMonitor` | 订阅 `CompilationPipeline.compilationStarted` / `assemblyCompilationFinished` / `compilationFinished`，把结构化消息留下来 |
| `CommandConsoleBuffer` | 环形缓冲（400 条），订阅 `Application.logMessageReceivedThreaded`，供读运行时异常 |
| `asset.compileReport` 指令 | 返回最近一次编译的完整结果（assembly / file / line / column / message） |
| `console.read` 指令 | 返回最近的编辑器/运行时日志，支持 `type` / `contains` / `clear` |
| `/v1/status` 的 `lastCompile` | 编译结果摘要（ok / errorCount / warningCount / durationMs / requestedUtc / rejectedReason） |

`requestedUtc` / `rejectedReason` 是为 DOC-001 加的：Play 模式下的 `asset.compile` 会被拒，
此时没有任何编译发生，`finishedUtc` 仍是**上一次**的时间戳，唯一的新信号就是这两个字段
（`rejectedReason` 非空 = 最近一次请求被挡回来了）。

> BUG-004：这两个字段原本只进 `data`，`asset.compileReport` 的**摘要行**仍按 `finished` / `ok`
> 二元判断，于是"上一次成功过 + 这次被拒"会被念成「最近一次编译成功」，闭环直接被骗过去。
> 现在摘要的判定顺序是 **先看 `rejectedReason`**，被拒时明确说「这一次编译请求被拒，代码没有被编译」，
> 再补一句"最近一次真正完成的编译在何时（本地时间）"。真编译一次后该状态自动解除。

### 10.3 关键机制：编译失败不触发域重载

这是整套闭环能成立的前提：

- **编译失败** → Unity 不会重载域 → 已加载的旧 `Assembly-CSharp-Editor` 继续运行 →
  服务活着 → 能正常回答"错在哪"，且静态字段里的错误列表还在。
- **编译成功** → 域重载 → 静态字段清空（那时的结果对 AI 没有价值），
  但摘要会写进 `SessionState`（会话级，编辑器重启才清），所以 `lastCompile` 依然可查。

另有一层兜底：`EditorApplication.update` 里检测"编译中由真变假"，
防止极少数情况下 `compilationFinished` 未触发导致状态卡在"编译中"。

### 10.4 使用

```bash
# CLI：编译 + 等待 + 失败时打印错误，退出码 0/1/2/3/4
python scripts/send.py compile
python scripts/send.py compile --clean --wait 300
```

```json
// 需要明细时
{"commands":[{"id":"asset.compileReport","params":{"includeMessages":true,"limit":50}}]}
{"commands":[{"id":"console.read","params":{"count":30,"type":"error"}}]}
```

MCP 侧对应 `unity_compile_and_wait`（失败时 `isError=true` 并附带错误清单）
与自动生成的 `unity_asset_compileReport` / `unity_console_read`。

> 注意：写完 `.cs` 后 Unity 的 Auto Refresh 可能已经开始编译，此时再调 `asset.compile`
> 会被 503 拒绝。桥里的处理是"检测到已在编译就直接等这次编译"，并对 503 做退避重试。
