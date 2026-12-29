#if DEBUG
using System.Collections;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// P0 测试项：固定武器（用户例 4）。
    ///
    /// 链路：`StationaryWeaponProxyActionCommandAction` 下令 → 护航走 `Mcs:GoToStationaryPos` 到操作位 →
    /// 自动切到 `ShouldUseStationaryWeapon` → 拿住武器后 `Mcs:UseStationaryWeapon`（`ShootFromStationaryLogic`，
    /// 无敌人时也会进）或 `Mcs:ScanSector`（`HoldPositionLogic` 扫扇区）。
    ///
    /// ⚠️ 本项**分段轮询、每段单独计时**，绝不"一次性把判断同时打出来"：
    /// 动作被选中之后，护航还要真的走到操作位、播完进入持枪状态的动画、由 `ShootFromStationary` 完成 Mount
    /// 才算"用上了固定武器"。上一版在动作刚出现就下断言（4 秒内 4 条断言同一时刻打印），
    /// 等于把"刚打算用"当成了"已经用上"，测的是意图而不是表现。
    /// 现在四段各带超时与耗时：意图 → 到位 → 进入动作 → **真的端上武器**（`Stationary.Taken && CurLink != null`）。
    ///
    /// 关于"弹药耗尽"：`OnOutOfAmmo` 只在 `ShootFromStationaryLogic.Stop()` 里产生
    ///（`CheckAmmonProcess()` 为 false 时），也就是**必须先开火再退出射击**。
    /// 单机基准战局是 `EBotAmount.NoBots`、场上没有敌人，所以本项**不假设会开火** ——
    /// 开火与弹尽属于 P2 战斗分支（要先生成敌人）。
    ///
    /// 环境前提：`StationaryWeaponData.StationaryWeaponLink` 只在 **host** 上构建，
    /// 所以本项只在主机/单机的基准战局里成立（副机上会明确报"环境不具备"）。
    /// </summary>
    internal sealed class McsBenchmarkStationaryUseTest : McsBenchmarkTestBase
    {
        /// <summary>把护航放到固定武器附近多远（米）。要让它自己走过去，才测得到 `GoToStationaryPos`。</summary>
        private const float ApproachMin = 8f;
        private const float ApproachMax = 12f;

        /// <summary>① 意图切换的超时（秒）。指令落地到层里切换很快，给宽一点。</summary>
        private const float IntentTimeoutSeconds = 20f;

        /// <summary>② 走到操作位的超时（秒）。</summary>
        private const float ApproachTimeoutSeconds = 30f;

        /// <summary>③ 进入"使用 / 扫扇区"动作的超时（秒）。</summary>
        private const float ActionTimeoutSeconds = 30f;

        /// <summary>
        /// ④ "真的端上固定武器"的超时（秒）。这一段是上一版缺掉的：
        /// 动作出现 ≠ 已经端上，中间还有走位 + 进入持枪状态的动画。
        /// </summary>
        private const float MountTimeoutSeconds = 20f;

        /// <summary>认定"已站到操作位"的距离（米）。Mcs 自己的判据是 sqrDistance &lt; 1.5（≈1.22m）。</summary>
        private const float OperatorArriveDistance = 1.5f;

        public override string Id => "Stationary.Use";

        public override string Title => "固定武器使用";

        public override string Description =>
            "下令使用最近的固定武器，分段断言：意图切换 → 走到操作位 → 进入使用动作 → 真的端上武器";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var botPlayers = context.BotPlayers;
            if (botPlayers.Count == 0)
            {
                context.Check("stationary.setup", "存在可驱动的护航", false, "本局没有护航");
                yield break;
            }

            var botPlayer = botPlayers[0];
            var botOwner = botPlayer.AIData?.BotOwner;
            var mcsBotPlayerData = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
            if (botOwner == null || mcsBotPlayerData == null)
            {
                context.Check("stationary.setup", "护航的 Mcs 数据可取", false, "取不到 BotOwner / McsBotPlayerData");
                yield break;
            }

            // —— ① 找最近的固定武器（运行时枚举，与 StationaryWeaponDataMgr 同源） ——
            StationaryWeaponData nearest = null;
            var nearestSqrDistance = float.MaxValue;
            foreach (var stationaryWeapon in LocationScene.GetAllObjects<StationaryWeapon>(false))
            {
                var data = stationaryWeapon?.GetData();
                if (data?.StationaryWeapon == null)
                {
                    continue;
                }

                var sqrDistance = (data.StationaryWeapon.OperatorPosition - botPlayer.Position).sqrMagnitude;
                if (sqrDistance < nearestSqrDistance)
                {
                    nearestSqrDistance = sqrDistance;
                    nearest = data;
                }
            }

            if (nearest == null)
            {
                context.Check("stationary.found", "本图能枚举到固定武器", false,
                    "LocationScene 里一个 StationaryWeapon 都没有 —— 这是环境问题（换个有固定武器的图）");
                yield break;
            }

            var operatorPosition = nearest.StationaryWeapon.OperatorPosition;
            context.Check("stationary.found", "找到最近的固定武器", true,
                $"Id={nearest.Id()}，操作位 {McsBenchmarkLog.FormatVector(operatorPosition)}，"
                + $"距护航 {Mathf.Sqrt(nearestSqrDistance):F1}m");

            // —— ② 放到它附近，最后一段自己走（"到达后的状态/动作"类按约定传送 + 走近） ——
            // ⚠️ 用**确定性同层**放置（B 方案），不再用 `PlaceNear` 的随机环带：
            // 随机采样会把它掷到下层，而它爬不上来 ⇒ 本项必然超时
            //（实测转移相位：落点 9.6m、最近只走到 5.5m、81.4s 里三项全红）。
            var anchor = new McsBenchmarkAnchor("Stationary.Use", operatorPosition);
            if (!context.PlaceDeterministicSameFloor(
                    botPlayer, anchor, ApproachMin, ApproachMax, out var placedDistance))
            {
                context.Check("stationary.placed", "护航能被放到固定武器附近", false,
                    "确定性同层放置失败：同层 8~12m 内没有可达落点，精确落在操作位也失败（见上面的日志）");
                yield break;
            }

            context.Check("stationary.placed", "护航已放到固定武器附近", true, $"落点距操作位 {placedDistance:F1}m");

            yield return context.Wait(1f);

            // —— ③ 走生产指令层下令（与菜单里"使用固定武器"同源） ——
            if (!McsBenchmarkCommand.StationaryWeaponProxy(context.LeadPlayer, botPlayer, nearest.Id()))
            {
                context.Check("stationary.commanded", "指令下发成功", false, "命令层拒绝了本次下发（见上面的日志）");
                yield break;
            }

            context.Check("stationary.commanded", "已下发「使用固定武器」指令", true, $"目标 Id={nearest.Id()}");

            // —— ④ 分段轮询：每一段都有自己的等待与耗时 ——

            // ④-1 意图切换：GoToExcuteProxyActionLogic 落地后会把 ShouldStationaryWeaponProxyAction
            //      换成 ShouldUseStationaryWeapon
            var intentPending = new McsBenchmarkPending();
            yield return context.WaitUntil(
                () =>
                {
                    var data = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);
                    return data != null && data.HasIntent(Intents.ShouldUseStationaryWeapon);
                },
                IntentTimeoutSeconds,
                intentPending,
                0.25f);

            context.Check(
                "stationary.intent",
                "指令落地后切到了「正在使用固定武器」意图",
                intentPending.Completed,
                intentPending.Completed
                    ? $"ShouldUseStationaryWeapon 已置上，用时 {intentPending.ElapsedSeconds:F1}s"
                    : $"始终没有置上 —— 检查目标 Id 是否能被 FindInteractableObjectData 解析、"
                      + "或 Link 是否为空（副机不构建 Link）");

            // ④-2 走到操作位：以"真的站到操作位 1.5m 内"为准（Mcs 自己的判据是 sqrDistance < 1.5）
            var approachPending = new McsBenchmarkPending();
            var closestToOperator = float.MaxValue;
            yield return context.WaitUntil(
                () =>
                {
                    var distance = Vector3.Distance(botPlayer.Position, operatorPosition);
                    if (distance < closestToOperator)
                    {
                        closestToOperator = distance;
                    }

                    return distance <= OperatorArriveDistance;
                },
                ApproachTimeoutSeconds,
                approachPending,
                0.25f);

            var walkedThere = approachPending.Completed;
            context.Check(
                "stationary.wentToPos",
                $"护航走到固定武器操作位 {OperatorArriveDistance:F1}m 内",
                walkedThere,
                walkedThere
                    ? $"最近时距操作位 {closestToOperator:F2}m，用时 {approachPending.ElapsedSeconds:F1}s"
                    : $"超时未到位，最近只到 {closestToOperator:F1}m"
                      + $"（是否出现 Mcs:GoToStationaryPos1/2：{McsBenchmarkObservation.HasReason(botOwner, "Mcs:GoToStationaryPos1") || McsBenchmarkObservation.HasReason(botOwner, "Mcs:GoToStationaryPos2")}）");

            // ④-3 进入动作：UseStationaryWeapon（ShootFromStationaryLogic）或 ScanSector（无弹时扫扇区）
            var actionPending = new McsBenchmarkPending();
            yield return context.WaitUntil(
                () => McsBenchmarkObservation.HasReason(botOwner, "Mcs:UseStationaryWeapon")
                      || McsBenchmarkObservation.HasReason(botOwner, "Mcs:ScanSector"),
                ActionTimeoutSeconds,
                actionPending,
                0.25f);

            var actionReason = McsBenchmarkObservation.HasReason(botOwner, "Mcs:UseStationaryWeapon")
                ? "Mcs:UseStationaryWeapon"
                : (McsBenchmarkObservation.HasReason(botOwner, "Mcs:ScanSector") ? "Mcs:ScanSector" : null);

            context.Check(
                "stationary.action",
                $"最终进入「使用固定武器」或「扫扇区」动作（用时 {actionPending.ElapsedSeconds:F1}s）",
                actionReason != null,
                actionReason ?? "超时前没有进入这两个动作之一（检查弹药 HaveAmmo / Link 是否有效）");

            // —— 分支覆盖（L2 / Wave 2）：把上面那条**已有的判据**固化成结构化硬断言 ——
            // 与 `stationary.action` 是**同一个判断**（"最终进了这两个动作之一"），
            // 区别只是写成"分组择一"并落进 `branchExpected` / `branchMissing`，从此能被跨局对账。
            // 用分组而不是 `ExpectBranches`：这两条在源码里是**互斥择一**的（有弹走 UseStationaryWeapon、无弹走 ScanSector），
            // 逐条硬断言会得到一张永远红的表。
            McsBenchmarkBranchAssert.ExpectGroups(
                context,
                "branch.stationary",
                "固定武器相关出口被点亮（与 stationary.action 同一判据）",
                new[]
                {
                    McsBenchmarkBranchAssert.Group(
                        "使用固定武器 / 扫扇区",
                        McsBenchmarkBranchAssert.Seq("Mcs:UseStationaryWeapon", "Mcs:ScanSector")),
                });

            // —— 本项账本（L2 / Wave 2）：固定武器层 + 通用层的全量候选，**只记录、不判红** ——
            // 末尾那两条是 ②③ 探针的 label（不是 ① 的 reason）：它们在前两局的账本里都稳定点亮，
            // 留在这里当"探针链路还活着"的旁证。
            // 放在这里而不是方法末尾：后面那条 `if (actionReason != ...) { … yield break; }`
            // 会让"只扫了扇区"的路径提前返回，观测会被跳过。
            McsBenchmarkBranchAssert.ReportObserved(
                context,
                "branch.stationary.observed",
                "固定武器层 + 通用层的出口点亮情况（只记录、不判红）",
                McsBenchmarkBranchAssert.Merge(
                    McsBenchmarkBranchManifest.StationaryReasons,
                    McsBenchmarkBranchManifest.CommonReasons,
                    McsBenchmarkBranchAssert.Seq(
                        "ShootFromStationaryLogic.Update#fallthrough",
                        "McsBaseLayer.EndShootFromStationary#fallthrough")),
                McsBenchmarkBranchAssert.Seq(
                    "Mcs:StationaryHealing",
                    "Mcs:GoToStationaryPos1",
                    "Mcs:GoToStationaryPos2"));

            // ④-4 真的端上武器：动作被选中之后还要走位 + 播动画 + Mount 完成
            if (actionReason != "Mcs:UseStationaryWeapon")
            {
                context.Check(
                    "stationary.mounted",
                    "真的端上固定武器",
                    true,
                    $"本次进入的是 {actionReason ?? "<无>"}（弹药 / Link 不具备使用条件），Mount 这一步不适用");
                yield break;
            }

            var mountPending = new McsBenchmarkPending();
            var stationaryWeaponData = botOwner.WeaponManager?.Stationary;
            yield return context.WaitUntil(
                () =>
                {
                    stationaryWeaponData = botOwner.WeaponManager?.Stationary;
                    return stationaryWeaponData != null && stationaryWeaponData.Taken && stationaryWeaponData.CurLink != null;
                },
                MountTimeoutSeconds,
                mountPending,
                0.25f);

            var mounted = stationaryWeaponData != null
                          && stationaryWeaponData.Taken
                          && stationaryWeaponData.CurLink != null;

            context.Check(
                "stationary.mounted",
                $"真的端上了固定武器（护送到位 + 进入持枪状态，用时 {mountPending.ElapsedSeconds:F1}s）",
                mounted,
                $"Stationary[Taken={(stationaryWeaponData == null ? "<null>" : stationaryWeaponData.Taken.ToString())}"
                + $" WantToTake={(stationaryWeaponData == null ? "<null>" : stationaryWeaponData.WantToTake.ToString())}"
                + $" CurLink={(stationaryWeaponData == null || stationaryWeaponData.CurLink == null ? "<null>" : "ok")}]"
                + $" 手上={botPlayer.HandsController?.GetType().Name ?? "<null>"}"
                + $" 距操作位 {Vector3.Distance(botPlayer.Position, operatorPosition):F2}m");
        }
    }
}
#endif
