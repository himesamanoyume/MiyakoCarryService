#if DEBUG
using System;
using System.Threading.Tasks;
using EFT;
using MiyakoCarryService.Client.Datas;

namespace MiyakoCarryService.Client.Extensibility
{
    /// <summary>
    /// 外部子系统（调试 / 测试工具）的挂载点。
    /// 仅在 Debug 构建中提供，Release 不保留挂载点。
    /// </summary>
    public static class McsSubsystemBootstrap
    {
        /// <summary>
        /// 客户端插件 Start() 完成时触发。
        /// 外部子系统在此注册配置项、订阅事件、安装自己的补丁。
        /// </summary>
        public static Action OnClientStarted;

        /// <summary>
        /// 返回 true 时，外部子系统接管护航生成，产线的生成流程被整体跳过。
        /// 为 null 或返回 false 时，产线行为不受任何影响。
        /// </summary>
        public static Func<bool> SuppressProductionBotPlayerSpawn;

        /// <summary>
        /// 进基准战局前的准备钩子，由外部联机子系统（如 Fika）填充。
        ///
        /// Fika 的 TarkovApplication_LocalGamePreparer_Patch 挂在 TarkovApplication.LocalGameMatching 上，
        /// 会按 FikaBackendUtils.IsServer（== ClientType == Host）决定建 FikaServer 还是 FikaClient。
        /// 基准测试直接调 LocalGameMatching 会绕过 Fika 自己的开房流程，导致它走客户端分支、
        /// 并在 RemoteEndPoint 为空时抛 NRE 卡死在加载界面。所以进图前必须让联机子系统先备好自己的状态。
        ///
        /// 返回 false 表示准备失败，基准测试应放弃本次进图。
        /// 为 null 表示没有外部联机子系统，直接以纯本地战局进入。
        /// </summary>
        public static Func<RaidSettings, Task<bool>> PrepareMultiplayerHostForBenchmarkRaid;

        /// <summary>
        /// 紧贴 LocalGameMatching 之前的二次断言：外部联机子系统报告自己是否真的已经就绪。
        ///
        /// 与 <see cref="PrepareMultiplayerHostForBenchmarkRaid"/> 的区别是时机 —— 这个在真正发起进图的前一刻再问一次，
        /// 用来抓住"准备看起来成功了、但状态没生效"的情况，避免 Fika 又走客户端分支把加载界面卡死。
        ///
        /// 返回 false 表示未就绪，基准测试应中止本次进图。
        /// 为 null 表示没有外部联机子系统，视为永久就绪。
        /// </summary>
        public static Func<bool> IsMultiplayerHostReadyForBenchmarkRaid;

        /// <summary>
        /// 联机主机侧"这个护航是不是本机的"判定覆盖点。返回 null 表示不接管、沿用产线判定。
        ///
        /// 为什么需要它：`SubtitlesMgr.TalkMsg` 在 Fika 主机上按"真玩家 == 老板"判断护航归属，
        /// 认不出来就把字幕当成"对端玩家的护航"走 Fika 通知发出去。而基准测试把老板换成了**假 AI 老板**，
        /// 护航的 squad 登记在假老板名下，于是这条判定必然为 false —— 单机（没有对端）下没人接这个通知，
        /// 字幕就整条丢了（实测：日志里满屏 `触发 SubtitlesMgrHandleFikaEvent`）。
        /// </summary>
        public static Func<MongoID, MongoID, bool?> ResolveLocalMcsBotPlayerOwnership;

        /// <summary>
        /// "本机老板"的覆盖点。返回 null 表示不接管、沿用产线判定（真玩家 = 老板）。
        ///
        /// 为什么需要它：`McsMgr.IsMcsMemberPlayer` 把老板硬编码成 `GameWorld.MainPlayer`，
        /// 用来回答"这个护航是不是本机（我这边）的"。基准测试把老板换成了**假 AI 老板**，
        /// 护航的 squad 登记在假老板名下 —— 于是这条判定为 false，后果是
        /// `GoToExcuteProxyActionLogic.QuestProxyActionReadyToStart` 走
        /// `FikaInstalled && !isMySquadMember` 分支，把任务完成**发包给不存在的对端**：
        /// `ShouldHoldPosition` 永不释放（实测 hold 58s）→ 代理类测试三项全红。
        /// 同一个判定还决定触发区归属（`TriggerWithIdPatches`）与助攻经验归属（`Tools.HandleSharedExperience`）。
        /// </summary>
        public static Func<Player> ResolveLocalLeadPlayer;

        /// <summary>
        /// 返回 true 时该护航**不参与应急补给拾取**（`GetEmergencyLootNeed` 恒为 None）。
        ///
        /// 为什么需要它：护航缺弹匣 / 缺药时会自己去捡（`SetLootingTarget` 的应急分支在
        /// `EnableLooting` 判断**之前**，所以即使关了拾取也照样跑），基准测试里这会让它
        /// 刚开局就跑出几十米外去找补给，跑动类测试（跟随 / 跨缺口 / 代理）全部被搅乱（实测踩过）。
        /// 为 null 时产线行为完全不变。
        /// </summary>
        public static Func<McsBotPlayerData, bool> SuppressEmergencyLootNeed;

        /// <summary>
        /// 返回 true 时 `PlayerTeleportPatch` **不再拦截** bot 的 `Player.Teleport`。
        ///
        /// 为什么需要它：产线那道拦截是**故意的** —— bot 正在跨缺口（`NavGapExecutor.IsHopping`）
        /// 或刚跨完缺口 3 秒内（`EndedHopRecently`）时，一次远距离传送会与 `BotMover` 的跨缺口流程打架，
        /// 所以直接跳过原方法。但基准测试的"放置"就是要**在任意时刻**把护航搬到几十米外，
        /// 于是第二次及以后的放置全被静默拦掉：日志报"传送成功"、实际仍在 63m 外，
        /// 或是 `Teleport 位移动了 0.00m`（实测 2026-10-05：走下沿结束后翻窗 / 代理三项 / 固定武器
        /// 全被同一条 3 秒窗口拦死）。仅基准放置单位时临时生效；
        /// 结束后务必还原为 null —— 产线行为必须完全不变。
        /// </summary>
        public static Func<bool> SuppressHopTeleportGuard;
        internal static Action<BotOwner, Enums.ENavGapType, UnityEngine.Vector3, UnityEngine.Vector3> OnNavLanded { get; set; }
        internal static Action<BotOwner> OnNavTeleport { get; set; }
        internal static Action<BotOwner, string> OnRouteReview { get; set; }
        internal static Action<BotOwner, EnemyInfo, EnemyInfo> OnRetarget { get; set; }
        internal static Action<BotOwner> OnShot { get; set; }
        internal static Func<Player, bool> NormalDamage { get; set; }

        /// <summary>
        /// 返回 true 时 `ApplyDamagePatch` 的"**护航免伤 / 护航锁血**"两道调试闸门被整体跳过（伤害按原值生效）。
        ///
        /// 为什么需要它：那两个开关（`McsBotPlayerNoDamage` / `McsBotPlayerKeepAlive`，**默认都开**）
        /// 会把伤害改成 0、或压成"留 1 滴血"，于是基准测试**根本无法把一名护航真的打死** ——
        /// 而"转移前先死一名、至少活一名"正是「死亡护航不进转移队列 / 下一局不重生」这套过滤机制
        /// 唯一的验证手段（`TransitPointPatch1` 里 `IsAlive` 的两条分支）。
        ///
        /// 为什么不去改那两个配置项：`ConfigEntry.Value` 赋值会触发 cfg 落盘，会污染用户的配置文件。
        /// 基准只在"它自己要施加致死伤害"的那一瞬间置真、打完立刻还原；产线不设 ⇒ 行为完全不变。
        /// </summary>
        public static Func<bool> SuppressMcsBotPlayerDamageGuard;
    }
}
#endif
