using System.Collections.Generic;
using EFT;
using EFT.Vehicle;
using Comfort.Common;
using UnityEngine;
using UnityEngine.AI;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;

namespace MiyakoCarryService.Client.Utils
{
    internal static class PlayerVaultHintRecorder
    {
        private static readonly Dictionary<System.IntPtr, VaultHint> _pending = new Dictionary<System.IntPtr, VaultHint>();

        private static readonly Dictionary<System.IntPtr, VaultHint> _tracks = new();

        internal static void Clear()
        {
            _pending.Clear();
            _tracks.Clear();
        }

        internal static void Forget(MovementContext movement)
        {
            if (movement == null)
            {
                return;
            }

            _pending.Remove(movement.Pointer);
            _tracks.Remove(movement.Pointer);
        }

        private static bool Valid(Player player) => player != null && !player.IsAI && player.HealthController?.IsAlive == true
            && player.BtrState == EPlayerBtrState.Outside;

        internal static bool Continuous(float elapsed, float distance) => elapsed is >= 0f and <= 0.45f && distance <= 0.4f + elapsed * 9f;

        private static VaultHint Start(Vector3 at, ENavGapType type) => new()
        {
            StartPos = at,
            Last = at,
            Started = Time.time,
            LastTime = Time.time,
            Type = type
        };

        private static bool Advance(VaultHint hint, Vector3 at)
        {
            if (!Continuous(Time.time - hint.LastTime, Vector3.Distance(at, hint.Last)) || Time.time - hint.Started > 8f)
            {
                return false;
            }

            hint.Last = at;
            hint.LastTime = Time.time;
            return true;
        }

        internal static void Observe(Player player)
        {
            var movement = player?.MovementContext;
            if (movement == null)
            {
                return;
            }

            if (!Valid(player))
            {
                Forget(movement);
                return;
            }
            var at = player.Position;
            if (_pending.TryGetValue(movement.Pointer, out var vault))
            {
                if (!Advance(vault, at))
                {
                    Forget(movement);
                }

                return;
            }
            var low = movement.IsInPronePose || movement.PoseLevel < 0.25f;
            if (_tracks.TryGetValue(movement.Pointer, out var track))
            {
                if (Time.time - track.LastTime < 0.1f)
                {
                    return;
                }

                if (!Advance(track, at))
                {
                    Forget(movement);
                    return;
                }
                if (!movement.IsGrounded)
                {
                    _tracks.Remove(movement.Pointer);
                    return;
                }
                if (movement.IsInPronePose)
                {
                    track.Type = ENavGapType.Crawl;
                }

                var length = Vector3.Distance(at, track.StartPos);
                if (low && length < 2.2f)
                {
                    return;
                }

                _tracks.Remove(movement.Pointer);
                if (length >= 0.65f && NavMesh.SamplePosition(at, out var hit, 0.35f, -1)
                    && NavGapDetector.BridgeSpan(track.StartPos, hit.position) && NavGapDetector.CanStand(at)
                    && NavMesh.Raycast(track.StartPos, hit.position, out _, -1))
                {
                    Record(track, hit.position);
                }
            }
            if (low && movement.IsGrounded && NavMesh.SamplePosition(at, out var start, 0.3f, -1))
            {
                _tracks[movement.Pointer] = Start(start.position, movement.IsInPronePose ? ENavGapType.Crawl : ENavGapType.Crouch);
            }
        }

        private static bool IsPlayer(MovementContext movement)
        {
            if (movement == null || !Singleton<GameWorld>.Instantiated)
            {
                return false;
            }

            foreach (var player in Singleton<GameWorld>.Instance.AllPlayersEverExisted)
            {
                if (player != null && player.MovementContext?.Pointer == movement.Pointer)
                {
                    return Valid(player);
                }
            }

            return false;
        }

        public static void OnEnter(MovementContext movementContext)
        {
            if (!IsPlayer(movementContext))
            {
                return;
            }

            Forget(movementContext);
            _pending[movementContext.Pointer] = Start(movementContext.TransformPosition, ENavGapType.Vault);
        }

        public static void OnExit(MovementContext movementContext)
        {
            if (movementContext == null || !_pending.TryGetValue(movementContext.Pointer, out var hint))
            {
                return;
            }

            _pending.Remove(movementContext.Pointer);
            var at = movementContext.TransformPosition;
            if (!IsPlayer(movementContext) || !Advance(hint, at) || (at - hint.StartPos).sqrMagnitude > 25f)
            {
                return;
            }

            Record(hint, at);
        }

        private static void Record(VaultHint hint, Vector3 at)
        {
            hint.EndPos = at;
            hint.Forward = (at - hint.StartPos).normalized;
            hint.Expires = Time.time + 120f;
            PlayerVaultHints.Add(hint);
        }
    }
}
