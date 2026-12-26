using UnityEngine;
using MiyakoCarryService.Client.Enums;

namespace MiyakoCarryService.Client.Models
{
    public class VaultHint
    {
        public Vector3 StartPos;
        public Vector3 EndPos;
        public Vector3 Forward;
        internal ENavGapType Type = ENavGapType.Vault;
        internal float Expires;
        internal float Started;
        internal Vector3 Last;
        internal float LastTime;
    }
}