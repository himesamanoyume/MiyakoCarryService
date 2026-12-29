#if DEBUG
using System.Collections;
using EFT;
using MiyakoCarryService.Client.Test.Harness;

namespace MiyakoCarryService.Client.Test.Tests
{
    /// <summary>
    /// P0 测试项：真玩家对全部测试 AI **透明**。
    ///
    /// 为什么要有它：基准战局里你操控的主角色要能自由走动观察，不能被测试 AI 攻击、也不能被卷进护航的交战判定。
    /// 实现靠 `MainPlayerTransparentPatch`（Prefix 打在 `BotsGroup.AddEnemy` 上，基准战局内拒绝把真玩家加为敌人），
    /// 环境侧还会把真玩家显式 `RemoveEnemy + AddAlly` 进老板的队伍（`McsBenchmarkEnvironment` 的 `groupAction`）。
    ///
    /// 断言三个可观测面（缺一不可）：
    ///   · `BotsGroup.IsEnemy(真玩家)` 为 false —— 这是补丁拦的那一条；
    ///   · 没有任何测试 AI 把真玩家当成当前目标敌人（`BotOwner.Memory.GoalEnemy`）；
    ///   · 老板的队伍把真玩家登记为友军（`BotsGroup.IsAlly`）—— 光"不是敌人"不够，同队才能不被误伤。
    /// </summary>
    internal sealed class McsBenchmarkPlayerTransparentTest : McsBenchmarkTestBase
    {
        /// <summary>先让补丁/队伍登记跑完再取样，避免测到半初始化的状态。</summary>
        private const float SettleSeconds = 1f;

        public override string Id => "Setup.PlayerTransparent";

        public override string Title => "真玩家对测试 AI 透明";

        public override string Description => "任何测试 AI 都不把真玩家登记为敌人，也不把真玩家当作目标敌人";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            yield return context.Wait(SettleSeconds);

            var mainPlayer = context.MainPlayer;
            if (mainPlayer == null)
            {
                context.Check("transparent.setup", "能取到真玩家", false, "MainPlayer 为空");
                yield break;
            }

            var botOwners = context.TestBotOwners;
            if (botOwners.Count == 0)
            {
                context.Check("transparent.setup", "存在可检查的测试 AI", false, "取不到任何测试单位的 BotOwner");
                yield break;
            }

            // —— ① 没有任何测试 AI 的队伍把真玩家当敌人 ——
            var enemyGroupCount = 0;
            var groupCheckedCount = 0;
            foreach (var botOwner in botOwners)
            {
                var botsGroup = botOwner.BotsGroup;
                if (botsGroup == null)
                {
                    continue;
                }

                groupCheckedCount++;
                if (botsGroup.IsEnemy(mainPlayer))
                {
                    enemyGroupCount++;
                }
            }

            context.Check(
                "transparent.notEnemy",
                "没有任何测试 AI 把真玩家登记为敌人",
                enemyGroupCount == 0,
                groupCheckedCount == 0
                    ? "没有一个测试 AI 有 BotsGroup（无从判定，视为不通过）"
                    : $"检查了 {groupCheckedCount} 个队伍，把真玩家当敌人的有 {enemyGroupCount} 个");

            // —— ② 没有任何测试 AI 把真玩家当作当前目标敌人 ——
            var goalEnemyCount = 0;
            foreach (var botOwner in botOwners)
            {
                var goalEnemy = botOwner.Memory?.GoalEnemy;
                if (goalEnemy?.Person != null && goalEnemy.Person.ProfileId == mainPlayer.ProfileId)
                {
                    goalEnemyCount++;
                }
            }

            context.Check(
                "transparent.notGoalEnemy",
                "没有任何测试 AI 把真玩家当作目标敌人",
                goalEnemyCount == 0,
                $"把真玩家当目标敌人的测试 AI：{goalEnemyCount}/{botOwners.Count}");

            // —— ③ 老板的队伍把真玩家登记为友军（同队才不会被误伤） ——
            var leadPlayer = context.LeadPlayer;
            var leadGroup = leadPlayer?.AIData?.BotOwner?.BotsGroup;
            if (leadGroup == null)
            {
                context.Check("transparent.ally", "老板的队伍把真玩家登记为友军", false, "老板没有 BotsGroup");
            }
            else
            {
                context.Check(
                    "transparent.ally",
                    "老板的队伍把真玩家登记为友军",
                    leadGroup.IsAlly(mainPlayer),
                    $"IsAlly={leadGroup.IsAlly(mainPlayer)}，IsEnemy={leadGroup.IsEnemy(mainPlayer)}，"
                    + $"真玩家 GroupId='{mainPlayer.Profile.Info.GroupId}'");
            }

            // —— ④ 队伍色：EFT 只看 Profile.Info.GroupId（Player.cs:4842） ——
            if (leadPlayer != null)
            {
                context.Check(
                    "transparent.sameGroupId",
                    "真玩家与老板 GroupId 一致（HUD 才不会把老板标成黄色）",
                    mainPlayer.Profile.Info.GroupId == leadPlayer.Profile.Info.GroupId,
                    $"玩家='{mainPlayer.Profile.Info.GroupId}'，老板='{leadPlayer.Profile.Info.GroupId}'");
            }
        }
    }
}
#endif
