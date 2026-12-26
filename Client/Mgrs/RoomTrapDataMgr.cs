
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using EFT.GameTriggers;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using System;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class RoomTrapDataMgr : LabyrinthDataMgr
    {
        public RoomTrapDataMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public ConcurrentDictionary<ELabyrinthTrapType, HashSet<TriggerZoneData>> TrapDatas;

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            if (!Tools.IsHost)
            {
                return;
            }
            if (!_shouldInit)
            {
                return;
            }
            TrapDatas = new();
            LoadData(LoadRoomTrap);
        }

        public override void OnRaidEnded()
        {
            base.OnRaidEnded();
            if (TrapDatas != null)
            {
                TrapDatas.Clear();
            }
            TrapDatas = null;
        }

        private void LoadRoomTrap()
        {
            if (TrapDatas == null)
            {
                TrapDatas = new();
            }

            var triggerZones = FindObjectsOfType<TriggerZone>(true);
            foreach (var triggerZone in triggerZones)
            {
                var triggerZoneId = triggerZone._triggerId;
                foreach ((var labyrinthTrapType, var ids) in Classification.LabyrinthTrapIds)
                {
                    if (!ids.Contains(triggerZoneId))
                    {
                        continue;
                    }

                    var data = triggerZone.GetData(triggerZoneId);
                    if (data != null)
                    {
                        var triggerZoneDatas = TrapDatas.GetOrAdd(labyrinthTrapType, _ => new());
                        triggerZoneDatas.Add(data);
                    }
                }
            }
        }

        public bool IsTrapDisabled(int labyrinthTrapType)
        {
            var trapType = (ELabyrinthTrapType)labyrinthTrapType;
            if (TrapDatas == null)
            {
                return false;
            }
            var triggerZoneDatas = TrapDatas.GetOrAdd(trapType, _ => new());
            return triggerZoneDatas.Count > 0 && triggerZoneDatas.All(triggerZoneData => TriggersEmitter.Instance._ignoreTriggers.Contains(triggerZoneData.Id));
        }
    }
}
