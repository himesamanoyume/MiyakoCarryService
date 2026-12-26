
using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.SynchronizableObjects;
using UnityEngine;

namespace MiyakoCarryService.Client.Datas
{
    public class TripwireData : ObstacleData
    {
        private TripwireSynchronizableObject _tripwireRef;
        public TripwireSynchronizableObject Tripwire => _tripwireRef;
        public bool IsPlantedByAI;

        public TripwireData(TripwireSynchronizableObject tripwire) : base()
        {
            _tripwireRef = tripwire;
            _colliders = new List<Collider>();
            var player = Singleton<GameWorld>.Instance.GetEverExistedPlayerByID(Tripwire.PlacerRaidId);
            if (player != null)
            {
                IsPlantedByAI = player.IsAI;
            }
        }

        public override Vector3 GetPos() => (Tripwire.FromPosition + Tripwire.ToPosition) * 0.5f;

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
            _tripwireRef = null;
        }
    }
}