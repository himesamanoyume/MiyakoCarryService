
using MiyakoCarryService.Client.Enums;
using UnityEngine;

namespace MiyakoCarryService.Client.Models
{
    public class NavGapInfo
    {
        public ENavGapType Type;
        public Vector3 NearPoint;
        public Vector3 FarPoint;
        public Collider Obstacle;
        public Vector3? ObstacleFace;
        public Vector3[] Way;
    }
}
