using System;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Utils;
using UnityEngine;
using UnityEngine.AI;

namespace MiyakoCarryService.Client.Datas
{
    public class DoorData : InteractableObjectData
    {
        private Door _doorRef;
        public Door Door => _doorRef;
        private BotOwner _operator;
        private float _busyUntil;
        private bool _openedLock;

        public DoorData(Door door) : base()
        {
            _doorRef = door;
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
            Release(_operator);
            _doorRef = null;
            _operator = null;
        }

        public override Vector3 GetPos() => Door.GetInteractionPosition(Door.transform.position);

        internal bool Reserve(BotOwner owner)
        {
            if (owner == null)
            {
                return false;
            }

            if (_operator != null && _operator.Pointer != owner.Pointer)
            {
                if (!_operator.IsDead && Time.time < _busyUntil)
                {
                    return false;
                }

                Release(_operator);
            }
            _operator = owner;
            _busyUntil = Time.time + 6f;
            return true;
        }

        internal void Release(BotOwner owner)
        {
            if (_operator?.Pointer != owner?.Pointer)
            {
                return;
            }

            if (_openedLock && Door != null && Door.DoorState == EDoorState.Shut)
            {
                Door.Lock();
            }

            _openedLock = false;
            _operator = null;
        }

        internal void Open(BotOwner owner)
        {
            var door = Door;
            if (owner == null || _operator?.Pointer != owner.Pointer || door == null)
            {
                return;
            }

            _openedLock = door.DoorState == EDoorState.Locked;
            if (_openedLock)
            {
                door.DoorState = EDoorState.Shut;
            }

            owner.GetPlayer.StartInteraction(door, new InteractionResult(EInteractionType.Open), new Action(() => { }));
        }

        internal static float SwingSample(float arc) => Mathf.Abs(arc) is >= 35f and <= 180f ? Mathf.Clamp(arc, -90f, 90f) : 0f;

        internal static float Retreat(float width, float distance, float swing) => width is >= 0.5f and <= 1.8f
            && distance is >= 0f and <= 3f && Mathf.Abs(swing) > 0.025f
            ? swing > 0f ? Mathf.Clamp(width + 0.45f - distance, 0.7f, 1.65f) : 0.85f : 0f;

        internal static bool CanSlide(bool toward, float back, float across, float elapsed) => !toward
            && back is >= 0.32f and <= 1.65f && across is >= -0.1f and < 0.58f && elapsed >= 0.12f;

        internal static bool HandleLeg(int steps, float initial, float left, float previous, float length) => steps is >= 0 and < 12
            && initial >= 12f && left >= 2f && left <= initial - 5f && left <= previous - 5f && length is >= 5f and <= 180f;

        internal static bool SameSide(Vector3 at, Vector3 stance, Vector3 handle)
        {
            var normal = stance - handle;
            normal.y = 0f;
            return Vector3.Dot(at - handle, normal) > 0f;
        }

        internal static readonly Vector3 GateOrigin = new(448.624f, -14.173f, 66.384f);

        internal static bool WoodsGate(string map, string id, Vector3 handle) => map == "Woods" && id == "door_woods_combined_00025"
            && (handle - GateOrigin - Vector3.up).sqrMagnitude < 1f;

        internal static bool GateOverrun(Vector3 at, Vector3 stance)
        {
            var delta = at - stance;
            return delta.x < 0f && delta.z >= 0f && at.z >= 66.45f && Mathf.Abs(delta.y) <= 0.25f
                && delta.x * delta.x + delta.z * delta.z <= 0.16f;
        }

        internal static Vector3 GateOffset(int index) => index switch
        {
            0 => new(-0.85f, 0f, 0.35f),
            1 => new(-0.7f, 0f, 0.5f),
            _ => new(-0.6f, 0f, 0.25f)
        };

        internal bool TryApproach(BotOwner owner, out Vector3 point, Vector3? previous = null)
        {
            point = default;
            var door = Door;
            if (door == null || !door.isActiveAndEnabled || !door.Operatable || door.DoorState is not (EDoorState.Locked or EDoorState.Shut))
            {
                return false;
            }

            var start = owner.Position;
            var at = start;
            at.y = door.transform.position.y;
            var first = door.GetInteractionPosition(at);
            var handle = door.GetViewDirection(at);
            var woods = WoodsGate(owner.GetPlayer.Location, door.Id, handle);
            var second = door.GetInteractionPosition(handle + (handle - first) * 2f);
            Vector3? distant = null;
            var best = float.MaxValue;
            foreach (var side in new[] { first, second })
            {
                var cellars = owner.GetPlayer.Location == "factory4_day" && door.Id == "door_Factory_Rework_Basement_00006"
                    && (side - new Vector3(66.02f, -1.607f, -28.471f)).sqrMagnitude <= 0.25f;
                var stance = cellars ? new Vector3(66.02f, -2.61f, -28.47f) : side;
                if (!cellars && door.LockHandle != null)
                {
                    stance.y = handle.y - 1f;
                }

                var tangent = Vector3.Cross(Vector3.up, side - handle).normalized;
                for (var i = 0; i < 3; i++)
                {
                    var probe = woods ? GateOrigin + GateOffset(i) : stance + tangent * (i == 0 ? 0f : i == 1 ? 0.2f : -0.2f);
                    if (!Physics.Raycast(probe + Vector3.up * 0.85f, Vector3.down, out var floor, 2.2f,
                        LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore) || floor.normal.y < 0.75f
                        || !NavMesh.SamplePosition(floor.point, out var hit, 0.25f, -1))
                    {
                        continue;
                    }

                    var pos = hit.position;
                    if (woods && (pos.z < 66.45f || !NavBridge.Arrived(probe, pos, 0.16f))
                        || cellars && (pos.x > 66.15f || !NavBridge.Arrived(probe, pos, 0.25f)) || !SameSide(pos, side, handle)
                        || !NavGapDetector.CanStand(pos) || TrapAvoidanceMgr.Blocked(pos, pos, owner) || !CanReachHandle(pos, woods))
                    {
                        continue;
                    }

                    Vector3[] path = [start];
                    if (!NavBridge.Arrived(start, pos, 0.25f) && !NavBridge.TryLeg(start, pos, out path))
                    {
                        if (!previous.HasValue && !distant.HasValue && owner.GetPlayer.Location == "Shoreline"
                            && door.Id == "door_Shoreline_Sanatorium_indoor_00289" && door.KeyId == "679b9716597ba2ed120c3d3f"
                            && (start - pos).sqrMagnitude >= 144f && SameSide(start, side, handle))
                        {
                            distant = pos;
                        }

                        continue;
                    }
                    if (TrapAvoidanceMgr.Current != null && (!TrapAvoidanceMgr.Current.TryRoute(owner, start, ref path, 1) || path.Length > 1 && !TrapAvoidanceMgr.Current.ClearDetour(owner, path)))
                    {
                        continue;
                    }

                    var length = NavGapDetector.PathLength(path);
                    if (previous.HasValue && NavBridge.Arrived(previous.Value, pos, 0.15f))
                    {
                        length += 5f;
                    }

                    if (!SameSide(start, side, handle))
                    {
                        length += 2f;
                    }

                    if (length >= best || !SameSide(path[^1], side, handle))
                    {
                        continue;
                    }

                    var crosses = false;
                    for (var j = 1; j < path.Length; j++)
                    {
                        if (Physics.Linecast(path[j - 1] + Vector3.up, path[j] + Vector3.up, out var wall,
                            LayersMaskController.PlayerStaticCollisionsMask, QueryTriggerInteraction.Ignore) && wall.collider.GetComponentInParent<Door>() == door)
                        {
                            crosses = true;
                            break;
                        }
                    }
                    if (crosses)
                    {
                        continue;
                    }

                    best = length;
                    point = pos;
                }
            }
            if (best == float.MaxValue && distant.HasValue)
            {
                point = distant.Value;
                return true;
            }
            return best < float.MaxValue;
        }

        internal bool CanReachHandle(Vector3 at, bool woods)
        {
            var door = Door;
            var handle = door.GetViewDirection(at);
            return (woods ? at.z >= 66.45f && Vector3.ProjectOnPlane(at - handle, Vector3.up).sqrMagnitude <= 2.25f
                : NavBridge.Arrived(at, door.GetInteractionPosition(at), 0.5f)) && (at - handle).sqrMagnitude <= 6.25f
                && (!Physics.Linecast(at + Vector3.up, handle, out var wall, LayersMaskController.PlayerStaticCollisionsMask,
                    QueryTriggerInteraction.Ignore) || wall.collider.GetComponentInParent<Door>() == door);
        }

        public override string Id() => Door.Id;

        public override bool IsProxyActionDisabled() => true;

        public override InteractableObject GetInteractiveObject() => Door;
    }
}
