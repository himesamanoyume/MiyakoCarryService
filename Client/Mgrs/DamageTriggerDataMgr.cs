

using EFT.Interactive;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using System;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class DamageTriggerDataMgr : LabyrinthDataMgr
    {
        public DamageTriggerDataMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            if (!Tools.IsHost)
            {
                return;
            }
            LoadData(LoadDamageTrigger);
        }

        internal void Register(DamageTrigger source)
        {
            if (_datas == null || source == null)
            {
                return;
            }

            var data = source.GetData();
            if (data != null && !_datas.Add(data))
            {
                data.RefreshShapes();
            }
        }

        private void LoadDamageTrigger()
        {
            var damageTriggers = FindObjectsOfType<DamageTrigger>(true);
            foreach (var damageTrigger in damageTriggers)
            {
                var data = damageTrigger.GetData();
                if (data != null)
                {
                    _datas.Add(data);
                }
            }
        }
    }
}
