#if DEBUG
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Utils;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 让真玩家对全部测试 AI 透明：**基准战局内**，任何 bot 都不能把真玩家登记为敌人。
    ///
    /// Prefix 打在 `BotsGroup.AddEnemy` 上。生产侧另有一个 `AddEnemyPatch` 打在同一方法上，
    /// 两者互不冲突 —— 我们这个只认"处在基准战局 + 目标恰好是本机真玩家"，其余一律放行（返回 true）。
    ///
    /// 目的（用户最初提的需求）：你操控的主角色可以在战局里自由走动观察、不会被测试 AI 攻击，
    /// 也不会被卷进护航的交战判定；护航围绕的是"假老板"而不是你。
    /// </summary>
    internal sealed class MainPlayerTransparentPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddEnemy));
        }

        [PatchPrefix]
        public static bool Prefix(IPlayer person, ref bool __result)
        {
            if (person == null)
            {
                return true;
            }

            var benchmarkMgr = McsBenchmarkMgr.Instance;
            if (benchmarkMgr == null || !benchmarkMgr.IsBenchmarkRaid)
            {
                return true;
            }

            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
            if (mainPlayer == null || person.ProfileId.ToString() != mainPlayer.ProfileId.ToString())
            {
                return true;
            }

            __result = false;
            return false;
        }
    }
}
#endif
