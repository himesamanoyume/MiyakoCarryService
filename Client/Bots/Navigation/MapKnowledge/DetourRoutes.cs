using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Navigation;

// 一条路线可以同时经过山脊和车场。保留全部命中项，不能用最先命中的路线覆盖其他限制。
[System.Flags]
internal enum RouteHazard
{
    None = 0,
    EastPower = 1,
    WestRidge = 2,
    OuterTurn = 4,
    Bench = 8,
    Railing = 16,
    TrainSlope = 32,
    Yard = 64,
    MeshGate = 128,
    StreetsExit = Bench | Railing,
    WoodsTransit = WestRidge | Yard
}

public partial class NavBridge
{
    // 首点是角色所在位置，可能正在离开障碍。原路、绕行候选和历史接路均只检查后续拐点。
    internal static RouteHazard RouteHazards(Vector3[] path, RouteHazard inspect)
    {
        var found = RouteHazard.None;
        for (var i = 1; i < path.Length && found != inspect; i++)
        {
            var point = path[i];
            var remaining = inspect & ~found;
            if ((remaining & RouteHazard.EastPower) != 0 && PowerTurn(point))
            {
                found |= RouteHazard.EastPower;
            }
            if ((remaining & RouteHazard.WestRidge) != 0 && WestRidge(point))
            {
                found |= RouteHazard.WestRidge;
            }
            if ((remaining & RouteHazard.OuterTurn) != 0 && OuterTurn(point))
            {
                found |= RouteHazard.OuterTurn;
            }
            if ((remaining & RouteHazard.Bench) != 0 && StreetBench(point))
            {
                found |= RouteHazard.Bench;
            }
            if ((remaining & RouteHazard.Railing) != 0 && StreetRailing(point))
            {
                found |= RouteHazard.Railing;
            }
            if ((remaining & RouteHazard.TrainSlope) != 0 && TrainSlope(point))
            {
                found |= RouteHazard.TrainSlope;
            }
            if ((remaining & RouteHazard.Yard) != 0 && YardTurn(point))
            {
                found |= RouteHazard.Yard;
            }
            if ((remaining & RouteHazard.MeshGate) != 0 && D2MeshGate(point))
            {
                found |= RouteHazard.MeshGate;
            }
        }
        return found;
    }

    internal static bool StreetBench(Vector3 point) => Arrived(point, new(-28.56f, 1.832f, 174.22f), 0.5f) || Arrived(point, new(-28.56f, 1.424f, 179.52f), 0.5f);
    internal static bool WestRidge(Vector3 point) => Arrived(point, new(-261.1f, 28.397f, -573.8f), 0.5f) || Arrived(point, new(-260.7f, 28.047f, -575f), 0.5f);
    internal static bool PowerTurn(Vector3 point) => Arrived(point, new(115.4f, -7.064f, -14.1f), 0.5f);
    internal static bool OuterTurn(Vector3 point) => Arrived(point, new(110.43f, 23.18f, 184.79f), 0.5f) || Arrived(point, new(124.91f, 24.391f, 163.513f), 0.5f);
    internal static bool StreetRailing(Vector3 point) => Arrived(point, new(-143.718f, 2.087f, 190.944f), 0.5f) || Arrived(point, new(-143.922f, 2.138f, 191.556f), 0.5f);
    internal static bool YardTurn(Vector3 point) => Arrived(point, new(36.90f, 4.897f, -588.1f), 0.5f);
    internal static bool TrainSlope(Vector3 point) => Arrived(point, new(-258.9f, 17.197f, -680.4f), 0.5f) || Arrived(point, new(-252.9f, 20.147f, -685.5f), 0.5f);
    internal static bool D2MeshGate(Vector3 point) => Arrived(point, new(-60.80f, -6.714f, -5.40f), 0.5f);
}

// 路线按接入方向命名；只保存中间点。是否能走、能否入区仍由本局的规划器复核。
internal static class ReserveRoutes
{
    internal static readonly Vector3 PowerEntrance = new(-62.413f, -7.048f, 74.322f);
    internal static readonly Vector3 EastPowerWire = new(112.284f, -5.933f, -15.379f);
    internal static readonly Vector3[] EastPowerDirect =
    [
        new(95.98f,-6.89f,-56.02f), new(-16.63f,-6.92f,-55.97f), new(-22.81f,-6.83f,2.73f), new(-54.49f,-6.94f,63.58f)
    ];
    internal static readonly Vector3[] EastPowerBypass =
    [
        new(112.14f,-7.02f,-45.41f), new(95.98f,-6.89f,-56.02f), new(96.82f,-6.84f,-34.2f), new(89.72f,-6.88f,-7.07f),
        new(-28.93f,-6.89f,41.54f), new(-54.49f,-6.94f,63.58f)
    ];
    internal static readonly Vector3[] LeverFromNorthFence =
    [
        new(-60.68f, 0.88f, 136.14f), new(-76.4f, -2.314f, 133.7f), new(-78.4f, -6.614f, 116.9f),
        new(-87.8f, -6.814f, 110.5f), new(-102.3f, -7.064f, 106.2f), new(-137.17f, -6.91f, 63.97f),
        new(-153.61f, -6.81f, 67.99f), new(-158.92f, -9.14f, 70.27f), new(-137.41f, -10.36f, 64.73f),
        new(-116.33f, -14.54f, 57.31f)
    ];
    internal static readonly Vector3[] CustomsTransitBypass =
    [
        new(132.12f,-6.66f,-146.57f), new(128.46f,-6.83f,-108.02f), new(91.9f,-6.214f,-112.3f),
        new(59.4f,-5.064f,-120.2f), new(-1.3f,-5.064f,-116.8f), new(-81.2f,-6.964f,-107.1f)
    ];
    internal static readonly Vector3[] WoodsTransitFromStation =
    [
        new(98.46f, -6.96f, -41.92f), new(98.28f, -6.93f, -54.85f), new(107.21f, -6.95f, -68.76f),
        new(110.70f, -6.95f, -80.02f), new(116.04f, -6.89f, -96.33f), new(161.1f, -5.21f, -167.76f), new(203.37f, -6.86f, -197.09f)
    ];
}

internal static class StreetsRoutes
{
    internal static readonly Vector3[] BenchBypass =
    [
        new(-24.06f,1.44f,160.01f), new(-33.37f,1.44f,159.35f), new(-45.85f,1.43f,165.73f),
        new(-53.08f,1.42f,169.67f), new(-54.65f,1.42f,174.01f), new(-56.56f,1.42f,187.69f), new(-103.122f,1.985f,197.88f), new(-135.66f,2.189f,216.852f)
    ];
    internal static readonly Vector3[] BenchFromEast =
    [
        new(-9.53f,2.02f,180.50f), new(-16.10f,1.44f,184.09f), new(-26.50f,1.38f,188.76f),
        new(-35.35f,2.21f,193.37f), new(-72.40f,2.13f,203.97f), new(-135.66f,2.189f,216.852f)
    ];
    internal static readonly Vector3[] Railing = [new(-141.93f, 1.98f, 189.96f), new(-142.596f, 2.138f, 191.556f), new(-144.70f, 2.21f, 194.97f)];
    internal static readonly Vector3[] RailingBypass = [new(-103.122f, 1.985f, 197.88f), new(-135.66f, 2.189f, 216.852f), new(-146.982f, 2.24f, 218.178f)];
}

internal static class LighthouseRoutes
{
    internal static readonly Vector3[] WestRidge =
    [
        new(-321.08f,26.84f,-609.30f), new(-290.46f,28.45f,-634.85f), new(-278.49f,17.84f,-653.49f),
        new(-261.84f,12.16f,-662.39f), new(-251.31f,10.19f,-655.62f), new(-241.79f,12.34f,-675.69f), new(-218.76f,6.97f,-704.07f), new(-196.25f,4.98f,-750.48f)
    ];
    internal static readonly Vector3[] WestRidgeBypass =
    [
        new(-350.83f,27.43f,-578.8f), new(-321.08f,26.84f,-609.30f), new(-290.46f,28.45f,-634.85f), new(-278.49f,17.84f,-653.49f),
        new(-288.83f,18.91f,-675.19f), new(-271.15f,13.65f,-716.65f), new(-240.10f,12.48f,-780.57f), new(-153.49f,10.62f,-787.98f)
    ];
    internal static readonly Vector3[] WoodsYard =
    [
        new(41.46f,4.68f,-586.71f), new(37.82f,4.89f,-588.07f), new(36.45f,4.94f,-590.61f), new(34.96f,4.94f,-593.42f), new(29.44f,4.97f,-628.59f)
    ];
    internal static readonly Vector3[] WoodsYardShort = [new(45.90f, 4.64f, -586.45f), new(37.82f, 4.89f, -588.07f), new(36.45f, 4.94f, -590.61f)];
    internal static readonly Vector3[] ReserveTransit =
    [
        new(-203.46f,4.43f,-605.70f), new(-221.81f,5.65f,-645.82f), new(-238.55f,10.65f,-669.69f), new(-243.97f,17.12f,-683.04f),
        new(-260.91f,18.22f,-682.58f), new(-271.42f,16.43f,-712.22f), new(-269.31f,14.29f,-746.34f), new(-276.16f,14.25f,-762.14f)
    ];
    internal static readonly Vector3[] ReserveTransitBypass =
    [
        new(-203.31f,4.56f,-620.38f), new(-210.08f,4.53f,-663.33f), new(-226.64f,9.32f,-703.39f), new(-243.45f,9.40f,-742.16f), new(-271.45f,13.68f,-773.42f)
    ];
    internal static readonly Vector3[] TrainSlope =
    [
        new(-250.89f, 10.14f, -655.09f), new(-245.4f, 8.997f, -663.4f), new(-242.9f, 9.647f, -667.8f),
        new(-239.9f, 15.047f, -680.7f), new(-225.4f, 10.047f, -696.4f)
    ];
    internal static readonly Vector3[] TrainSlopeBypass = [new(-245.4f, 8.997f, -663.4f), new(-241.5f, 14.197f, -679.3f), new(-221.3f, 7.547f, -701.6f)];
    internal static readonly Vector3[] TrainYard = [new(44.24f, 4.714f, -582.91f), new(37.5f, 4.897f, -588.1f), new(36.4f, 4.947f, -591.7f), new(29.10f, 4.947f, -600.60f)];
    internal static readonly Vector3[] TrainYardBypass = [new(44.24f, 4.714f, -582.91f), new(36.4f, 4.947f, -591.7f), new(29.10f, 4.947f, -620.80f)];
}

internal static class ShorelineRoutes
{
    internal static readonly Vector3[] RailBridgeFromSouth =
    [
        new(-400.22f,-7.35f,-105.48f), new(-417.25f,-37.06f,18.46f), new(-513.96f,-34.22f,143.25f),
        new(-650.49f,-46.24f,238.23f), new(-724.68f,-49.25f,284.76f)
    ];
    internal static readonly Vector3[] RailBridge =
    [
        new(-322.56f,-37.64f,161.28f), new(-453.06f,-27.695f,180.18f), new(-545.67f,-36.11f,183.87f),
        new(-645.12f,-46.46f,230.4f), new(-724.68f,-49.25f,284.76f)
    ];
    internal static readonly Vector3[] RailBridgeBypass =
    [
        new(-458.47f,-36.60f,2.45f), new(-555.71f,-39.09f,-7.96f), new(-613.99f,-38.66f,-9.68f), new(-645.12f,-46.46f,230.4f)
    ];
}
