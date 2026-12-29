#if DEBUG
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using DrakiaXYZ.BigBrain.Brains;
using HarmonyLib;
using MiyakoCarryService.Client.Bots.Brain.Layers;
using MiyakoCarryService.Client.Bots.Brain.Logics;
using MiyakoCarryService.Client.Test.Config;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// L1b：② 动作层 / ③ 收尾层的**分支锚点**。
    ///
    /// 为什么不能像决策层那样靠 reason 串：`McsBotBaseLogic` 家族各 Logic 的 `Update`、
    /// 以及 `McsBaseLayer` 的 `IsCurrentActionEnding` / 全部 `End*` 谓词，**一条字符串都不带** ——
    /// 走到的是哪一支只能靠"第几条 ret"来区分。
    ///
    /// 做法：对每个靶子方法装一个 **transpiler**，在每条 `ret` 之前插入
    /// `ldc.i4 <id>` + `call McsBenchmarkBranchProbe.Hit(int)`。要点：
    ///   · 返回值为 void / bool 都无所谓：注入的两条指令只压栈又弹栈，**不碰原来的返回值**；
    ///   · 若某条 `ret` 带着 `labels`（有分支直接跳到它），把 labels **挪到注入的第一条指令**上 ——
    ///     否则那些分支会绕过探针；
    ///   · 只登记 id、不做任何行为改变；探针在非基准会话期直接返回。
    ///
    /// ⚠️ 与 `ModulePatch` 不同，这里用的是**裸 Harmony**（目标方法是一批、`ModulePatch` 一次只能对一个），
    /// 所以它**不进 `ModPatchCache`** —— 重载自清由
    /// <see cref="McsBenchmarkReloadCleaner"/> 调 <see cref="UnpatchStaleFromOtherAssemblies"/> 负责。
    ///
    /// 连装量约 40（Update）+ 34（收尾）个 ILHook，是全项目最重的一处 ⇒ 由
    /// <see cref="McsBenchmarkConfig.BranchInstallBatchSize"/> 控制**每帧只装 N 个**，避免一次性 apply 的突发。
    /// </summary>
    internal static class McsBenchmarkBranchAnchorPatch
    {
        /// <summary>固定 Harmony Id：跨程序集共用，重载时才能按 Id 把旧程序集的探针摘掉。</summary>
        internal const string HarmonyId = "McsBenchmarkBranchAnchor";

        private static readonly Harmony _harmony = new(HarmonyId);
        private static readonly List<MethodBase> _pending = new();
        private static readonly List<MethodBase> _patched = new();

        private static bool _installStarted;
        private static bool _installFinished;

        /// <summary>还有多少方法等着装（0 = 装完或没开始）。</summary>
        public static int PendingCount => _pending.Count;

        /// <summary>已经装上的方法数。</summary>
        public static int PatchedCount => _patched.Count;

        /// <summary>是否还在分批安装中（`McsBenchmarkMgr.Update` 靠它决定要不要继续推进）。</summary>
        public static bool IsInstalling => _installStarted && !_installFinished;

        /// <summary>收集靶子方法。幂等；每份程序集只跑一次。</summary>
        public static void BeginInstall()
        {
            if (_installStarted)
            {
                return;
            }

            _installStarted = true;
            _pending.Clear();
            _patched.Clear();

            CollectActionLayerTargets();
            CollectEndActionLayerTargets();

            if (_pending.Count == 0)
            {
                _installFinished = true;
                McsBenchmarkLog.Warning("分支探针（L1b）：没有收集到任何靶子方法，跳过");
                return;
            }

            McsBenchmarkLog.Info($"分支探针（L1b）：收集到 {_pending.Count} 个靶子方法，"
                               + $"按每帧 {McsBenchmarkConfig.BranchInstallBatchSize} 个分批安装中");
        }

        /// <summary>装下一批。返回本批实际装上的数量。</summary>
        public static int InstallNextBatch(int batchSize)
        {
            if (_pending.Count == 0)
            {
                MarkFinished();
                return 0;
            }

            var take = Math.Min(Math.Max(1, batchSize), _pending.Count);
            var installed = 0;
            for (var index = 0; index < take; index++)
            {
                var method = _pending[0];
                _pending.RemoveAt(0);

                try
                {
                    _harmony.Patch(
                        method,
                        transpiler: new HarmonyMethod(
                            typeof(McsBenchmarkBranchAnchorPatch), nameof(BranchTranspiler)));
                    _patched.Add(method);
                    installed++;
                }
                catch (Exception exception)
                {
                    // 单个方法装不上不影响其余 —— 报告里它对应的分支自然算"从未点亮"
                    McsBenchmarkLog.Warning($"分支探针（L1b）：装 {Describe(method)} 失败（{exception.Message}）");
                }
            }

            if (_pending.Count == 0)
            {
                MarkFinished();
            }

            return installed;
        }

        /// <summary>摘掉本程序集装上的全部探针（用于显式收尾 / 重载自清）。</summary>
        public static void Uninstall()
        {
            foreach (var method in _patched)
            {
                try
                {
                    _harmony.Unpatch(method, HarmonyPatchType.Transpiler, HarmonyId);
                }
                catch (Exception exception)
                {
                    McsBenchmarkLog.Warning($"分支探针（L1b）：摘 {Describe(method)} 失败（{exception.Message}）");
                }
            }

            _patched.Clear();
            _pending.Clear();
            _installStarted = false;
            _installFinished = false;
        }

        /// <summary>
        /// 摘掉**上一份程序集**留下的探针。
        ///
        /// 为什么必须单独做：探针用裸 Harmony 装、不在 `ModPatchCache` 里，`McsBenchmarkReloadCleaner`
        /// 的第 ① 步看不见它们；而旧程序集挂在旧 `McsBaseLayer` / 旧 Logic 类型上的那份会一直留着，
        /// 旧类型也仍被 BigBrain tick ⇒ 往旧程序集的静态表里写（永远清不掉）。这里按 Harmony Id
        /// 把"不是本程序集装的"那一份全部摘掉。
        /// </summary>
        public static int UnpatchStaleFromOtherAssemblies()
        {
            var currentAssembly = typeof(McsBenchmarkBranchAnchorPatch).Assembly;
            var removed = 0;

            MethodBase[] patchedMethods;
            try
            {
                patchedMethods = Harmony.GetAllPatchedMethods().ToArray();
            }
            catch (Exception)
            {
                return 0;
            }

            foreach (var method in patchedMethods)
            {
                try
                {
                    if (TryUnpatchStaleOn(method, currentAssembly))
                    {
                        removed++;
                    }
                }
                catch (Exception)
                {
                    // 单个方法处理失败不影响其余，也不让重载失败
                }
            }

            return removed;
        }

        /// <summary>若 `method` 上挂着"其它程序集装的"分支探针，就摘掉它并返回 true。</summary>
        private static bool TryUnpatchStaleOn(MethodBase method, Assembly currentAssembly)
        {
            var patchInfo = Harmony.GetPatchInfo(method);
            if (patchInfo?.Transpilers == null)
            {
                return false;
            }

            var isStale = false;
            foreach (var patch in patchInfo.Transpilers)
            {
                if (patch?.owner != HarmonyId)
                {
                    continue;
                }

                var ownerAssembly = patch.PatchMethod?.DeclaringType?.Assembly;
                if (ownerAssembly == currentAssembly)
                {
                    continue;
                }

                isStale = true;
                break;
            }

            if (!isStale)
            {
                return false;
            }

            _harmony.Unpatch(method, HarmonyPatchType.Transpiler, HarmonyId);
            return true;
        }

        /// <summary>② 动作层：所有继承 `McsBotBaseLogic` 的具体类型上声明的 `Update(CustomLayer.ActionData)`。</summary>
        private static void CollectActionLayerTargets()
        {
            var actionDataParameter = new[] { typeof(CustomLayer.ActionData) };
            Type[] types;
            try
            {
                types = typeof(McsBotBaseLogic).Assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                types = exception.Types.Where(type => type != null).ToArray();
            }

            foreach (var type in types)
            {
                if (type == null || type.IsAbstract || !typeof(McsBotBaseLogic).IsAssignableFrom(type))
                {
                    continue;
                }

                MethodInfo update;
                try
                {
                    update = type.GetMethod(
                        "Update",
                        BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                        null,
                        actionDataParameter,
                        null);
                }
                catch (Exception)
                {
                    continue;
                }

                if (update == null || update.ContainsGenericParameters)
                {
                    continue;
                }

                _pending.Add(update);
            }
        }

        /// <summary>③ 收尾层：`McsBaseLayer` 的 `IsCurrentActionEnding` 与全部返回 bool 的 `End*` 谓词。</summary>
        private static void CollectEndActionLayerTargets()
        {
            var baseLayerType = typeof(McsBaseLayer);
            MethodInfo[] methods;
            try
            {
                methods = baseLayerType.GetMethods(
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
            }
            catch (Exception)
            {
                return;
            }

            foreach (var method in methods)
            {
                if (method.IsAbstract || method.ContainsGenericParameters)
                {
                    continue;
                }

                var isEnding = string.Equals(method.Name, "IsCurrentActionEnding", StringComparison.Ordinal);
                var isEndPredicate = method.ReturnType == typeof(bool)
                                     && method.Name.StartsWith("End", StringComparison.Ordinal);

                if (!isEnding && !isEndPredicate)
                {
                    continue;
                }

                _pending.Add(method);
            }
        }

        /// <summary>
        /// 逐"出口"注入探针。`__originalMethod` 由 Harmony 注入，用来把 id 与 label 对上。
        ///
        /// ⚠️ 为什么不能只打 `ret`（2026-10-08 实测）：编译器会把同一方法里的**多个 `return` 合并到同一个收尾 `ret`**，
        /// 那个 `ret` 本身又是分支目标（各 `return` 用 `br` / `leave` 跳到它）。只打 `ret` 的话，
        /// 一个方法**只会登记出一条分支** —— 实测 `McsBaseLayer.IsCurrentActionEnding` 明明有 3 个 `return`，
        /// 却只有 `#0`（而且那条总出口被点亮）。粒度于是退化成"方法级出口"，拿不到"走到了哪一个 `return`"。
        ///
        /// 所以这里对**每一个出口**打点，编号按 IL 顺序递增：
        ///   · 凡是**跳向收尾**的分支（`FlowControl` = Branch / Cond_Branch，且目标沿直线几步内能走到 `ret`，
        ///     判定见 <see cref="IsExitBranch"/>）—— 在它**前面**插一条探针：每条这样的跳转大体对应源码里的一个 `return`；
        ///   · `ret` 本身再插一条：覆盖**直接落到收尾**的那条路径（源码里最后一个 `return` / 方法末尾）。
        ///
        /// ⚠️ 两条硬要求：
        ///   ① 每插一条指令，都要把原指令的**标号搬**到注入的第一条指令上；否则分支会直接跳到原指令、
        ///      把探针整个绕过（首版就是这么"补丁装上了却 0 命中"的）。
        ///   ② 标号集合必须在**动任何东西之前**先复制一份快照 —— 搬标号会把原列表清空。
        /// </summary>
        private static IEnumerable<CodeInstruction> BranchTranspiler(
            IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
        {
            var hitMethod = typeof(McsBenchmarkBranchProbe).GetMethod(
                nameof(McsBenchmarkBranchProbe.Hit), BindingFlags.Public | BindingFlags.Static);

            if (hitMethod == null || __originalMethod == null)
            {
                return instructions;
            }

            var codes = instructions as IList<CodeInstruction> ?? instructions.ToList();
            if (codes.Count == 0)
            {
                return codes;
            }

            var layer = ResolveLayer(__originalMethod);

            // ⚠️ 出口分支必须在**搬任何标号之前**一次性判定完 —— 搬标号会把原指令的标号表清空，
            //    之后再问"这条分支的目标落在哪条指令上"就找不到了。
            var exitBranchIndexes = CollectExitBranchIndexes(codes);
            var result = new List<CodeInstruction>(codes.Count + 32);

            // ① 方法开头插一个「进入」探针：把"没被调用"与"被调用但分支被绕过"区分开
            var entryLoad = new CodeInstruction(OpCodes.Ldc_I4, McsBenchmarkBranchProbe.RegisterEntry(__originalMethod));
            result.Add(entryLoad);
            result.Add(new CodeInstruction(OpCodes.Call, hitMethod));

            // 第一条指令可能是循环回边的目标，标号要跟着挪到「进入」探针上
            MoveLabels(codes[0], entryLoad);

            // ② 逐出口插探针（编号即 IL 顺序）
            var ordinal = 0;
            for (var index = 0; index < codes.Count; index++)
            {
                var instruction = codes[index];

                if (instruction.opcode == OpCodes.Ret)
                {
                    // 直接落到收尾的那条出口（源码里最后一个 return / 方法末尾）
                    var fallThroughLoad = new CodeInstruction(
                        OpCodes.Ldc_I4, McsBenchmarkBranchProbe.RegisterFallThrough(__originalMethod, layer));
                    MoveLabels(instruction, fallThroughLoad);

                    result.Add(fallThroughLoad);
                    result.Add(new CodeInstruction(OpCodes.Call, hitMethod));
                    result.Add(instruction);
                    continue;
                }

                if (!exitBranchIndexes.Contains(index))
                {
                    result.Add(instruction);
                    continue;
                }

                var loadId = new CodeInstruction(
                    OpCodes.Ldc_I4, McsBenchmarkBranchProbe.RegisterBranch(__originalMethod, layer, ordinal));
                ordinal++;

                MoveLabels(instruction, loadId);

                result.Add(loadId);
                result.Add(new CodeInstruction(OpCodes.Call, hitMethod));
                result.Add(instruction);
            }

            return result;
        }

        /// <summary>
        /// 收尾块里允许"穿过去"的无害指令 —— 返回值方法实测编成
        /// `… br L_ret; L_ret: ldloc.0; ret`（取值 + `ret`），所以必须能跨过这几条取值指令。
        /// </summary>
        private static readonly OpCode[] SimpleEpilogueOpcodes =
        {
            OpCodes.Nop,
            OpCodes.Ldloc, OpCodes.Ldloc_S, OpCodes.Ldloc_0, OpCodes.Ldloc_1, OpCodes.Ldloc_2, OpCodes.Ldloc_3,
            OpCodes.Ldc_I4, OpCodes.Ldc_I4_S,
            OpCodes.Ldc_I4_M1, OpCodes.Ldc_I4_0, OpCodes.Ldc_I4_1, OpCodes.Ldc_I4_2,
            OpCodes.Ldc_I4_3, OpCodes.Ldc_I4_4, OpCodes.Ldc_I4_5, OpCodes.Ldc_I4_6,
            OpCodes.Ldc_I4_7, OpCodes.Ldc_I4_8,
            OpCodes.Ldnull,
        };

        /// <summary>一次性判定"哪些下标上的分支是**出口分支**"（必须在搬标号之前调用）。</summary>
        private static HashSet<int> CollectExitBranchIndexes(IList<CodeInstruction> codes)
        {
            var indexes = new HashSet<int>();
            for (var index = 0; index < codes.Count; index++)
            {
                if (IsExitBranch(codes, index))
                {
                    indexes.Add(index);
                }
            }

            return indexes;
        }

        /// <summary>
        /// 这条指令是不是"跳向收尾"的分支。
        ///
        /// ⚠️ 不能只判"目标就是 `ret`"（2026-10-08 实测教训）：
        ///   · **void** 方法（② 各 Logic 的 `Update`）的 `return;` 直接编成 `br`，目标**就是**那个共享 `ret` ⇒ 好认；
        ///   · **返回值**方法（③ `McsBaseLayer` 的 `End*` 谓词）编成"取值 → `br` 到一个**共享取值块** → 最后才 `ret`"，
        ///     而那个 `ret` **自己不带标号** ⇒ 只判 `ret` 会一条都认不出来
        ///     （实测 `EndHoldPosition` 有 **8** 个 `return`，却只登记出 1 条 `#fallthrough`）。
        /// 所以放宽成："分支目标的标号落在某条无害指令上，且沿直线几步内能走到 `ret`"。
        /// </summary>
        private static bool IsExitBranch(IList<CodeInstruction> codes, int index)
        {
            var instruction = codes[index];
            if (instruction.operand == null)
            {
                return false;
            }

            var flowControl = instruction.opcode.FlowControl;
            if (flowControl != FlowControl.Branch && flowControl != FlowControl.Cond_Branch)
            {
                return false;
            }

            // `switch` 的操作数是 Label[]（不是单个标号）⇒ 这里自然落空
            var targetIndex = FindIndexOfLabel(codes, instruction.operand);
            return targetIndex >= 0 && ReachesReturn(codes, targetIndex);
        }

        /// <summary>
        /// 在全部指令的标号里找 `label` 落在哪一条上（找不到返回 -1）。
        /// 线性扫描 + `Equals` 值比较：既避开 `Label` 类型名（CS7069），也不依赖它的哈希实现。
        /// </summary>
        private static int FindIndexOfLabel(IList<CodeInstruction> codes, object label)
        {
            var member = ResolveLabelsMember();
            if (member == null)
            {
                return -1;
            }

            for (var index = 0; index < codes.Count; index++)
            {
                var labels = GetMemberValue(member, codes[index]) as IList;
                if (labels == null)
                {
                    continue;
                }

                foreach (var candidate in labels)
                {
                    if (Equals(candidate, label))
                    {
                        return index;
                    }
                }
            }

            return -1;
        }

        /// <summary>从 `startIndex` 起沿"无害指令"走几步，能否走到 `ret`。</summary>
        private static bool ReachesReturn(IList<CodeInstruction> codes, int startIndex)
        {
            const int maxHops = 4;
            var end = Math.Min(codes.Count, startIndex + maxHops);
            for (var index = startIndex; index < end; index++)
            {
                var opcode = codes[index].opcode;
                if (opcode == OpCodes.Ret)
                {
                    return true;
                }

                if (Array.IndexOf(SimpleEpilogueOpcodes, opcode) < 0)
                {
                    return false;
                }
            }

            return false;
        }

        private static MemberInfo _labelsMember;
        private static bool _labelsMemberChecked;
        private static bool _labelsMoveFailureLogged;
        private static string _labelsMemberDescription = "未检查";

        /// <summary>
        /// 把 `from` 上的标号搬到 `to` 上。
        ///
        /// 为什么要搬：见 <see cref="BranchTranspiler"/> 的注释 —— 不搬就会把探针整个绕过。
        /// </summary>
        private static void MoveLabels(CodeInstruction from, CodeInstruction to)
        {
            var member = ResolveLabelsMember();
            if (member == null)
            {
                return;
            }

            try
            {
                var sourceLabels = GetMemberValue(member, from) as IList;
                if (sourceLabels == null || sourceLabels.Count == 0)
                {
                    return;
                }

                var targetLabels = GetMemberValue(member, to) as IList;
                if (targetLabels == null)
                {
                    return;
                }

                foreach (var label in sourceLabels)
                {
                    targetLabels.Add(label);
                }

                sourceLabels.Clear();
            }
            catch (Exception exception)
            {
                if (_labelsMoveFailureLogged)
                {
                    return;
                }

                _labelsMoveFailureLogged = true;
                McsBenchmarkLog.Warning($"分支探针（L1b）：搬标号失败（{exception.Message}）—— "
                                      + "分支若直接跳到 ret 会绕过探针，②③ 覆盖率会偏低");
            }
        }

        /// <summary>
        /// 解析 `CodeInstruction` 上承载标号的成员。
        ///
        /// 为什么"字段、属性"两手都试：不同 HarmonyX 版本里它是 `List&lt;Label&gt; labels` 字段，
        /// 也可能被改成同名属性；只认字段时（首版用的 `Traverse…Field("labels")`）会**静默失败** ——
        /// 而这正好造成"补丁装上却 0 命中"。失败时**必须留下日志**，不能再静默。
        ///
        /// 走反射而不是直接写 `instruction.labels`：本工程 target netstandard2.1，
        /// 源码里出现 `Label` 会触发 CS7069（"声称定义于 mscorlib、但找不到"）。
        /// </summary>
        private static MemberInfo ResolveLabelsMember()
        {
            if (_labelsMemberChecked)
            {
                return _labelsMember;
            }

            _labelsMemberChecked = true;
            var instructionType = typeof(CodeInstruction);
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

            var field = instructionType.GetField("labels", flags);
            if (field != null)
            {
                _labelsMember = field;
                _labelsMemberDescription = "字段 labels";
                return _labelsMember;
            }

            var property = instructionType.GetProperty("labels", flags);
            if (property != null)
            {
                _labelsMember = property;
                _labelsMemberDescription = "属性 labels";
                return _labelsMember;
            }

            _labelsMemberDescription = "未找到（标号搬不动，覆盖率会偏低）";
            McsBenchmarkLog.Warning("分支探针（L1b）：CodeInstruction 上找不到 labels（字段/属性都没有）—— "
                                  + "分支若直接跳到 ret 会绕过探针，②③ 覆盖率会偏低");
            return null;
        }

        private static object GetMemberValue(MemberInfo member, object instance)
        {
            if (member is FieldInfo field)
            {
                return field.GetValue(instance);
            }

            if (member is PropertyInfo property)
            {
                return property.GetValue(instance);
            }

            return null;
        }

        private static string ResolveLayer(MethodBase method)
        {
            var declaringType = method.DeclaringType;
            if (declaringType != null && typeof(McsBotBaseLogic).IsAssignableFrom(declaringType))
            {
                return McsBenchmarkBranchProbe.LayerAction;
            }

            return McsBenchmarkBranchProbe.LayerEndAction;
        }

        private static void MarkFinished()
        {
            if (_installFinished)
            {
                return;
            }

            _installFinished = true;
            McsBenchmarkLog.Info($"分支探针（L1b）：安装完成 —— 已装 {_patched.Count} 个方法"
                               + $"（② 动作层 {McsBenchmarkBranchProbe.CountLabels(McsBenchmarkBranchProbe.LayerAction)} 条分支 / "
                               + $"③ 收尾层 {McsBenchmarkBranchProbe.CountLabels(McsBenchmarkBranchProbe.LayerEndAction)} 条分支 / "
                               + $"进入层 {McsBenchmarkBranchProbe.CountLabels(McsBenchmarkBranchProbe.LayerEntry)} 条；"
                               + $"标号成员 = {_labelsMemberDescription}）");
        }

        private static string Describe(MethodBase method)
        {
            return method == null
                ? "<null>"
                : $"{method.DeclaringType?.Name}.{method.Name}";
        }
    }
}
#endif
