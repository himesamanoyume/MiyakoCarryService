
using MiyakoCarryService.Client.Enums;
using UnityEngine;

namespace MiyakoCarryService.Client.Models
{
    internal enum ENavPassage
    {
        None, Cistern, Office, Crate, Bedroom, OfficeEntry
    }

    public class NavGapInfo
    {
        internal ENavPassage Passage;
        internal Collider Sill;
        public ENavGapType Type;
        public Vector3 NearPoint;
        public Vector3 FarPoint;
        public Collider Obstacle;
        public Vector3? ObstacleFace;
        public Vector3[] Way;
    }
}
