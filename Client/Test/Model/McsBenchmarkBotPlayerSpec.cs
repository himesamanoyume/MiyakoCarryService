#if DEBUG
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Model
{
    /// <summary>
    /// 一名基准测试护航（McsBotPlayer）的规格。
    ///
    /// 注意"护航等级"不是直接字段：Mcs 里它是从档案等级换算出来的
    /// （`BotSettingUtils.GetCarryServiceLevel(profile.Info.Level)` → 1~5 级）。
    /// 档案本身由 `McsBenchmarkEnvironment` 走 `BotCreatorClient.GenerateProfile` 生成（全装备，见其注释），
    /// 生成后把 `Info.Experience` 设成这里的代表性档案等级；`ApplyMcsBotFileSettings` 只按等级调**行为参数**
    /// （瞄准/视野/血量阈值等，全部在 `settings.FileSettings.*`），**不管武器装备** ——
    /// 别再假设它会"按等级套用武器配置"。
    /// </summary>
    internal sealed class McsBenchmarkBotPlayerSpec
    {
        /// <summary>护航等级（1~5），即 Mcs 的 CarryServiceLevel。</summary>
        public int CarryServiceLevel { get; set; } = 1;

        /// <summary>相对老板位置的生成偏移。用固定值而非随机，保证测试可重复。</summary>
        public Vector3 SpawnOffset { get; set; }

        /// <summary>
        /// 把护航等级换算成代表性档案等级（`BotSettingUtils.GetCarryServiceLevel` 的逆映射）。
        /// 换算表：≤14→1、≤29→2、≤49→3、≤69→4、≥70→5。
        /// </summary>
        public static int ToProfileLevel(int carryServiceLevel)
        {
            switch (carryServiceLevel)
            {
                case <= 1:
                    return 10;
                case 2:
                    return 20;
                case 3:
                    return 40;
                case 4:
                    return 60;
                default:
                    return 75;
            }
        }

        /// <summary>代表性档案等级 → 护航等级（<see cref="ToProfileLevel"/> 的逆映射）。</summary>
        public static int ToCarryServiceLevel(int profileLevel)
        {
            return profileLevel switch
            {
                <= 10 => 1,
                <= 20 => 2,
                <= 40 => 3,
                <= 60 => 4,
                _ => 5,
            };
        }
    }
}
#endif
