
using MiyakoCarryService.Client.Enums;
using UnityEngine;

namespace MiyakoCarryService.Client.Models
{
    internal enum ENavPassage
    {
        None, Cistern, Office, Crate, Bedroom, OfficeEntry, Descent, Sewer, SewerReturn
    }

    public class NavGapInfo
    {
        internal ENavPassage Passage;
        internal Collider Sill;
        internal EFT.Interactive.Door Door;
        internal BoxCollider Trigger;
        internal BoxCollider ReturnReference;
        internal Datas.TransitData Transit;
        internal Datas.ExfilData GroundExit;
        internal EFT.Interactive.ExfiltrationPoint Train;
        internal EFT.Interactive.ExfiltrationPoint Cabin;
        internal bool LeavingCabin;
        internal int IntentVersion;
        internal Collider TrainSurface;
        internal Vector3 TrainOutward;
        internal bool TrainSettled;
        internal bool TrainHop;
        internal bool Shoulder;
        internal Vector3[] Steps;
        public ENavGapType Type;
        public Vector3 NearPoint;
        public Vector3 FarPoint;
        public Collider Obstacle;
        public Vector3? ObstacleFace;
        public Vector3[] Way;
    }
}
