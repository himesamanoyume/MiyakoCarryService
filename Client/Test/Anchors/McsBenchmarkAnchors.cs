#if DEBUG
using System.Collections.Generic;
using MiyakoCarryService.Client.Test.Model;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Anchors
{
    /// <summary>
    /// 人工标定的锚点清单。
    ///
    /// 为什么需要它：高台阶、窗户、栅栏这类"几何特征"没法从 `Location.Instance` 运行时枚举出来，
    /// 只能人工站到位置上一次、把坐标记下来。固定武器 / 战利品点 / 出生点 / 撤离点不需要它
    /// （那些可以运行时枚举）。
    ///
    /// 标定方法：在战局里站到要测的位置，打开配置管理器的「基准测试」分类，
    /// 点「把当前位置标定为锚点」——日志会打印出可直接粘贴到这里的一行。
    ///
    /// 未标定的锚点坐标是 `Vector3.zero`：用它的测试项会**明确报"坐标未标定"**，
    /// 而不是把它当成"AI 不会翻越"之类的行为问题（见 <see cref="IsCalibrated"/>）。
    /// </summary>
    internal static class McsBenchmarkAnchors
    {
        /// <summary>测试起点的锚点 Id。换位置时只改 <see cref="TestOrigin"/> 的坐标即可。</summary>
        public const string TestOriginId = "Reserved.TestOrigin";

        /// <summary>
        /// 测试起点：进图就绪后先把**真玩家**送到这里，再围绕它生成假老板与护航。
        ///
        /// 为什么需要它：储备站很多出生点在走廊 / 楼梯间里过于狭小，护航与假老板会挤成一团，
        /// 跟随、绕障、翻越这类"要跑动"的测试在那儿根本测不出东西。
        /// 坐标是**写死**的（不再提供标定按钮）。要改位置就改下面这一行；可以用
        /// 「把当前位置标定为锚点」按钮打印出游戏内坐标，再填进来。
        /// **只在储备站有意义**（换图后这个坐标无效）。
        /// </summary>
        public static readonly McsBenchmarkAnchor TestOrigin =
            new(TestOriginId, new Vector3(98.112f, -6.706f, -100.534f));

        // ============================================================================================
        // 以下 6 个是「要翻过去 / 走下去」的几何锚点，**坐标待人工标定**（现在是 Vector3.zero 占位）。
        //
        // 标定方法（每个锚点各站一次）：
        //   1. 进图，走到目标位置站定（站姿，别蹲 / 别趴）；
        //   2. 配置管理器 →「基准测试」→「把当前位置标定为锚点」，日志会打印一行
        //      `new McsBenchmarkAnchor("待命名", new Vector3(x, y, z)),`；
        //   3. 把坐标填进下面**对应**的那一行（只改 `new Vector3(...)`，Id 与链式参数都别动）。
        //
        // 为什么要成对：这些测试的判据是"**过程**真的发生了"（走了边缘 / 翻了窗），
        // 所以既要知道**从哪起跑**（起点，`WithApproachDistance(3, 6)` 让单位贴到边缘附近起跑），
        // 也要知道**目标在哪**（目标点，`WithInteractRadius(2)` 定义"到位"半径）。
        // 两点之间的**水平距离要尽量小**（< 3m）：水平偏移一大，"绕楼梯"也能走到，
        // 判据就分不出"会翻越"和"会绕路"了。
        // ============================================================================================

        /// <summary>
        /// 高台阶**上沿**（准备往下走的那一侧，离边缘 0.5~1m）。
        /// 用于 `Nav.LedgeWalkOff`（P0）的**起点**。
        /// </summary>
        public static readonly McsBenchmarkAnchor HighLedgeTop =
            new McsBenchmarkAnchor("Reserved.HighLedgeTop", new Vector3(61.688f, -5.040f, -84.676f)).WithApproachDistance(3f, 6f);

        /// <summary>
        /// 高台阶**正下方**的地面（台下目标点）。
        /// 用于 `Nav.LedgeWalkOff` 的**目标**。与 <see cref="HighLedgeTop"/> 的水平偏移应小于 3m，
        /// 垂直落差建议 ≥ 2m（有落差才叫"走下去"，也才测得出"走边缘 vs 绕楼梯"）。
        /// </summary>
        public static readonly McsBenchmarkAnchor HighLedgeBottom =
            new McsBenchmarkAnchor("Reserved.HighLedgeBottom", new Vector3(63.683f, -6.945f, -76.738f)).WithInteractRadius(2f);

        /// <summary>
        /// 翻窗用的**人工"翻越标记"**（用户 2026-10-05 亲手翻了一扇窗，把日志里
        /// `[McsVaultHint]` 打印的三行抄回来的）。
        ///
        /// 三行分别是：起翻位 / 落点 / 翻越朝向。**窗内锚点与窗外目标点都由它推导**，
        /// 不再单独标定 —— 手工标"窗户内外两点"时根本不知道墙在哪、窗在哪，
        /// 结果两次都选到了"检测不出可翻障碍"的位置（诊断卡在"目标不在墙后 8.8m"、
        /// "窗台上方 1.35m 处被挡"）。而这枚标记是 Mcs 自己认过的可翻点，几何天然成立。
        /// </summary>
        public static readonly McsBenchmarkVaultMark VaultWindowMark = new McsBenchmarkVaultMark(
            new Vector3(-0.246f, -6.837f, -21.652f),
            new Vector3(1.154f, -6.837f, -22.043f),
            new Vector3(0.950f, 0.000f, -0.313f));

        /// <summary>
        /// 窗户**内侧**起点（用户手工标定）：护航被**精确放置**在这里，再被令前往窗外。
        /// </summary>
        public static readonly McsBenchmarkAnchor VaultWindowInside =
            new McsBenchmarkAnchor("Reserved.VaultWindowInside", new Vector3(3.180f, -6.835f, -22.707f)).WithApproachDistance(3f, 6f);

        /// <summary>
        /// 窗户**外侧**目标（用户手工标定）：翻过去之后要到的精确终点。
        ///
        /// 起终点与标记**三者都用**：
        ///   · 起点 / 终点 —— 保证"从哪起跑、翻完落到哪"是精确可复现的（`Nav.VaultWindow` 精确放置）；
        ///   · 标记 —— 让护航**优先**走这扇窗翻（`McsBaseLayer.CheckForVaultableObstacle` 的第一条）。
        /// ⚠️ 这三者必须**同向**：`TryFind` 要求 bot 移动方向与标记 `Forward` 点积 ≥0.5。
        /// 实测手工标的"里→外"与当初录标记的朝向**正好相反**（-0.998），
        /// 所以 `McsBenchmarkVaultMark.OrientedFrom` 会在打标记前按需要把它反向（+0.998）—— 窗户两向都能翻，等价。
        /// </summary>
        public static readonly McsBenchmarkAnchor VaultWindowOutside =
            new McsBenchmarkAnchor("Reserved.VaultWindowOutside", new Vector3(-1.588f, -6.876f, -21.427f))
                .WithInteractRadius(2f);

        /// <summary>栅栏**近侧**（P1 `Nav.VaultFence` 的起点）。愿意顺手标就标，不标不影响 P0。</summary>
        public static readonly McsBenchmarkAnchor VaultFenceNear =
            new McsBenchmarkAnchor("Reserved.VaultFenceNear", new Vector3(79.645f, -5.098f, -118.825f)).WithApproachDistance(3f, 6f);

        /// <summary>栅栏**远侧**（P1 `Nav.VaultFence` 的目标）。</summary>
        public static readonly McsBenchmarkAnchor VaultFenceFar =
            new McsBenchmarkAnchor("Reserved.VaultFenceFar", new Vector3(73.127f, -5.098f, -116.735f)).WithInteractRadius(2f);

        // ============================================================================================
        // 以下两个是**可选**锚点：不标也能跑（测试退化成程序化选点），标了更可控。
        // ============================================================================================

        /// <summary>
        /// 代理任务区（手工 `TriggerWithId` 的放置点）。
        /// 不标也行：代理类测试会在测试起点前方程序化生成触发器区域。
        /// </summary>
        public static readonly McsBenchmarkAnchor ProxyZone =
            new McsBenchmarkAnchor("Reserved.ProxyZone", new Vector3(107.487f, -6.894f, -96.357f)).WithInteractRadius(3f);

        /// <summary>
        /// 固定武器兜底点。只在运行时枚举 `Location.Instance.Stationary` 失败时作为后路。
        /// </summary>
        public static readonly McsBenchmarkAnchor StationaryFallback =
            new McsBenchmarkAnchor("Reserved.StationaryFallback", new Vector3(227.706f, -2.365f, -8.436f)).WithInteractRadius(3f);

        /// <summary>已标定的锚点。`Find(id)` 只在这个列表里找。</summary>
        public static readonly List<McsBenchmarkAnchor> All = new()
        {
            TestOrigin,
            HighLedgeTop,
            HighLedgeBottom,
            VaultWindowInside,
            VaultWindowOutside,
            VaultFenceNear,
            VaultFenceFar,
            ProxyZone,
            StationaryFallback,
        };

        /// <summary>按 Id 取锚点；没有时返回 null。</summary>
        public static McsBenchmarkAnchor Find(string id)
        {
            return All.Find(anchor => anchor.Id == id);
        }

        /// <summary>
        /// 该锚点是否已经人工标定过。
        /// **未标定的锚点（占位 `Vector3.zero`）绝不能被当成"落点不可用"** ——
        /// 那会把"还没标坐标"误判成"AI 不会翻越 / 不会走下沿"。测试项必须先问这一句再下断言。
        /// </summary>
        public static bool IsCalibrated(McsBenchmarkAnchor anchor)
        {
            return anchor != null && anchor.Target != Vector3.zero;
        }
    }
}
#endif
