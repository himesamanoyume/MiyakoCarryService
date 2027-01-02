
using System;
using System.Linq;
using EFT.Interactive;
using UnityEngine;

namespace MiyakoCarryService.Client.Datas
{
    public class DamageTriggerData : ObstacleData
    {
        private DamageTrigger _damageTriggerRef;
        public DamageTrigger DamageTrigger => _damageTriggerRef;

        public DamageTriggerData(DamageTrigger damageTrigger) : base()
        {
            _damageTriggerRef = damageTrigger;
            _colliders = damageTrigger.GetComponentsInChildren<Collider>(true).ToList();

        }

        internal void RefreshShapes()
        {
            if (DamageTrigger != null)
            {
                _colliders = DamageTrigger.GetComponentsInChildren<Collider>(true).ToList();
            }
        }

        public override string GetActionName()
        {
            throw new NotImplementedException();
        }

        public override string GetActionTargetName(Vector3 myPlayerPos)
        {
            throw new NotImplementedException();
        }

        public override bool IsDisabled()
        {
            throw new NotImplementedException();
        }

        public override void Dispose()
        {
            base.Dispose();
            _damageTriggerRef = null;
        }
    }
}
