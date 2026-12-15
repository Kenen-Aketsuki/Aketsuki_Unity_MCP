using System.Collections.Generic;
using UnityEngine;

namespace Aketsuki.UnityMcp.Editor
{
    /// <summary>
    /// 按名称 / 类型 / 层级路径查找场景节点，返回完整路径与组件清单
    /// <para>
    /// 是 <c>component.setField</c>、<c>gameobject.*</c> 等指令的"眼睛"：
    /// 绑字段前先用它确认目标节点路径，避免盲操作。
    /// 查找规则与 <c>parent</c> 参数完全一致（见 <see cref="SceneQuery"/>），
    /// 支持 <c>"HUD"</c>、<c>"UIRoot/HUD/Canvas"</c>、<c>"type:Canvas#1"</c>、
    /// <c>{"type":"Image","index":2}</c> 等写法，含 inactive 节点。
    /// </para>
    /// <para>
    /// 参数：query（必填）、all（默认 false，返回全部命中而非最佳一个）、maxCount（all 时限制返回条数）
    /// </para>
    /// </summary>
    [Command("gameobject.find", Description = "按名称/类型/路径查找场景节点，返回路径与组件清单",
        Usage = "query: string|object, all: bool, maxCount: int",
        EditorOnly = true)]
    public sealed class FindGameObjectCommand : ICommand
    {
        public CommandResult Execute(CommandContext context)
        {
            var query = context.Args.Require("query");
            var maxCount = context.Args.GetInt("maxCount", 100);

            var all = context.Args.GetBool("all", false);
            if (!all)
            {
                var node = SceneQuery.ResolveTarget(query);
                if (node == null)
                {
                    var notFound = SceneQueryCommandsUtil.NewResult(false);
                    SceneQueryCommandsUtil.AttachScene(notFound);
                    notFound.Set("message",
                        JsonValue.Of($"场景中没有命中 {SceneQueryCommandsUtil.Describe(query)}（当前已加载场景：{SceneQuery.SceneList()}）"));
                    return CommandResult.Ok($"场景中没有命中 {SceneQueryCommandsUtil.Describe(query)}", notFound);
                }

                // 单条返回也要提示歧义，避免用户误以为唯一命中（BUG-1/BUG-3）
                var allMatches = SceneQuery.FindAll(query);
                var ambiguous = allMatches.Count > 1;

                var data = SceneQueryCommandsUtil.NewResult(true);
                SceneQueryCommandsUtil.AttachScene(data);
                data.Set("match", SceneQueryCommandsUtil.NodeToJson(node));
                if (ambiguous)
                {
                    data.Set("ambiguous", JsonValue.Of(true));
                    data.Set("matchCount", JsonValue.Of(allMatches.Count));
                    var alternatives = JsonValue.NewArray();
                    foreach (var alternative in allMatches)
                    {
                        alternatives.Add(SceneQueryCommandsUtil.NodeToJson(alternative));
                    }

                    data.Set("alternatives", alternatives);
                }

                return CommandResult.Ok(
                    $"命中 {SceneQuery.BuildPath(node)}（{SceneQueryCommandsUtil.DescribeComponents(node)}）"
                    + (ambiguous ? $"，但存在 {allMatches.Count} 个同名/同类型节点，请用 match 里的 selectPath 或 instanceId 精确消歧" : string.Empty),
                    data);
            }

            // all:true —— 统一走 FindAll，正确处理 type:X#N 的 #N 剥离（修 BUG-5 两条分支语法不一致）
            var matches = SceneQuery.FindAll(query);

            var truncated = matches.Count > maxCount;
            if (truncated)
            {
                matches = matches.GetRange(0, maxCount);
            }

            var items = JsonValue.NewArray();
            foreach (var match in matches)
            {
                items.Add(SceneQueryCommandsUtil.NodeToJson(match));
            }

            var result = SceneQueryCommandsUtil.NewResult(matches.Count > 0);
            SceneQueryCommandsUtil.AttachScene(result);
            result.Set("count", JsonValue.Of(matches.Count));
            result.Set("truncated", JsonValue.Of(truncated));
            result.Set("matches", items);
            return CommandResult.Ok(
                $"共 {matches.Count} 个命中" + (truncated ? $"（只返回前 {maxCount} 条）" : string.Empty)
                + $"（当前已加载场景：{SceneQuery.SceneList()}）",
                result);
        }
    }

    /// <summary>
    /// 列出某个节点的子树（含每个节点的组件类型与激活状态）
    /// <para>
    /// 不给 target 时列出所有已加载场景的根（含 DontDestroyOnLoad）。
    /// 结果按层级嵌套，每个节点带完整路径，可直接抄给 <c>component.setField</c> 的
    /// target / value 参数使用。
    /// </para>
    /// <para>
    /// 参数：target（可选，默认全部场景根）、maxDepth（默认 -1 不限深，0 表示只列目标自身）、
    /// limit（默认 0 不限，节点预算）、includeComponents（默认 true）、compact（默认 false，改出文本大纲）
    /// </para>
    /// </summary>
    [Command("scene.hierarchy", Description = "列出场景节点子树（含组件类型与激活状态）",
        Usage = "target: string|object, maxDepth: int, limit: int, includeComponents: bool, compact: bool",
        EditorOnly = true)]
    public sealed class SceneHierarchyCommand : ICommand
    {
        public CommandResult Execute(CommandContext context)
        {
            var maxDepth = context.Args.GetInt("maxDepth", -1);
            var limit = context.Args.GetInt("limit", 0);
            var includeComponents = context.Args.GetBool("includeComponents", true);
            var compact = context.Args.GetBool("compact", false);
            // 三个开关默认值都等于旧行为，见 NodeTreeWalker 的类注释
            var walker = new NodeTreeWalker(maxDepth, limit, includeComponents, compact);

            var roots = new List<Transform>();
            var targetSpec = context.Args.Get("target");
            if (targetSpec != null && !targetSpec.IsNull)
            {
                var target = SceneQuery.ResolveTarget(targetSpec);
                if (target == null)
                {
                    throw new CommandArgumentException(context.CommandId, "target",
                        $"找不到节点 {SceneQueryCommandsUtil.Describe(targetSpec)}");
                }

                roots.Add(target);
            }
            else
            {
                roots.AddRange(SceneQuery.SceneRoots());
            }

            var nodes = JsonValue.NewArray();
            var lines = new List<string>();
            foreach (var root in roots)
            {
                if (compact)
                {
                    walker.AppendOutline(root, 0, lines);
                }
                else
                {
                    var node = walker.BuildJson(root, 0);
                    if (node != null)
                    {
                        nodes.Add(node);
                    }
                }
            }

            var result = SceneQueryCommandsUtil.NewResult(walker.Count > 0);
            result.Set("count", JsonValue.Of(walker.Count));
            result.Set("maxDepth", JsonValue.Of(maxDepth));
            result.Set("limit", JsonValue.Of(limit));
            result.Set("includeComponents", JsonValue.Of(includeComponents));
            result.Set("truncated", JsonValue.Of(walker.Truncated));
            if (compact)
            {
                result.Set("compact", JsonValue.Of(true));
                result.Set("outline", JsonValue.Of(string.Join("\n", lines.ToArray())));
                result.Set("outlineLines", JsonValue.Of(lines.Count));
            }
            else
            {
                result.Set("nodes", nodes);
            }

            SceneQueryCommandsUtil.AttachScene(result);

            var message = compact
                ? $"场景层级大纲：{walker.Count} 行（maxDepth={maxDepth}）"
                : $"共 {walker.Count} 个节点（maxDepth={maxDepth}）";
            if (limit > 0)
            {
                message += $"，limit={limit}";
            }

            return CommandResult.Ok(message + walker.TruncatedHint(), result);
        }
    }

    /// <summary>查询类指令共用的节点序列化与描述工具</summary>
    internal static class SceneQueryCommandsUtil
    {
        /// <summary>把查找参数原样描述出来，用于报错与结果文案</summary>
        public static string Describe(JsonValue spec)
        {
            if (spec == null || spec.IsNull)
            {
                return "<null>";
            }

            return spec.IsString ? $"'{spec.AsString()}'" : spec.ToJson(false);
        }

        /// <summary>节点信息（不含 children，由调用方按需补）。含可回喂字段：instanceId / selectPath / siblingIndex / parentPath。</summary>
        public static JsonValue NodeToJson(Transform node)
        {
            return NodeToJson(node, true);
        }

        /// <summary>
        /// 节点信息，可裁剪 <c>components</c>（IMPR-018）。
        /// <para>
        /// <c>includeComponents=false</c> 时 <c>components</c> 里只留 <c>Transform</c> / <c>RectTransform</c>——
        /// 位置/尺寸/锚点是判断"点哪里"的必要信息，而 <c>Button</c> / <c>Image</c> / 业务脚本这些
        /// 在遍历上千个节点的快照里只是噪音：<c>limit=400</c> 的树在 UI 工程上一次能回 730 KB，
        /// 全靠每个节点那份完整组件名数组。
        /// </para>
        /// </summary>
        public static JsonValue NodeToJson(Transform node, bool includeComponents)
        {
            var item = JsonValue.NewObject();
            item.Set("name", JsonValue.Of(node.name));
            item.Set("path", JsonValue.Of(SceneQuery.BuildPath(node)));
            // 可回喂：把本节点唯一选择器直接给出，避免同名兄弟不可回喂（BUG-3）
            item.Set("selectPath", JsonValue.Of(SceneQuery.SelectPath(node)));
            item.Set("instanceId", JsonValue.Of(node.GetInstanceID()));
            item.Set("siblingIndex", JsonValue.Of(node.GetSiblingIndex()));
            item.Set("parentPath", node.parent != null
                ? JsonValue.Of(SceneQuery.BuildPath(node.parent))
                : JsonValue.Null);
            item.Set("activeSelf", JsonValue.Of(node.gameObject.activeSelf));
            item.Set("activeInHierarchy", JsonValue.Of(node.gameObject.activeInHierarchy));
            // GameObject 自身属性（不在任何组件上，读侧与 gameobject.setProperty 的写侧对称）
            item.Set("layer", JsonValue.Of(node.gameObject.layer));
            item.Set("layerName", JsonValue.Of(LayerMask.LayerToName(node.gameObject.layer)));
            item.Set("tag", JsonValue.Of(node.gameObject.tag));
            item.Set("isStatic", JsonValue.Of(node.gameObject.isStatic));

            var components = JsonValue.NewArray();
            foreach (var componentName in ComponentNames(node, includeComponents))
            {
                components.Add(JsonValue.Of(componentName));
            }

            item.Set("components", components);
            // 固定携带：调用方据此知道"这个数组是完整的还是只剩 Transform"，不必靠猜
            item.Set("componentsComplete", JsonValue.Of(includeComponents));
            return item;
        }

        /// <summary>
        /// 组件类型名清单（FEAT-022）。<paramref name="includeAll"/> 为 false 时只留
        /// Transform / RectTransform——<b>位置与尺寸是判断"点哪里"的必要信息</b>，
        /// 而 Button / Image / 业务脚本在几千节点的快照里只是噪音。
        /// <para>
        /// 抽出来是因为 <c>prefab.tree</c> / <c>scene.hierarchy</c> 的 compact 大纲
        /// 也要用同一份口径：JSON 模式说"只剩 Transform"、大纲却列全组件，
        /// 那种不一致比少给信息更难排查。
        /// </para>
        /// </summary>
        public static List<string> ComponentNames(Transform node, bool includeAll)
        {
            var names = new List<string>();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component == null)
                {
                    continue;
                }

                // 裁剪模式下只保留 Transform / RectTransform（RectTransform 是 Transform 的子类，
                // 一次 is 判断同时覆盖 UI 与非 UI 节点）
                if (!includeAll && !(component is Transform))
                {
                    continue;
                }

                names.Add(component.GetType().Name);
            }

            return names;
        }

        public static string DescribeComponents(Transform node)
        {
            var names = new List<string>();
            foreach (var component in node.GetComponents<Component>())
            {
                if (component != null)
                {
                    names.Add(component.GetType().Name);
                }
            }

            return names.Count > 0 ? string.Join("、", names.ToArray()) : "无组件";
        }

        public static JsonValue NewResult(bool found)
        {
            var result = JsonValue.NewObject();
            result.Set("found", JsonValue.Of(found));
            return result;
        }

        /// <summary>在结果里附上当前已加载场景的路径与名称（C4 场景诊断；多场景时取第一个）</summary>
        public static void AttachScene(JsonValue data)
        {
            var paths = SceneQuery.LoadedScenePaths();
            if (paths.Count > 0)
            {
                var path = paths[0];
                data.Set("scenePath", JsonValue.Of(path));
                data.Set("sceneName",
                    JsonValue.Of(string.IsNullOrEmpty(path)
                        ? "(未保存场景)"
                        : System.IO.Path.GetFileNameWithoutExtension(path)));
            }
            else
            {
                data.Set("scenePath", JsonValue.Null);
                data.Set("sceneName", JsonValue.Null);
            }
        }
    }

    /// <summary>
    /// 编辑期节点树快照的共享遍历器（FEAT-022）：<c>scene.hierarchy</c> 与 <c>prefab.tree</c> 共用。
    ///
    /// <para>
    /// 三个开关<b>默认值全部保持旧行为</b>，只加选择、不改默认——老调用方拿到的响应一字不差：
    /// <list type="bullet">
    /// <item><c>limit</c>（0 = 不限）：节点预算，量的是<b>写出的节点数</b>，走满即停并置 <c>truncated</c>。
    /// 防的是响应体爆炸：实测一个 154 节点 / maxDepth=6 的 Prefab 已经 200 KB，
    /// 客户端只能把整份响应落盘成 txt，再让 AI 自己解析——限额就是为了不走到那一步。</item>
    /// <item><c>includeComponents</c>（默认 true）：false 时组件只留 Transform / RectTransform，
    /// 与 <c>runtime.hierarchy</c> 的 IMPR-018 同口径（那份清单里的 <c>componentsComplete</c> 可以自证）。</item>
    /// <item><c>compact</c>（默认 false）：不出 JSON 树，改出缩进文本大纲。
    /// 同一棵树 200 KB → 约 9 KB，代价是丢掉 <c>path</c> / <c>selectPath</c> / <c>instanceId</c>
    /// 这些可回喂字段，需要回喂时要么别用 compact，要么先用 <c>gameobject.find</c> 定位。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// <b>maxDepth 造成的缺节点不算 truncated：</b>那是调用方自己要的深度，
    /// 每个节点的 <c>childCount</c> 已经说明"下面还有东西"。
    /// <c>truncated</c> 只为 limit 置位——把两者混在一面旗子里，调用方就分不清
    /// "我要求只看两层"和"数据被截掉了"。
    /// </para>
    /// </summary>
    internal sealed class NodeTreeWalker
    {
        private readonly int _maxDepth;
        private readonly int _limit;
        private readonly bool _includeComponents;
        private readonly bool _compact;

        private int _written;
        private bool _truncated;

        public NodeTreeWalker(int maxDepth, int limit, bool includeComponents, bool compact)
        {
            _maxDepth = maxDepth;
            // limit <= 0 一律当"不限"：0 / -1 都表达"别拦我"，不引入第三种语义
            _limit = limit > 0 ? limit : 0;
            _includeComponents = includeComponents;
            _compact = compact;
        }

        /// <summary>实际写出的节点数（compact 模式下即行数）</summary>
        public int Count => _written;

        /// <summary>是否因为 limit 走满而少给了节点（maxDepth 造成的缺口不算）</summary>
        public bool Truncated => _truncated;

        /// <summary>挂在节点 JSON 上的补充字段（prefab.tree 用它标"是不是嵌套实例"）</summary>
        public System.Action<JsonValue, Transform> ExtraNodeInfo;

        /// <summary>compact 大纲的行尾补充（prefab.tree 用它标实例根），返回空串表示不标</summary>
        public System.Func<Transform, string> OutlineSuffix;

        /// <summary>构建 JSON 节点树；<paramref name="depth"/> 从 0 起。limit 走满时返回 null（调用方跳过该子节点）</summary>
        public JsonValue BuildJson(Transform node, int depth)
        {
            if (_limit > 0 && _written >= _limit)
            {
                _truncated = true;
                return null;
            }

            _written++;
            var item = SceneQueryCommandsUtil.NodeToJson(node, _includeComponents);
            item.Set("childCount", JsonValue.Of(node.childCount));
            ExtraNodeInfo?.Invoke(item, node);

            var children = JsonValue.NewArray();
            // maxDepth < 0 = 不限深；0 = 只列本节点（固定给空 children，与旧版一致）
            if (_maxDepth < 0 || depth < _maxDepth)
            {
                for (var i = 0; i < node.childCount; i++)
                {
                    var child = BuildJson(node.GetChild(i), depth + 1);
                    if (child != null)
                    {
                        children.Add(child);
                    }
                }
            }

            item.Set("children", children);
            return item;
        }

        /// <summary>追加缩进文本大纲（每节点一行，两空格一级）</summary>
        public void AppendOutline(Transform node, int depth, List<string> lines)
        {
            if (_limit > 0 && _written >= _limit)
            {
                _truncated = true;
                return;
            }

            _written++;
            var line = new string(' ', depth * 2) + node.name;

            var names = SceneQueryCommandsUtil.ComponentNames(node, _includeComponents);
            if (names.Count > 0)
            {
                line += " [" + string.Join(",", names.ToArray()) + "]";
            }

            var suffix = OutlineSuffix != null ? OutlineSuffix(node) : null;
            if (!string.IsNullOrEmpty(suffix))
            {
                line += " " + suffix;
            }

            lines.Add(line);

            if (_maxDepth < 0 || depth < _maxDepth)
            {
                for (var i = 0; i < node.childCount; i++)
                {
                    AppendOutline(node.GetChild(i), depth + 1, lines);
                }
            }
        }

        /// <summary>截断提示：给结论行用，明确"是限额拦的，不是这里没有"</summary>
        public string TruncatedHint()
        {
            return _truncated
                ? $"（已按 limit={_limit} 截断，计数只覆盖已写出节点；调大 limit 或加 maxDepth 再读）"
                : string.Empty;
        }
    }
}
