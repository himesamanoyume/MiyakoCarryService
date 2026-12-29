#if DEBUG
using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.Quests;
using HarmonyLib;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准测试的"代理任务合成"原语：在战局里凭空造一个**真实可用**的进行中任务，
    /// 让 Mcs 的代理链路（走位 → 执行 → 停 3 秒 → 恢复自主）跑完整，而不是只调一次 `ForceCompleteQuest`。
    ///
    /// 为什么必须落到真玩家档案里：`QuestDataMgr.LoadQuestData` 只从
    /// **`MainPlayer.Profile.QuestsData`** 里筛 `Status == Started` 的任务（`QuestDataMgr.cs:264-283`），
    /// 而且 `_datas` 每 10s 差分刷新一次 —— 直接往 `_datas` 里塞的东西下一 tick 就被清掉。
    ///
    /// 三个必须用反射的私有成员（都已核实，就这三处）：
    ///   · `QuestDataMgr._triggersWithIds` —— **一次性缓存**（只在为 null 时 `FindObjectsOfType`），
    ///     运行期新建的触发器它根本看不见，所以注入前必须先置 null 逼它重扫；
    ///   · `QuestDataMgr.LoadQuestData()` —— private 无参，不等那 ≤10s 的轮询；
    ///   · `ConditionExtensions._datas` —— `AttachedTable&lt;Condition, QuestData&gt;` 缓存，收尾要清。
    ///
    /// ⚠️ **持久化红线**：战局结束时客户端会把整份 in-raid `Profile` 发回服务端，服务端用
    /// `postRaidProfile.Quests` 整体覆盖真实档案（`LocationLifecycleService` 的 `ProcessPostRaidQuests`）。
    /// 而 `SessionResult` 是在 `LocalRaidEnded` **之前**就序列化好的 —— 所以合成任务**必须在撤离前删掉**，
    /// 放到 `GameWorldEndedEvent` 里兜底已经来不及。本类因此要求调用方显式 `RestoreAll()`。
    /// </summary>
    internal static class McsBenchmarkQuestSynthesizer
    {
        private static readonly List<QuestDataClass> _injectedQuests = new();
        private static readonly List<GameObject> _injectedTriggers = new();

        private static bool _reflectionResolved;
        private static System.Reflection.FieldInfo _triggersWithIdsField;
        private static System.Reflection.MethodInfo _loadQuestDataMethod;
        private static System.Reflection.FieldInfo _conditionTableField;

        /// <summary>本局注入过的任务 Id（报告里标注"这一次改动过玩家档案"用）。</summary>
        public static IReadOnlyList<QuestDataClass> InjectedQuests => _injectedQuests;

        /// <summary>
        /// 造一个"任务区"：手工 `TriggerWithId` + `BoxCollider`。
        /// 加 `BoxCollider` 是必须的 —— `QuestData` 构造会 `GetComponentsInChildren&lt;Collider&gt;()`，
        /// 没有碰撞体时 `GetPos()` 会返回 `Vector3.zero`，代理点就跑偏了。
        /// </summary>
        public static GameObject CreateTriggerZone(string zoneId, Vector3 position, float radius = 5f)
        {
            var triggerObject = new GameObject($"McsBenchmarkTrigger_{zoneId}");
            triggerObject.transform.position = position;

            var trigger = triggerObject.AddComponent<TriggerWithId>();
            trigger.SetId(zoneId);

            var boxCollider = triggerObject.AddComponent<BoxCollider>();
            boxCollider.isTrigger = true;

            // 触发区给得大方一点：半径 5m（10×10 的底）、高 6m。
            // 理由：护航是"走到任务区附近"而不是"精准踩点"，底面积给足了才不会出现
            // "看着已经到位、实际从触发体边缘擦过去了"这种无从判断的情况。
            boxCollider.size = new Vector3(radius * 2f, 6f, radius * 2f);

            _injectedTriggers.Add(triggerObject);
            McsBenchmarkLog.Info($"已生成代理任务区：{zoneId} @ {McsBenchmarkLog.FormatVector(position)}"
                               + $"，尺寸 {boxCollider.size.x:F1}×{boxCollider.size.y:F1}×{boxCollider.size.z:F1}"
                               + $"（y 范围 {position.y - boxCollider.size.y * 0.5f:F2} ~ {position.y + boxCollider.size.y * 0.5f:F2}）");
            return triggerObject;
        }

        /// <summary>
        /// 合成一个只带一个条件的进行中任务，塞进真玩家档案，并立刻催 `QuestDataMgr` 重载。
        /// 返回合成出来的 `QuestDataClass`（收尾时由 <see cref="RestoreAll"/> 删掉）。
        /// </summary>
        public static QuestDataClass InjectQuest(Condition condition, string description)
        {
            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
            if (mainPlayer?.Profile?.QuestsData == null)
            {
                McsBenchmarkLog.Error("注入代理任务失败：取不到真玩家的 QuestsData");
                return null;
            }

            var questId = MongoID.Generate().ToString();
            var template = new QuestTemplate(MongoID.Generate().ToString())
            {
                Conditions = new ConditionsDict
                {
                    [EQuestStatus.AvailableForFinish] = new ConditionCollection { condition },
                },
            };

            var quest = new QuestDataClass
            {
                Id = questId,
                Status = EQuestStatus.Started,
                Template = template,
            };

            mainPlayer.Profile.QuestsData.Add(quest);
            _injectedQuests.Add(quest);

            RefreshQuestDataMgr();

            McsBenchmarkLog.Info($"已注入代理任务：{questId}（{description}）");
            return quest;
        }

        /// <summary>
        /// 收尾还原：删掉注入的任务、销毁触发器、清 Mcs 的 `Condition` 缓存，并再催一次重载。
        /// **必须在撤离之前调用**（见类注释里的持久化红线）。
        /// </summary>
        public static void RestoreAll()
        {
            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;

            if (_injectedQuests.Count > 0 && mainPlayer?.Profile?.QuestsData != null)
            {
                foreach (var quest in _injectedQuests)
                {
                    mainPlayer.Profile.QuestsData.Remove(quest);
                }

                McsBenchmarkLog.Info($"已移除注入的代理任务：{_injectedQuests.Count} 个");
            }

            foreach (var triggerObject in _injectedTriggers)
            {
                if (triggerObject != null)
                {
                    UnityEngine.Object.Destroy(triggerObject);
                }
            }

            _injectedTriggers.Clear();
            _injectedQuests.Clear();

            ClearConditionCache();
            RefreshQuestDataMgr();
        }

        /// <summary>
        /// 催 `QuestDataMgr` 立刻重载：先把 `_triggersWithIds` 置 null 逼它重扫触发器，
        /// 再反射调 private 的 `LoadQuestData`（否则要等 ≤10s 的 `ReloadDataLoop`）。
        /// </summary>
        public static void RefreshQuestDataMgr()
        {
            ResolveReflection();

            var questDataMgr = MgrAccessor.Get<QuestDataMgr>();
            if (questDataMgr == null)
            {
                McsBenchmarkLog.Error("催 QuestDataMgr 重载失败：取不到 QuestDataMgr");
                return;
            }

            try
            {
                _triggersWithIdsField?.SetValue(questDataMgr, null);
                _loadQuestDataMethod?.Invoke(questDataMgr, null);
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Error($"催 QuestDataMgr 重载失败：{exception.Message}");
            }
        }

        /// <summary>清 `ConditionExtensions` 的 `AttachedTable&lt;Condition, QuestData&gt;` 缓存。</summary>
        private static void ClearConditionCache()
        {
            ResolveReflection();

            try
            {
                var table = _conditionTableField?.GetValue(null) as AttachedTable<Condition, QuestData>;
                table?.Clear();
            }
            catch (Exception exception)
            {
                McsBenchmarkLog.Warning($"清 Condition 缓存失败（不影响收尾）：{exception.Message}");
            }
        }

        private static void ResolveReflection()
        {
            if (_reflectionResolved)
            {
                return;
            }

            _reflectionResolved = true;

            _triggersWithIdsField = AccessTools.Field(typeof(QuestDataMgr), "_triggersWithIds");
            _loadQuestDataMethod = AccessTools.Method(typeof(QuestDataMgr), "LoadQuestData");
            _conditionTableField = AccessTools.Field(typeof(MiyakoCarryService.Client.Extensions.ConditionExtensions), "_datas");

            if (_triggersWithIdsField == null || _loadQuestDataMethod == null)
            {
                McsBenchmarkLog.Error("代理任务合成：QuestDataMgr 的私有成员解析失败（游戏版本可能变了），"
                                    + "注入的任务不会被 Mcs 认到");
            }
        }
    }
}
#endif
