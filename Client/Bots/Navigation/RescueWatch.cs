using EFT;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Bots.Navigation
{
    public class RescueWatch
    {
        public Vector3 LastGoodPos;
        public bool HasLastGood;
        public Vector3 Anchor;
        public float AnchorTime;
        public float NextProbeTime;
        private int _linkFailAttempts;
        private Vector3 _linkFailOrigin;

        internal static bool IsWithinRescueDistance(Vector3 origin, Vector3 point, int attempts)
        {
            var distance = 5f + Mathf.Min(attempts * 0.5f, 10f);
            return origin.McsSqrDistance(point) <= distance * distance;
        }

        public void Update(BotOwner botOwner, Vector3 position, bool isCrossing)
        {
            var now = Time.time;
            if (now >= NextProbeTime)
            {
                NextProbeTime = now + 0.5f;
                if (NavMesh.SamplePosition(position, out var sample, 0.5f, -1))
                {
                    if (TrapAvoidanceMgr.Blocked(sample.position, sample.position, botOwner))
                    {
                        AnchorTime = now;
                        return;
                    }
                    LastGoodPos = sample.position;
                    HasLastGood = true;
                    _linkFailAttempts = 0;
                    Anchor = position;
                    AnchorTime = now;
                    return;
                }
            }

            if (isCrossing || !HasLastGood)
            {
                return;
            }

            if (_linkFailAttempts == 0)
            {
                _linkFailOrigin = position;
            }

            if (position.McsSqrDistance(Anchor) > 0.5f * 0.5f)
            {
                Anchor = position;
                AnchorTime = now;
                return;
            }

            if (now - AnchorTime < 3f)
            {
                return;
            }

            Anchor = position;
            AnchorTime = now;
            NextProbeTime = now + 1f;
            _linkFailAttempts++;
            if (!IsWithinRescueDistance(_linkFailOrigin, LastGoodPos, _linkFailAttempts)
                || !IsWithinRescueDistance(position, LastGoodPos, _linkFailAttempts)
                || !NavGapDetector.CanStand(LastGoodPos)
                || TrapAvoidanceMgr.Blocked(position, LastGoodPos, botOwner)
                || Physics.Linecast(position + Vector3.up, LastGoodPos + Vector3.up,
                    LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore))
            {
                return;
            }
            NavGapExecutor.RescueInProgress = true;
            try
            {
                var deltaMove = LastGoodPos - botOwner.Mover._prevSuccessLinkedFrom;
                botOwner.Mover.SetPlayerToNavMesh(LastGoodPos, deltaMove, out var _);
            }
            finally
            {
                NavGapExecutor.RescueInProgress = false;
            }
        }
    }
}
