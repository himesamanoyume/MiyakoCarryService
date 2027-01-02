using System.Collections.Generic;
using MiyakoCarryService.Client.Models;
using UnityEngine;

namespace MiyakoCarryService.Client.Utils
{
    public static class PlayerVaultHints
    {
        private static readonly List<VaultHint> _hints = new List<VaultHint>();

        public static IReadOnlyList<VaultHint> All => _hints;

        public static void Add(VaultHint hint)
        {
            if (hint == null || (hint.EndPos - hint.StartPos).sqrMagnitude < 0.09f)
            {
                return;
            }

            var start = hint.StartPos;
            start.y = 0f;
            for (var i = 0; i < _hints.Count; i++)
            {
                var existing = _hints[i].StartPos;
                existing.y = 0f;
                if (hint.Type == _hints[i].Type && Vector3.Dot(hint.Forward, _hints[i].Forward) > 0f
                    && Mathf.Abs(hint.StartPos.y - _hints[i].StartPos.y) < 0.75f && Vector3.Distance(start, existing) <= 1.5f)
                {
                    _hints[i] = hint;
                    return;
                }
            }

            if (_hints.Count >= 128)
            {
                _hints.RemoveAt(0);
            }

            _hints.Add(hint);
        }

        public static bool TryFind(Vector3 anchor, Vector3 dir, out VaultHint hint, float maxDistance = 3f, bool includePassages = false)
        {
            hint = null;
            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f)
            {
                return false;
            }

            var direction = dir.normalized;
            var best = float.MaxValue;
            foreach (var candidate in _hints)
            {
                if (candidate.Expires > 0f && Time.time > candidate.Expires || !includePassages && candidate.Type is not (Enums.ENavGapType.Vault or Enums.ENavGapType.StepUp))
                {
                    continue;
                }

                var toStart = candidate.StartPos - anchor;
                if (Mathf.Abs(toStart.y) > 0.75f)
                {
                    continue;
                }

                toStart.y = 0f;
                var distance = toStart.magnitude;
                if (distance > maxDistance)
                {
                    continue;
                }

                var forward = candidate.Forward;
                forward.y = 0f;
                if (forward.sqrMagnitude < 0.01f)
                {
                    continue;
                }

                if (Vector3.Dot(forward.normalized, direction) < 0.5f)
                {
                    continue;
                }

                if (distance < best)
                {
                    best = distance;
                    hint = candidate;
                }
            }

            return hint != null;
        }

        public static void Clear()
        {
            PlayerVaultHintRecorder.Clear();
            _hints.Clear();
        }
    }
}
