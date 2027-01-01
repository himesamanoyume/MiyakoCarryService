#if DEBUG
using System.Collections;
using System.Collections.Generic;
using EFT;
using MiyakoCarryService.Client.Bots.Brain.Logics;
using MiyakoCarryService.Client.Bots.Navigation;
using MiyakoCarryService.Client.Enums;
using MiyakoCarryService.Client.Models;
using UnityEngine.AI;
using MiyakoCarryService.Client.Test.Anchors;
using MiyakoCarryService.Client.Test.Harness;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Tests
{
    internal sealed class McsBenchmarkMapRoutesTest : McsBenchmarkTestBase
    {
        public override string Id => "Nav.MapRoutes";
        public override string Title => "地图候选与通道边界";
        public override string Description => "检查地图、楼层、通行方向和危险绕行的适用范围，不计入战局实走结果。";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var map = McsBenchmarkRaidDriver.BenchmarkLocationId;
            context.Check("nav.flare", "只对指定地图的同名信号弹出口复核放行",
                Mgrs.TrapAvoidanceMgr.FlareExit("bigmap", "ex_customs_pmc_flare")
                && !Mgrs.TrapAvoidanceMgr.FlareExit("bigmap", "customs_sniper_exit")
                && Mgrs.TrapAvoidanceMgr.FlareExit("Interchange", "ex_interchange_pmc_sniper")
                && Mgrs.TrapAvoidanceMgr.FlareExit("Sandbox", "Sniper_exit")
                && Mgrs.TrapAvoidanceMgr.FlareExit("TarkovStreets", "E9_sniper")
                && Mgrs.TrapAvoidanceMgr.FlareExit("Woods", "wood_sniper_exit")
                && Mgrs.TrapAvoidanceMgr.FlareExit("Sandbox_high", "Sniper_exit")
                && !Mgrs.TrapAvoidanceMgr.FlareExit("Woods", "Sniper_exit"));
            context.Check("nav.map", "实际地图与本轮设置一致", GameLoop.Instance.MyPlayer?.Location == map, map);
            context.Check("nav.signalVariant", "五版信号口仅立交桥使用 T427，拒绝四版末段",
                NavBridge.SignalRoad("Interchange", "ex_interchange_pmc_sniper") is { Length: 26 } road427
                && NavBridge.Arrived(road427[^1], new(552.5217f,27.8999f,84.5945f), 0.01f)
                && NavBridge.SignalRoad("Sandbox", "Sniper_exit") == null && NavBridge.SignalRoad("Sandbox_high", "Sniper_exit") == null
                && NavBridge.SignalRoad("TarkovStreets", "E9_sniper") == null && NavBridge.SignalRoad("bigmap", "customs_sniper_exit") == null
                && NavBridge.SignalRoad("Woods", "wood_sniper_exit") == null);
            Vector3[] lane = [Vector3.zero, Vector3.forward * 8f];
            context.Check("nav.ground50", "普通末段不要求信号，按同版出口身份隔离",
                NavBridge.GroundRoad("Interchange", "ex_interchange_scav_railway") != null
                && NavBridge.GroundRoad("Lighthouse", "Coastal_South_Road") != null
                && NavBridge.GroundRoad("Shoreline", "CCP Temporary") != null
                && NavBridge.GroundRoad("Shoreline", "Coastal_South_Road") == null
                && !Mgrs.TrapAvoidanceMgr.FlareExit("Interchange", "ex_interchange_scav_railway"));
            context.Check("nav.transit50", "五版末路、破冰船及终点站按地图和目的地隔离",
                Datas.TransitData.SurveyPoint("Woods", "tr_woods_eol_01", 101, "End_of_line")
                && Datas.TransitData.SurveyPoint("Woods", "tr_woods_eol_02", 102, "End_of_line")
                && !Datas.TransitData.SurveyPoint("Woods", "tr_woods_eol_02", 101, "End_of_line")
                && Datas.TransitData.SurveyPoint("Shoreline", "SHO_TRANSIT_25", 25, "Terminal")
                && Datas.TransitData.SurveyPoint("Shoreline", "SHO_TRANSIT_51", 51, "Icebreaker")
                && Datas.TransitData.SurveyPoint("Lighthouse", "tr_lighthouse_icebreaker", 51, "Icebreaker")
                && !Datas.TransitData.SurveyPoint("Lighthouse", "SHO_TRANSIT_51", 51, "Icebreaker")
                && Datas.TransitData.PortNight(21) && Datas.TransitData.PortNight(5)
                && !Datas.TransitData.PortNight(20) && !Datas.TransitData.PortNight(6));
            context.Check("nav.signalJoin", "可从段中接入，排除异层及远端",
                NavBridge.SignalJoin(lane, new(1.5f,0f,4f), out var join) == 1 && join == Vector3.forward * 4f
                && NavBridge.SignalJoin(lane, new(2f,0f,4f), out _) == -1 && NavBridge.SignalJoin(lane, new(0f,0.7f,4f), out _) == -1);
            context.Check("nav.signalSlope", "碎石坡度受角色上限和四十五度共同限制，局部偏移不放宽普通路线",
                NavGapDetector.SignalNormal(45f) < 0.74f && NavGapDetector.SignalNormal(40f) > 0.74f
                && NavGapDetector.SignalNormal(70f) == NavGapDetector.SignalNormal(45f) && NavGapDetector.SignalNormal(float.NaN) == 0.75f
                && NavBridge.OnSegment(lane[0], lane[1], new(0.4f,0.1f,2f), 0.6f) && !NavBridge.OnRoute(lane, new(0.4f,0.1f,2f))
                && !NavBridge.OnSegment(lane[0], lane[1], new(0.61f,0f,2f), 0.6f));
            var hole = new Vector3(-219.92f,22.79f,-37.02f);
            var safe = new Vector3(-47.73f,22.97f,44.055f);
            var inner = new Vector3(-557.324f,9.321f,-67.05f);
            context.Check("nav.exitHints", "围栏缺口与安全屋按主盒和接入楼层选点，森林内坡拒绝偏移主盒",
                NavBridge.ExitHints("Interchange", "Hole Exfill", hole, new(-155f,26f,18f)) == null
                && NavBridge.ExitHints("Interchange", "Hole Exfill", hole, new(-155f,21f,18f)) == null
                && NavBridge.ExitHints("Interchange", "ex_interchange_pmc_saferoom", safe, new(10f,21f,8f)).Length == 7
                && NavBridge.ExitHints("Interchange", "ex_interchange_pmc_saferoom", hole, new(10f,21f,8f)) == null
                && NavBridge.ExitHints("Interchange", "ex_interchange_pmc_saferoom", safe, new(10f,26f,8f)) == null
                && NavBridge.ExitHints("Woods", "un-sec", inner, Vector3.zero).Length == 3
                && NavBridge.ExitHints("Woods", "un-sec", inner + Vector3.up, Vector3.zero) == null
                && Datas.ExfilData.ExitFloor("Woods", "un-sec", inner) == new Vector3(-541.8884f,10.3683f,-75.361f));
            var upper = new Vector3(115f, 33f, 270f);
            context.Check("nav.waitRange", "区内剩余 17.23 米时分布五个区外候选，超出路程上限拒绝",
                Mathf.Abs(Datas.TriggerData.ReviewDistance(17.23f, 0) - 20.23f) < 0.001f
                && Datas.TriggerData.ReviewDistance(17.23f, 4) == 24f && Datas.TriggerData.ReviewDistance(21.1f, 0) < 0f);
            var gateStart = new Vector3(70.34f, 0.23f, -70.09f);
            var transitStart = new Vector3(18.65f, 8.58f, 37.21f);
            context.Check("nav.officeApproach", "工厂远端和高层均可规划窗外接近，起翻仍需近侧同层",
                NavBridge.OfficeTarget("factory4_day", gateStart, new(21.26f, 1.135f, 64.985f))
                && NavBridge.OfficeTarget("factory4_day", transitStart, new(24.315f, 1.135f, 60.212f))
                && !NavBridge.NearWindow(gateStart) && !NavBridge.NearWindow(transitStart)
                && NavBridge.NearWindow(new(14.5f, 1.25f, 42.5f)));
            context.Check("nav.handleSide", "地下室门外站位与另一侧分离",
                Datas.DoorData.SameSide(new(66f, -2.61f, -28.47f), new(66.02f, -2.61f, -28.47f), new(66.82f, -1.61f, -28.47f))
                && !Datas.DoorData.SameSide(new(67.62f, -2.61f, -28.47f), new(66.02f, -2.61f, -28.47f), new(66.82f, -1.61f, -28.47f)));
            var stairs = new Vector3(218.225f, 17.992f, -38.507f);
            context.Check("nav.stairs", "楼梯匹配包含起点高度和地图",
                NavBridge.Road("Sandbox", upper, stairs, false)?.Length == 3
                && NavBridge.Road("Sandbox", upper - Vector3.up * 3f, stairs, false) == null
                && NavBridge.Road("Woods", upper, stairs, false) == null);
            var exit = new Vector3(-16.011f, 14.48f, 335.182f);
            context.Check("nav.wire", "中谷楼梯仅在危险绕行时提供两条候选",
                NavBridge.Road("Sandbox", Vector3.zero, exit, true)?.Length == 3
                && NavBridge.Road("Sandbox_high", Vector3.zero, exit, true, true)?.Length == 8
                && NavBridge.Road("Sandbox", Vector3.zero, exit, false) == null);
            var south = new Vector3(-282.1f, 6.02f, 422.2f);
            var road = NavBridge.Road("Lighthouse", new(111.74f, 0.23f, -161.5f), south, false);
            context.Check("nav.south", "灯塔南路按实际进度跳过已走节点，末段不折返",
                road?.Length == 4 && NavBridge.Road("Lighthouse", road[0], south, false)?.Length == 3
                && NavBridge.Road("Lighthouse", road[1], south, false)?.Length == 2
                && NavBridge.Road("Lighthouse", road[2], south, false)?.Length == 1
                && NavBridge.Road("Lighthouse", road[3], south, false) == null
                && NavBridge.Road("Lighthouse", Vector3.zero, south + Vector3.up, false) == null);
            context.Check("nav.retry", "同一护送目标重试间隔逐次延长至两秒",
                NavBridge.EscortRetryDelay(1) == 0.8f && NavBridge.EscortRetryDelay(2) == 1.2f
                && NavBridge.EscortRetryDelay(3) == 1.5f && NavBridge.EscortRetryDelay(4) == 2f);
            var west = new Vector3(-170.17f, 0.94f, -91.43f);
            var east = new Vector3(390f, 0f, 90f);
            context.Check("nav.customs", "海关两岸按起点选择道路，近点不回绕远岸",
                NavBridge.CustomsRoad(west, false).Length == 2 && NavBridge.CustomsRoad(west, true)?.Length == 4
                && NavBridge.CustomsRoad(east, false).Length == 4 && NavBridge.CustomsRoad(east, true)?.Length == 5
                && NavBridge.CustomsRoad(Vector3.zero, true) == null);
            var center = new Vector3(20.944f, -0.578f, 139.606f);
            context.Check("nav.bus", "巴士限定海关转海岸线的触发器与车内平台高度",
                Datas.TransitData.CustomsBus("bigmap", "tr_customs_shoreline", 42, "Shoreline", center)
                && !Datas.TransitData.CustomsBus("bigmap", "CUS_TRANSIT_42", 42, "Shoreline", center)
                && !Datas.TransitData.CustomsBus("bigmap", "tr_customs_shoreline", 42, "Woods", center)
                && !Datas.TransitData.CustomsBus("bigmap", "tr_customs_shoreline", 42, "Shoreline", center + Vector3.up)
                && Datas.TransitData.BusLevel(-0.33f) && !Datas.TransitData.BusLevel(-1.3f) && !Datas.TransitData.BusLevel(1.5f));
            var rows = new HashSet<(float, float)>();
            var landings = new HashSet<Vector3>();
            for (var i = 0; i < 58; i++) rows.Add(Datas.TransitData.BusDoor(i));
            for (var i = 0; i < 10; i++) landings.Add(Datas.TransitData.LandingProbe(i));
            context.Check("nav.busProbes", "车身两侧各 29 个探点，车内另有 10 个落脚候选",
                rows.Count == 58 && rows.Contains((1f, -5.6f)) && rows.Contains((-1f, 5.6f)) && landings.Count == 10);
            var prefix = NavBridge.TrimApproach([Vector3.zero, new(9f, 0f, 0f), new(9f, 0f, 20f)], 15f);
            context.Check("nav.prefix", "等候前缀沿折线裁剪，保留拐角",
                prefix.Length == 3 && prefix[1] == new Vector3(9f, 0f, 0f) && prefix[2] == new Vector3(9f, 0f, 6f));
            var rail = new Vector3(238.746f, -7.064f, -124.282f);
            context.Check("nav.rail", "储备站铁路同时核对地图、目标名、位置与铁丝网分区",
                NavBridge.ReserveTransit("RezervBase", "REZ_TRANSIT_20", rail) == 20
                && NavBridge.ReserveTransit("RezervBase", "REZ_TRANSIT_19", rail) == 0
                && NavBridge.ReserveTransit("Woods", "REZ_TRANSIT_20", rail) == 0
                && NavBridge.ReserveWire(new(42.87f, -5.75f, 85.83f)) == 1
                && NavBridge.ReserveWire(new(27.28f, -5.90f, -48.41f)) == 2
                && NavBridge.ReserveWire(new(-12.83f, -5.90f, -37.66f)) == 2
                && NavBridge.ReserveWire(new(74.12f, -5.90f, -60.97f)) == 3 && NavBridge.ReserveWire(Vector3.zero) == 0);
            context.Check("nav.railFallback", "铁路东侧备选与中央绕行独立，未知分区不套用",
                NavBridge.RailRoad(20, 3)[0] != NavBridge.RailRoad(20, 3, true)[0]
                && NavBridge.RailRoad(19, 2)?.Length == 6 && NavBridge.RailRoad(20, 0) == null);
            var power = NavBridge.PowerSwitch;
            var bunker = new Vector3(62.1f, -6.914f, -189.6f);
            context.Check("nav.powerRoom", "供电房区分门槛内外和楼层，去程与地堡返程分别规划",
                NavBridge.InPowerRoom(power) && NavBridge.InPowerRoom(new(-63.30f, -6.864f, 75.90f))
                && !NavBridge.InPowerRoom(new(-62.445f, -7.048f, 74.332f)) && !NavBridge.InPowerRoom(power + Vector3.up)
                && NavBridge.Road("RezervBase", bunker, power, true)?.Length == 6
                && NavBridge.Road("RezervBase", power, bunker, false)?.Length == 6
                && NavBridge.Road("RezervBase", Vector3.zero, bunker, false) == null);
            var gate = Datas.DoorData.GateOrigin;
            context.Check("nav.woodsGate", "森林地堡门按门号和把手定位，三个站位均在门扇外侧",
                Datas.DoorData.WoodsGate("Woods", "door_woods_combined_00025", gate + Vector3.up)
                && !Datas.DoorData.WoodsGate("Woods", "door_woods_combined_00025", gate + Vector3.up * 3f)
                && !Datas.DoorData.WoodsGate("Woods", "other", gate + Vector3.up)
                && (gate + Datas.DoorData.GateOffset(0)).z >= 66.45f && (gate + Datas.DoorData.GateOffset(1)).z >= 66.45f
                && (gate + Datas.DoorData.GateOffset(2)).z >= 66.45f);
            var hill = new Vector3(21.18f, -5.71f, 91.70f);
            var fence = new Vector3(53.25f, -5.90f, -58.41f);
            context.Check("nav.woodsRail", "转森林山侧与东侧围栏仅对对应目标启用",
                NavBridge.ReserveWire(hill, 19) == 1 && NavBridge.ReserveWire(hill, 20) == 0
                && NavBridge.ReserveWire(fence, 19) == 2 && NavBridge.ReserveWire(fence, 20) == 0
                && NavBridge.ReserveWire(new(54.06f, -5.90f, -55.59f), 19) == 2);
            context.Check("nav.woodsInterior", "区内两处铁丝网允许复查其他落脚点，异层和远端围栏不触发",
                NavBridge.WoodsLandingWire(new(214.77f, -5.93f, -200.46f)) && NavBridge.WoodsLandingWire(new(210.87f, -5.95f, -215.52f))
                && !NavBridge.WoodsLandingWire(new(210.87f, -4.95f, -215.52f)) && !NavBridge.WoodsLandingWire(fence));
            var north = NavBridge.NorthPowerRoad(false);
            var otherNorth = NavBridge.NorthPowerRoad(true);
            context.Check("nav.northPower", "北侧短路与备选均接入供电房前最后一弯",
                north.Length == 2 && otherNorth.Length == 3 && otherNorth[1] == north[0] && north[1] == otherNorth[2]);
            var low = new Vector3(-98.44f, -15.24f, 7.15f);
            var pinch = new Vector3(-98.90f, -15.26f, 7.30f);
            context.Check("nav.d2Turn", "D2 门扇窄角按方向和楼层识别，跳过起点",
                NavBridge.D2Corner(low, [low, pinch]) && !NavBridge.D2Corner(low, [pinch, low + Vector3.up])
                && !NavBridge.D2Corner(low + Vector3.up, [low, pinch]) && !NavBridge.D2Corner(low, NavBridge.D2Road(true, false))
                && !NavBridge.D2Corner(low, NavBridge.D2Road(true, true)));
            var reverse = NavBridge.D2Road(false, false);
            var central = NavBridge.RailRoad(19, 2);
            context.Check("nav.d2Rail", "D2 复用西侧铁路反向节点并接到楼梯",
                reverse.Length == 4 && reverse[0] == central[2] && reverse[2] == central[0]
                && NavBridge.D2Road(false, true)[1] == reverse[0] && reverse[3].y < -9f);
            context.Check("nav.d2Level", "拒绝 T161 高出 22.70 米的终点及同坐标地上落点",
                !NavBridge.Connected([low, new(-116.40f, 4.34f, 155f)], low, NavBridge.D2ButtonFloor)
                && !NavBridge.Arrived(NavBridge.D2ButtonFloor + Vector3.up * 22.70f, NavBridge.D2ButtonFloor, 0.6f)
                && NavBridge.Arrived(new(-117.38f, -14.49f, 22.36f), NavBridge.D2LeverFloor, 0.6f));
            context.Check("nav.d2Pair", "拉杆只联动储备站 D2 实际大门按钮，不操作下游继电器",
                Datas.SwitchData.D2Pair("RezervBase", "autoId_00000_D2_LEVER", "00453", "EXFIL_Bunker_D2")
                && !Datas.SwitchData.D2Pair("RezervBase", "autoId_00000_D2_LEVER", "00454", "EXFIL_Bunker_D2")
                && !Datas.SwitchData.D2Pair("RezervBase", "autoId_00632_EXFIL", "00453", "EXFIL_Bunker_D2")
                && !Datas.SwitchData.D2Pair("Woods", "autoId_00000_D2_LEVER", "00453", "EXFIL_Bunker_D2"));
            context.Check("nav.missingExit", "未注册、重名、入口不符、概率关闭与不符合资格分开记录",
                Datas.ExfilData.MissingExit(0, false, 0f) == "notRegistered" && Datas.ExfilData.MissingExit(2, true, 100f) == "ambiguous"
                && Datas.ExfilData.MissingExit(1, false, 0f) == "otherEntryPoint" && Datas.ExfilData.MissingExit(1, true, 0f) == "disabledChance"
                && Datas.ExfilData.MissingExit(1, true, 50f) == "notEligible");
            context.Check("nav.d2Split", "D2 分段限制起终误差、单段长度与累计预算",
                NavBridge.ForwardLeg(40f, 60f, 0.1f, 0.1f, 20f, 90f, 30f)
                && !NavBridge.ForwardLeg(40f, 60f, 0.1f, 0.11f, 20f, 90f, 30f)
                && !NavBridge.ForwardLeg(40f, 101f, 0f, 0f, 20f, 90f, 30f)
                && !NavBridge.ForwardLeg(40f, 60f, 0f, 0f, 160f, 90f, 30f));
            var panel = NavBridge.D2ButtonFloor;
            var adminFoot = new Vector3(-264.88f,-8.23f,-149.35f);
            context.Check("nav.adminReturn", "行政楼门槛仅向楼外接路，不跨层、不折返到地下室",
                NavBridge.BasementReturn("Shoreline", adminFoot, new(-280f,-5f,-160f))
                && !NavBridge.BasementReturn("Shoreline", adminFoot + Vector3.up * 3f, Vector3.zero)
                && !NavBridge.BasementReturn("Shoreline", adminFoot, new(-256.87f,-8.26f,-149.78f))
                && !NavBridge.BasementReturn("Woods", adminFoot, Vector3.zero));
            var railStart = new Vector3(61.52f,-6.96f,-177.18f);
            var supply = NavBridge.D2Rail(railStart);
            var ordered = supply.Length > 1;
            for (var r = 0; r < supply.Length; r++)
                ordered &= Vector3.Distance(railStart, supply[r][0]) < 130f && supply[r][^1].y < -9f
                    && (r == 0 || Vector3.Distance(railStart, supply[r-1][0]) <= Vector3.Distance(railStart, supply[r][0]));
            context.Check("nav.d2RailEntry", "铁路两侧按距离接入下行楼梯，排除错层和超远接入", ordered
                && NavBridge.D2Rail(new(118.96f,-5.22f,-143.74f)).Length > 0 && NavBridge.D2Rail(new(118.96f,-15f,-143.74f)).Length == 0
                && NavBridge.D2Rail(new(45.53f,-4.53f,-214.25f)).Length == 2 && NavBridge.D2Rail(new(45.53f,-14f,-214.25f)).Length == 0);
            context.Check("nav.d2Aisle", "出生楼与卡车拐角分别接东廊和楼梯", NavBridge.D2Local(new(-52f,-6.68f,8f)).Length == 7
                && NavBridge.D2Local(new(-52f,-12f,8f)) == null && NavBridge.D2Local(new(-28.53f,-6.94f,-20.43f))[0].z < -22f);
            context.Check("nav.panelFloor", "D2 邻近站位必须在同层与实际把手范围内",
                Datas.SwitchData.PanelFloor(panel + new Vector3(0.4f, 0f, 0f), panel + Vector3.up, panel)
                && !Datas.SwitchData.PanelFloor(panel, panel + Vector3.up, panel)
                && !Datas.SwitchData.PanelFloor(panel + Vector3.up, panel + Vector3.up, panel));
            var sides = new HashSet<(float, float)>();
            for (var i = 0; i < 40; i++) sides.Add(Datas.TransitData.BusPerimeter(i, 2f, 6f));
            context.Check("nav.shoulder", "按旋转盒四边采样，路肩外移量受身体半径限制",
                sides.Count == 40 && sides.Contains((1.75f, 0f)) && sides.Contains((0f, -5.75f))
                && Datas.TransitData.ShoulderOffset(3, 0.2f) == 0.35f && Datas.TransitData.ShoulderOffset(4, 0f) < 0f
                && Datas.TransitData.RoadSpan(1f, -0.04f) && !Datas.TransitData.RoadSpan(1f, 0.6f));
            context.Check("nav.busTread", "台阶限制相邻高差、漂移和累计爬升",
                NavGapDetector.BusTread(0.25f, 0.1f, 0.5f, 1f) && !NavGapDetector.BusTread(0.31f, 0f, 0.5f, 1f)
                && !NavGapDetector.BusTread(0.1f, 0.41f, 0.5f, 1f) && !NavGapDetector.BusTread(0.1f, 0f, 1.2f, 1f));
            context.Check("nav.streetMine", "定向雷按哑雷、清除和爆炸状态排除",
                Mgrs.TrapAvoidanceMgr.ArmedMine(false, false, false) && !Mgrs.TrapAvoidanceMgr.ArmedMine(true, false, false)
                && !Mgrs.TrapAvoidanceMgr.ArmedMine(false, true, false) && !Mgrs.TrapAvoidanceMgr.ArmedMine(false, false, true));
            context.Check("nav.turnBrake", "危险急弯三米内复核切角",
                Mgrs.TrapAvoidanceMgr.SharpTurn(3f, 0.74f) && !Mgrs.TrapAvoidanceMgr.SharpTurn(3.1f, 0f)
                && !Mgrs.TrapAvoidanceMgr.SharpTurn(1f, 0.75f));
            context.Check("nav.sameFace", "附加边缘只能向同侧退出，不能越过实物",
                Datas.ObstacleData.Area.Outward(0.73f, 1f, 0.5f, 0.8f) && Datas.ObstacleData.Area.Outward(-0.73f, -1f, 0.5f, 0.8f)
                && !Datas.ObstacleData.Area.Outward(0.5f, 1f, 0.5f, 0.8f) && !Datas.ObstacleData.Area.Outward(0.73f, -1f, 0.5f, 0.8f));
            context.Check("nav.stationWire", "车站围栏与转移区末段分别处理",
                NavBridge.StationWire(new(181.40f, -5.93f, -63.74f)) && NavBridge.StationWire(new(125.51f, -5.93f, -57.79f))
                && !NavBridge.StationWire(new(214.77f, -5.93f, -200.46f)));
            var roadblock = new Vector3(-536.124f, -1.276f, 286.770f);
            context.Check("nav.woodsLow", "森林联合国路障接近点按已走进度裁剪",
                NavBridge.Road("Woods", new(472f, -20f, 299f), roadblock, false)?.Length == 6
                && NavBridge.Road("Woods", new(-111f, -8f, 187f), roadblock, false)?.Length == 3
                && NavBridge.Road("Woods", new(-408f, -1f, 306f), roadblock, false) == null);
            context.Check("nav.outerGate", "森林门刹停只容许门外小幅偏移",
                Datas.DoorData.GateOverrun(new(447.40f, -14.05f, 66.83f), new(447.77f, -14.20f, 66.73f))
                && !Datas.DoorData.GateOverrun(new(448f, -14.05f, 66.83f), new(447.77f, -14.20f, 66.73f)));
            context.Check("nav.coop", "合作撤离限定地图与出口名，区分免费 E7 和车辆",
                Datas.ExfilData.CooperationExit("bigmap", "ex_customs_coop_boiler") && Datas.ExfilData.CooperationExit("Woods", "Factory Gate")
                && !Datas.ExfilData.CooperationExit("bigmap", "Custom_scav_pmc")
                && !Datas.ExfilData.CooperationExit("Woods", "Custom_scav_pmc")
                && Datas.ExfilData.ExitFloor("TarkovStreets", "E7", new(213.12f, 0.09f, -104.96f)).HasValue
                && !Datas.ExfilData.ExitFloor("TarkovStreets", "E7_car", new(213.12f, 0.09f, -104.96f)).HasValue);
            Vector3[] remainingRoad = [Vector3.zero, new(10f, 0f, 0f), new(20f, 0f, 0f), new(80f, 0f, 0f)];
            context.Check("nav.roadRejoin", "只接回同层未走拐点，剩余路段最多增加八米",
                NavBridge.NextRoadCorner(remainingRoad, new(15f, 0f, 0f)) == 2
                && NavBridge.NextRoadCorner(remainingRoad, new(15f, 2f, 0f)) == -1
                && NavBridge.RejoinBudget(60f, 68f, 0.1f) && !NavBridge.RejoinBudget(60f, 68.1f, 0f)
                && !NavBridge.RejoinBudget(29f, 20f, 0f) && !NavBridge.RejoinBudget(60f, 40f, 0.11f));
            context.Check("nav.otherExit", "绕开沿途出口需同时满足起终误差和长度预算",
                NavBridge.BypassBudget(100f, 40f, 0.1f, 0.4f) && !NavBridge.BypassBudget(101f, 40f, 0f, 0f)
                && !NavBridge.BypassBudget(40f, 40f, 0.2f, 0f) && !NavBridge.BypassBudget(40f, 40f, 0f, 0.5f));
            var yard = new Vector3(24.33f, 1.19f, 60.26f);
            context.Check("nav.officeReturn", "白天工厂离开办公室院落可复用窗口，院内目标不出窗",
                NavBridge.LeaveOffice("factory4_day", yard, new(58.43f, 0.27f, 63.3f))
                && !NavBridge.LeaveOffice("factory4_day", yard, new(23.764f, 1.362f, 68.938f))
                && !NavBridge.LeaveOffice("factory4_day", yard, new(21.26f, 1.135f, 64.985f))
                && !NavBridge.LeaveOffice("factory4_night", yard, Vector3.zero));
            var bend = new Vector3(124.91f, 24.391f, 163.513f);
            var approach = new Vector3(113.53f, 23.19f, 179.56f);
            context.Check("nav.streetBend", "两种零号地带仅对同层同向窄角尝试绕行",
                NavBridge.StreetTurn("Sandbox_high", "Scav_coop_exit", approach, [approach, bend])
                && NavBridge.StreetTurn("Sandbox", "SAN_TRANSIT_1", approach, [approach, bend])
                && !NavBridge.StreetTurn("Sandbox", "SAN_TRANSIT_1", approach, [bend, approach])
                && !NavBridge.StreetTurn("Sandbox_high", "Scav_coop_exit", approach + Vector3.up * 5f, [approach, bend])
                && !NavBridge.StreetTurn("Sandbox", "Scav_coop_exit", approach, NavBridge.StreetRoad()));
            context.Check("nav.basement", "行政楼地下室西侧进入，靠近后不回走远端节点",
                NavBridge.BasementRoad(new(-778.68f, -49.47f, 258.38f))?.Length == 5
                && NavBridge.BasementRoad(new(-622.62f, -29.88f, -172.66f))?.Length == 3
                && NavBridge.BasementRoad(new(-350f, -5f, -72f))?.Length == 1
                && NavBridge.BasementRoad(new(-300f, -5f, -72f)) == null);
            context.Check("nav.ramps", "商场两条候选汇入东坡，海岸线路肩和山脊各自复核",
                NavBridge.MallRoad(true)[^1] == NavBridge.MallRoad(false)[^1] && NavBridge.MallRoad(true)[^1].y < 22f
                && NavBridge.ShoreRoad(true)[0] != NavBridge.ShoreRoad(false)[0]);
            context.Check("nav.trainOuter", "列车外圈允许站台等待，车内及其他出口拒绝",
                Datas.ExfilData.PlatformClear(true, true, false, false) && Datas.ExfilData.PlatformClear(false, false, false, false)
                && !Datas.ExfilData.PlatformClear(true, false, false, false) && !Datas.ExfilData.PlatformClear(true, true, false, true)
                && !Datas.ExfilData.PlatformClear(true, true, true, false));
            var ridgeCenter = new Vector3(-338.347f, 17.54f, -165.531f);
            var ridgeStart = new Vector3(-90f, 34f, 430f);
            context.Check("nav.lighthouseRidge", "灯塔往海岸线仅从南坡高处尝试下坡",
                NavBridge.LighthouseRidge("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21", ridgeCenter, ridgeStart)
                && !NavBridge.LighthouseRidge("Lighthouse", 21, "Woods", "LIG_TRANSIT_21", ridgeCenter, ridgeStart)
                && !NavBridge.LighthouseRidge("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21", ridgeCenter, ridgeStart - Vector3.up * 20f)
                && NavBridge.RidgeRoad().Length == 7);
            context.Check("nav.trainSlope", "进站雪沟和墙角分别匹配，低处不触发",
                NavBridge.TrainSlope(new(-258.9f, 17.197f, -680.4f)) && NavBridge.TrainSlope(new(-252.9f, 20.147f, -685.5f))
                && !NavBridge.TrainSlope(new(-252.9f, 10.147f, -685.5f)) && NavBridge.YardTurn(new(36.90f, 4.897f, -588.1f)));
            context.Check("nav.trainFence", "储备站三处铁丝网与铁路汇合点",
                NavBridge.PlatformWire(new(54.06f, -5.9f, -55.59f)) && NavBridge.PlatformWire(new(74.12f, -5.9f, -60.97f))
                && NavBridge.PlatformWire(new(-12.83f, -5.9f, -37.66f)) && !NavBridge.PlatformWire(new(27.28f, -5.9f, -48.41f))
                && NavBridge.PlatformRoad(true, 0)[^1] == NavBridge.PlatformRoad(false, 2)[^1]);
            context.Check("nav.streetRailing", "街区护栏两角与相邻开口区分",
                NavBridge.StreetRailing(new(-143.718f, 2.087f, 190.944f)) && NavBridge.StreetRailing(new(-143.922f, 2.138f, 191.556f))
                && !NavBridge.StreetRailing(new(-142.596f, 2.138f, 191.556f)));
            context.Check("nav.trainMeasured", "T398 灯塔与 T400 储备站实测跨度朝向车内，反方向不可用",
                Datas.ExfilData.TrainSpan(new(8.8f,11.9970016f,-890.306f), new(7.220017f,12.15818f,-890.306f), Vector3.right)
                && Datas.ExfilData.TrainSpan(new(122.254829f,-5.124293f,-138.175751f), new(121.721741f,-5.04217529f,-140.183716f), Vector3.forward)
                && !Datas.ExfilData.TrainSpan(new(122.254829f,-5.124293f,-138.175751f), new(121.721741f,-5.04217529f,-140.183716f), Vector3.back));
            context.Check("nav.trainBanks", "窄缝两侧都要有支撑，拒绝悬空和超宽缺口",
                NavGapDetector.TrainBanks(0.2f, 0.2f) && !NavGapDetector.TrainBanks(0.16f, 0.25f)
                && !NavGapDetector.TrainBanks(0.16f, float.PositiveInfinity) && !NavGapDetector.TrainBanks(-0.1f, 0.2f));
            context.Check("nav.trainJump", "门槛短跳限制水平距离和高差", NavGapDetector.TrainJumpSpan(0.55f, -0.28f)
                && NavGapDetector.TrainJumpSpan(2.25f, 0.28f) && !NavGapDetector.TrainJumpSpan(2.26f, 0f) && !NavGapDetector.TrainJumpSpan(1f, 0.29f));
            context.Check("nav.trainDoors", "两侧偏移和末排车门都纳入采样",
                Datas.ExfilData.TrainProbe(253, 10f, 2f).Along > Datas.ExfilData.TrainProbe(473, 10f, 2f).Along
                && Datas.ExfilData.TrainProbe(693, 10f, 2f).Across == -Datas.ExfilData.TrainProbe(1138, 10f, 2f).Across
                && Datas.ExfilData.TrainProbe(1582, 10f, 2f).Along < 10f && Datas.ExfilData.TrainBudget(1582, 5, 44));
            context.Check("nav.openLeaf", "开启门扇绕行限制额外路程与终点偏移", NavBridge.LeafBudget(16f,10f,0.1f)
                && !NavBridge.LeafBudget(16.1f,10f,0f) && !NavBridge.LeafBudget(11f,10f,0.11f));
            context.Check("nav.walk", "台阶、坡度和急弯分别限速，平直道路不触发",
                NavGapDetector.UnevenFloor(0.14f, 0.1f, 0f) && NavGapDetector.UnevenFloor(0.1f,0.2f,0.3f)
                && !NavGapDetector.UnevenFloor(0.01f,0f,-0.02f) && McsBotBaseLogic.SlowLeg(2f,0f,0.5f,0.69f)
                && McsBotBaseLogic.SlowLeg(3f,-0.6f,0f,1f) && !McsBotBaseLogic.SlowLeg(3f,0f,1f,1f));
            var bodyWire = Datas.ObstacleData.Area.WorldBody(Vector3.up, new(1f,0.1f,1f), true);
            var bodyMine = Datas.ObstacleData.Area.WorldBody(Vector3.up, new(1f,0.1f,1f), false);
            var padding = Datas.ObstacleData.Area.MinePadding(new(-0.2f, -2f, 40f));
            context.Check("nav.mineMetres", "缩小和负缩放不吞掉雷区余量，大盒保留原余量", padding == new Vector3(1.25f,0.1f,2f)
                && Datas.ObstacleData.Area.MinePadding(new(-10f,0.1f,0.1f)) == new Vector3(3f,0.05f,1.25f));
            var field = new Datas.ObstacleData.Area(Matrix4x4.identity, Vector3.zero, Vector3.one * 2f, false, mine: true, margin: padding);
            var opposite = new Datas.ObstacleData.Area(Matrix4x4.identity, Vector3.right * 3f, Vector3.one * 2f, false, mine: true, margin: padding);
            var edge = Vector3.right * 1.5f;
            context.Check("nav.mineBack", "余量内允许分段同侧后退，实体内、切线、反穿和超长拒绝",
                field.MovingOut(edge, Vector3.right * 2f) && field.MovingOut(Vector3.right * 2f, Vector3.right * 3f)
                && !field.MovingOut(Vector3.right, edge) && !field.MovingOut(edge, edge + Vector3.forward)
                && !field.MovingOut(edge, -edge) && !field.MovingOut(edge, edge + Vector3.right * 3.1f));
            context.Check("nav.mineOverlap", "重叠余量中不能靠近任一雷区", Mgrs.TrapAvoidanceMgr.RetreatGain([field], edge, edge + Vector3.right) > 0f
                && Mgrs.TrapAvoidanceMgr.RetreatGain([field, opposite], edge, edge + Vector3.right) == 0f);
            context.Check("nav.bodyHazard", "非盒体铁丝网和定向雷按身体宽度拦截，异层不受影响",
                bodyWire.Intersect(Vector3.left, Vector3.right, out _, out _) && !bodyWire.Intersect(Vector3.up * 3f, Vector3.up * 4f, out _, out _)
                && bodyWire.MovingOut(Vector3.right * 0.7f, Vector3.right) && !bodyMine.MovingOut(Vector3.right * 0.7f, Vector3.right)
                && bodyMine.Intersect(Vector3.right * 0.9f, Vector3.right, out _, out _));
            var summit = new Vector3(-40f,17f,180f);
            context.Check("nav.reserveFloors", "同一围栏按山坡、西侧楼梯和地面起点接续",
                NavBridge.ReserveApproach(19, summit, hill)?.Length == 20 && NavBridge.ReserveApproach(19, summit - Vector3.up * 12f, hill) == null
                && NavBridge.ReserveApproach(19, new(-89f,-6f,80f), new(74.12f,-5.90f,-60.97f))?.Length == 19
                && NavBridge.ReserveApproach(19, new(-50f,-7f,10f), new(-12.83f,-5.90f,-37.66f))?.Length == 14);
            context.Check("nav.reserveCustoms", "铁路反向接海关需绑定受阻位置和出发地图",
                NavBridge.ReserveTransit("RezervBase", "REZ_TRANSIT_18", new(-195.851f,-5.325f,-115.657f)) == 18
                && NavBridge.ReserveApproach(18, summit, new(-6.23f,-6.02f,-204.94f))?.Length == 5 && NavBridge.ReserveApproach(18, summit, hill) == null);
            context.Check("nav.reserveTail", "转灯塔和转森林的终段危险不可混用",
                NavBridge.LandingWire(19, new(209.37f,-6.19f,-221.04f)) && !NavBridge.LandingWire(20, new(209.37f,-6.19f,-221.04f))
                && NavBridge.LandingWire(20, new(234.86f,-5.93f,-124.53f)) && !NavBridge.LandingWire(19, new(234.86f,-5.93f,-124.53f)));
            context.Check("nav.reserveSouth", "南路在铁路分流，各自接回目标侧", NavBridge.ReserveApproach(19, new(-110f,-7f,-30f), new(-42f,-5.98f,-52.82f))?[^1].z < -190f
                && NavBridge.ReserveApproach(20, new(-110f,-7f,-30f), new(-42f,-5.98f,-52.82f))?[^1].z > -140f);
            context.Check("nav.coastal", "灯塔沿海公路按进度跳过已走路段", NavBridge.CoastalRoad(new(0f,0f,-720f)).Length == 7
                && NavBridge.CoastalRoad(new(0f,0f,-300f)).Length == 5 && NavBridge.CoastalRoad(new(-90f,0f,420f)) == null
                && NavBridge.WestRidge(new(-260.7f,28.047f,-575f)) && !NavBridge.WestRidge(new(-260.7f,18f,-575f)));
            var streetGoal = new Vector3(229.601f,16.056f,65.363f);
            context.Check("nav.outerStreet", "21+ 零号街区转移外弯限定目标和楼层", NavBridge.StreetOuter("Sandbox_high", "SAN_TRANSIT_1", new(110f,23f,190f), streetGoal)
                && !NavBridge.StreetOuter("Sandbox", "SAN_TRANSIT_1", new(110f,23f,190f), streetGoal)
                && !NavBridge.StreetOuter("Sandbox_high", "SAN_TRANSIT_1", new(110f,33f,190f), streetGoal) && NavBridge.OuterTurn(new(110.43f,23.18f,184.79f)));
            context.Check("nav.bench", "街区长椅与相邻通道分离", NavBridge.StreetBench(new(-28.56f,1.832f,174.22f))
                && NavBridge.StreetBench(new(-28.56f,1.424f,179.52f)) && !NavBridge.StreetBench(new(-26.50f,1.38f,188.76f)));
            context.Check("nav.trackHint", "实走片段限制起点楼层、接近距离、长度和收益", NavBridge.ForwardHint(1.2f,9f,45f,2f)
                && !NavBridge.ForwardHint(1.3f,9f,45f,2f) && !NavBridge.ForwardHint(1f,9.1f,45f,2f)
                && !NavBridge.ForwardHint(1f,9f,45.1f,2f) && !NavBridge.ForwardHint(1f,9f,45f,1.9f));
            context.Check("nav.trackMiss", "失败点按时间、起点移动和候选距离过期", NavBridge.RecentMiss(299f,1.99f,1.24f)
                && !NavBridge.RecentMiss(300f,1f,1f) && !NavBridge.RecentMiss(1f,2f,1f) && !NavBridge.RecentMiss(1f,1f,1.25f));
            var nearProbe = Datas.ExfilData.TrainProbe(33, 10f, 2f);
            var farProbe = Datas.ExfilData.TrainProbe(143, 10f, 2f);
            context.Check("nav.trainSides", "车厢沿长轴交错探测两侧", nearProbe.Across > 0f && nearProbe.Across == -farProbe.Across
                && nearProbe.Along == farProbe.Along && Datas.ExfilData.TrainProbe(34, 10f, 2f).Along > nearProbe.Along);
            context.Check("nav.trainBudget", "各轮每侧六条路径，整次最多四十五条",
                Datas.ExfilData.TrainBudget(32, 6, 32) && !Datas.ExfilData.TrainBudget(142, 6, 39)
                && Datas.ExfilData.TrainBudget(252, 5, 44) && !Datas.ExfilData.TrainBudget(1583, 0, 0)
                && !Datas.ExfilData.TrainBudget(143, 0, 45));
            context.Check("nav.trainWindow", "候车受启程时刻、上客时间和战局剩余时间约束",
                Datas.ExfilData.WaitSeconds(425f, 1900f, 1352f, 300) > 1000f && Datas.ExfilData.WaitSeconds(425f, 600f, 1352f, 300) == 0f
                && Datas.ExfilData.WaitSeconds(1562f, 800f, 1352f, 300) == 0f);
            context.Check("nav.trainRetry", "到站跨帧后仅在零落点时复查两次",
                !Datas.ExfilData.TrainProbeDue(0, 1, 1f) && Datas.ExfilData.TrainProbeDue(0, 2, 0.5f)
                && Datas.ExfilData.TrainProbeDue(1, 4, 2f) && Datas.ExfilData.TrainProbeDue(2, 5, 5f)
                && !Datas.ExfilData.TrainProbeDue(3, 100, 30f) && Datas.ExfilData.RetryTrain(0, true)
                && !Datas.ExfilData.RetryTrain(0, false) && !Datas.ExfilData.RetryTrain(1, true));
            context.Check("nav.trainSpan", "仅朝向车厢且高差和距离合格的边缘可用",
                Datas.ExfilData.TrainSpan(Vector3.right, Vector3.zero, Vector3.right)
                && !Datas.ExfilData.TrainSpan(Vector3.right, Vector3.zero, Vector3.left)
                && NavGapDetector.TrainStep(0.2f, 1.3f) && !NavGapDetector.TrainStep(2.4f, 0.3f));
            context.Check("nav.trainClimb", "攀爬检查方向、原生限高和最低台阶",
                NavGapDetector.TrainClimb(1f, 0.6f, 1f, 0.8f) && !NavGapDetector.TrainClimb(1f, 0.5f, 1f, 1f)
                && !NavGapDetector.TrainClimb(1f, 1.1f, 1f, 1f) && !NavGapDetector.TrainClimb(1f, 0.8f, 1f, 0.79f));
            var cliff = new Vector3(-172.35f, 41.89f, -6.39f);
            context.Check("nav.passSite", "途经例外绑定地图、转移方向、出口和触发器坐标",
                Datas.TransitData.PassSite("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21", "Alpinist_light", cliff)
                && !Datas.TransitData.PassSite("Lighthouse", 21, "Woods", "LIG_TRANSIT_21", "Alpinist_light", cliff)
                && !Datas.TransitData.PassSite("Lighthouse", 21, "Shoreline", "LIG_TRANSIT_21", "Alpinist_light", cliff + Vector3.up)
                && Datas.TransitData.PassSite("Interchange", 7, "TarkovStreets", "tr_interchange_streets", "ex_interchange_coop_basement", new(-97.48f,18.12f,-73.09f))
                && !Datas.TransitData.PassSite("Interchange", 7, "TarkovStreets", "tr_interchange_streets", "ex_interchange_coop_basement", new(278.69f,21.95f,-30.97f)));
            var wire = Datas.ObstacleData.Area.FromWire(Vector3.left, Vector3.right);
            context.Check("nav.wireBox", "绊雷阻挡同层穿越，其他楼层保持通行",
                !wire.Wire && wire.Intersect(Vector3.back, Vector3.forward, out _, out _)
                && !wire.Intersect(Vector3.back + Vector3.up * 3f, Vector3.forward + Vector3.up * 3f, out _, out _));
            context.Check("nav.queue", "相向通道互斥，异层独立",
                NavGapExecutor.SamePassage(Vector3.left, Vector3.right, Vector3.right, Vector3.left)
                && !NavGapExecutor.SamePassage(Vector3.left, Vector3.right, Vector3.left + Vector3.up * 3f, Vector3.right + Vector3.up * 3f));
            context.Check("nav.descent", "尚在桶上时不能结束下降", NavGapExecutor.DescentStep(4, -8f, 0f) == 4
                && NavGapExecutor.DescentStep(4, -9.29f, 0f) == 5);
            var toxic = Datas.ObstacleData.Area.WorldBody(Vector3.up, new(2f, 0.2f, 4f), true, true);
            var rim = toxic.Outer(0f, 0.75f);
            context.Check("nav.toxicRim", "毒网外围保留转向余量，横穿网心仍拦截",
                rim.Count == 4 && Mathf.Abs(rim[1].x - toxic.Extent.x - 0.75f) < 0.001f
                && !toxic.Intersect(rim[0], rim[1], out _, out _) && toxic.Intersect(rim[0], rim[2], out _, out _));
            context.Check("nav.toxicBrake", "毒网同层距外沿四米内制动，普通铁丝网与异层分开",
                toxic.NearToxic(Vector3.right * 5.29f) && !toxic.NearToxic(Vector3.right * 5.31f)
                && !toxic.NearToxic(Vector3.up * 4f) && !bodyWire.NearToxic(Vector3.zero));
            context.Check("nav.shortBend", "探地跨短拐角，零长段不除零",
                NavGapDetector.ProbeFraction(0.45f, 0.2f) < 0f && NavGapDetector.ProbeFraction(0.25f, 0.5f) == 0.5f
                && NavGapDetector.ProbeFraction(0f, 0f) < 0f);
            context.Check("nav.sprint", "直路长度与朝向都满足才恢复冲刺", McsBotBaseLogic.ResumeSprint(3.5f, 0.9f)
                && !McsBotBaseLogic.ResumeSprint(3.49f, 1f) && !McsBotBaseLogic.ResumeSprint(8f, 0.89f));
            context.Check("nav.bump", "颠簸延迟恢复，连续加长且不缩短已有步行", McsBotBaseLogic.BumpUntil(2f, float.NegativeInfinity, 0f) == 3.5f
                && McsBotBaseLogic.BumpUntil(4f, 2f, 3.5f) == 6.1f && McsBotBaseLogic.BumpUntil(7f, 4f, 10f) == 10f);
            var ahead = Vector3.forward;
            context.Check("nav.shortLegs", "同向短段可累计，急弯、陡坡和反向朝向拒绝",
                McsBotBaseLogic.StraightAhead(Vector3.zero, [ahead, ahead * 2f, ahead * 4f], 0, ahead)
                && !McsBotBaseLogic.StraightAhead(Vector3.zero, [ahead, ahead + Vector3.right * 4f], 0, ahead)
                && !McsBotBaseLogic.StraightAhead(Vector3.zero, [ahead, ahead * 4f + Vector3.up], 0, ahead)
                && !McsBotBaseLogic.StraightAhead(Vector3.zero, [ahead, ahead * 4f], 0, -ahead));
            var heard = new Misc.McsAILeadPlayer.HeardSources();
            context.Check("nav.sound", "同源三秒合并，近处高危声源抢占，低优先级不能挤掉近处威胁",
                heard.Accept("a", 0f, 20f, true) && !heard.Accept("a", 0.1f, 18f, true) && heard.Accept("b", 0.2f, 4f, false)
                && !heard.Accept("c", 0.7f, 8f, false) && !heard.Accept("a", 2f, 20f, true) && heard.Accept("a", 3f, 20f, true)
                && heard.Accept("a", 3.1f, 4f, true) && heard.Accept("a", 3.2f, 4f, false));
            context.Check("nav.doorArc", "向内外旋转分别退让，排除滑门与异常门宽",
                Datas.DoorData.SwingSample(-110f) == -90f && Datas.DoorData.SwingSample(30f) == 0f
                && Datas.DoorData.Retreat(1.2f, 0.35f, 1f) > 1.2f && Datas.DoorData.Retreat(1.2f, 0.35f, -1f) == 0.85f
                && Datas.DoorData.Retreat(2f, 0.5f, 1f) == 0f);
            context.Check("nav.doorSlide", "后退受阻只在门扇远离且已有退让时侧移",
                Datas.DoorData.CanSlide(false, 0.418f, 0f, 0.2f) && !Datas.DoorData.CanSlide(true, 0.418f, 0f, 0.2f)
                && !Datas.DoorData.CanSlide(false, 0.2f, 0f, 0.2f) && !Datas.DoorData.CanSlide(false, 1f, 0.58f, 1f));
            context.Check("nav.handleLeg", "远门把接近需持续缩短距离，限制段数和长度",
                Datas.DoorData.HandleLeg(0, 210f, 120f, float.PositiveInfinity, 160f)
                && !Datas.DoorData.HandleLeg(1, 140f, 119f, 120f, 80f) && !Datas.DoorData.HandleLeg(12, 60f, 20f, 60f, 45f)
                && !Datas.DoorData.HandleLeg(1, 90f, 45f, 90f, 181f));
            context.Check("nav.gradeRun", "坡肩只在持续上坡方向探测，排除下坡、短坡与回折",
                NavGapDetector.RisingBends(Vector3.zero, [Vector3.zero, new(2f, 1f, 0f), new(5f, 2.5f, 0f)])
                && !NavGapDetector.RisingBends(Vector3.zero, [Vector3.zero, new(8f, -4f, 0f)])
                && !NavGapDetector.RisingRun(3f, 2f, 1.5f) && !NavGapDetector.RisingRun(10f, 4f, 3f));
            context.Check("nav.gradeGuard", "坡道绕行限定额外路程、前进收益及原路目标",
                NavBridge.GradeBudget(30f, 70f, 0.1f, 2f, 4f) && !NavBridge.GradeBudget(30f, 71f, 0f, 2f, 4f)
                && !NavBridge.GradeBudget(40f, 45f, 0f, 1f, 4f) && !NavBridge.GradeBudget(float.PositiveInfinity, 45f, 0f, 3f, 6f)
                && NavBridge.OnRoute(prefix, new(9f, 0f, 4f)) && !NavBridge.OnRoute(prefix, new(9f, 2f, 4f)));
            context.Check("nav.labGates", "机库与储备站同名开关分图，停车场与排水各自绑定出口",
                Datas.SwitchData.LabExit("laboratory", NavBridge.PowerSwitchId) == "lab_Hangar_Gate"
                && Datas.SwitchData.LabExit("RezervBase", NavBridge.PowerSwitchId) == null
                && Datas.SwitchData.LabExit("laboratory", "autoId_00014_EXFIL") == "lab_Parking_Gate"
                && Datas.SwitchData.LabExit("laboratory", "00415") == "lab_Under_Storage_Collector");
            context.Check("nav.labRelays", "继电器不可直接委托，轿厢按钮独立于供电呼梯",
                Datas.SwitchData.LabRelay("laboratory", "00414") && Datas.SwitchData.LabRelay("laboratory", "00411")
                && !Datas.SwitchData.LabRelay("laboratory", "00415") && Datas.SwitchData.LabExit("laboratory", "00414") == null
                && Datas.SwitchData.FloorButton("00412") && !Datas.SwitchData.FloorButton("00410")
                && Datas.SwitchData.LabExit("laboratory", "00412") == null);
            context.Check("nav.labChain", "三座电梯逐级核对供电、呼梯、继电器与楼层按钮",
                Datas.SwitchData.LiftChain("lab_Elevator_Med", "00409", "00410", "00411", "00412")
                && Datas.SwitchData.LiftChain("lab_Elevator_Main", "00404", "00405", "00406", "00408")
                && Datas.SwitchData.LiftChain("lab_Elevator_Cargo", "autoId_00007_EXFIL", "00402", "00401", "00403")
                && !Datas.SwitchData.LiftChain("lab_Elevator_Main", "00404", "00410", "00406", "00408"));
            bool Sill(string id, Vector3 box, float length) => Datas.ExfilData.CabinSill(id, box, out var a, out var b)
                && NavGapDetector.BridgeSpan(a, b) && NavGapDetector.BridgeSpan(b, a) && Mathf.Abs(Vector3.Distance(a, b) - length) < 0.003f
                && !Datas.ExfilData.CabinSill(id, box + Vector3.up, out _, out _);
            context.Check("nav.labSill", "三座电梯门槛实测跨度与主盒楼层匹配",
                Sill("lab_Elevator_Cargo", new(-111.787f, 5.376f, -408.548f), 1.11587656f)
                && Sill("lab_Elevator_Med", new(-112.300f, -3.11f, -344.036f), 1.91958153f)
                && Sill("lab_Elevator_Main", new(-282.692f, -2.809f, -334.730f), 2.243961f));
            var sewer = new Vector3(-26.91341f, -4.70817757f, -40.63294f);
            context.Check("nav.sewerReturn", "工厂水道仅从下层向外接回坡口",
                NavBridge.SewerReturn("factory4_day", sewer, gateStart) && !NavBridge.SewerReturn("factory4_day", sewer, sewer)
                && !NavBridge.SewerReturn("factory4_day", sewer + Vector3.up * 3f, gateStart) && !NavBridge.SewerReturn("laboratory", sewer, gateStart));
            context.Check("nav.surveySite", "实验室和迷宫转移核对出发地图、名称、编号和方向",
                Datas.TransitData.SurveyPoint("factory4_day", "FAC_TRANSIT_14", 14, "laboratory")
                && Datas.TransitData.SurveyPoint("TarkovStreets", "STR_TRANSIT_5", 5, "laboratory")
                && Datas.TransitData.SurveyPoint("laboratory", "LAB_TRANSIT_8", 8, "TarkovStreets")
                && Datas.TransitData.SurveyPoint("Shoreline", "SHO_TRANSIT_43", 43, "Labyrinth")
                && !Datas.TransitData.SurveyPoint("Shoreline", "SHO_TRANSIT_43", 14, "Labyrinth")
                && !Datas.TransitData.SurveyPoint("laboratory", "LAB_TRANSIT_8", 8, "laboratory")
                && !Datas.TransitData.SurveyPoint("Labyrinth", "WOO_TRANSIT_1", 1, "Woods"));
            context.Check("nav.track", "排除突跳及断续移动", !PlayerVaultHintRecorder.Continuous(0.1f, 5f)
                && !PlayerVaultHintRecorder.Continuous(0.8f, 0.3f) && PlayerVaultHintRecorder.Continuous(0.1f, 0.4f));
            yield break;
        }
    }

    internal sealed class McsBenchmarkSpawnPassageTest : McsBenchmarkTestBase
    {
        public override string Id => "Nav.SpawnPassage";
        public override string Title => "双人出生脱困与续行";
        public override string Description => "昼夜工厂测地下罐和办公室，街区测卧室；布置两名护航，逐人检查实际落地、原目标续行和传送。";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var bots = context.BotPlayers;
            if (bots.Count < 2)
            {
                context.Check("nav.pair", "至少两名可用护航", false);
                yield break;
            }
            if (McsBenchmarkRaidDriver.BenchmarkLocationId == "TarkovStreets")
                yield return Run(context, ENavPassage.Bedroom, new(274.053f, 4.782f, 518.326f), new(272.043f, 4.773f, 516.173f), new(278.8f, 3.681f, 508.704f));
            else
            {
                yield return Run(context, ENavPassage.Cistern, new(-6.689f, -2.598f, 17.303f), new(-4.302f, -2.598f, 14.318f), new(2.2f, -2.66f, 15.5f));
                yield return Run(context, ENavPassage.Office, new(10.23f, 1.14f, 58.76f), new(13.76f, 1.1f, 54.64f), new(14.5f, 1.25f, 40.5f));
            }
        }

        private static IEnumerator Run(McsBenchmarkContext context, ENavPassage passage, Vector3 a, Vector3 b, Vector3 goal)
        {
            var bots = context.BotPlayers;
            if (bots.Count < 2 || !NavMesh.SamplePosition(goal, out var target, 0.6f, -1)
                || !context.Teleport(bots[0], a) || !context.Teleport(bots[1], b))
            {
                context.Check($"nav.{passage}.setup", "同层起点及目标可用", false);
                yield break;
            }
            context.CommandHoldPosition(bots[0]);
            context.CommandHoldPosition(bots[1]);
            yield return context.Wait(0.4f);
            for (var i = 0; i < 2; i++)
            {
                if (NavGapDetector.SpawnAt(bots[i].Location, bots[i].Position) != passage)
                {
                    context.Check($"nav.{passage}.spawn{i}", "实际位置仍在出生点范围", false);
                    yield break;
                }
            }
            var since = Time.time;
            var arrived = new bool[2];
            var goals = new[] { target.position, target.position + Vector3.forward * 1.2f };
            if (!NavMesh.SamplePosition(goals[1], out var second, 0.5f, -1))
            {
                context.Check($"nav.{passage}.second", "第二落脚点可用", false);
                yield break;
            }
            goals[1] = second.position;
            for (var i = 0; i < 2; i++) context.CommandGoToPoint(bots[i], goals[i]);
            var overlap = false;
            var pending = new McsBenchmarkPending();
            yield return context.WaitUntil(() =>
            {
                var active = 0;
                for (var i = 0; i < 2; i++)
                {
                    var owner = bots[i]?.AIData?.BotOwner;
                    if (owner == null || owner.IsDead) return true;
                    if (NavGapExecutor.IsHopping(owner)) active++;
                    if (!arrived[i] && McsBenchmarkObservation.Landed(owner, since, passage, out var landed)
                        && Time.time > landed && NavBridge.Arrived(bots[i].Position, goals[i], 1f)
                        && McsBenchmarkContext.GetMcsBotPlayerData(bots[i])?.TargetPos == goals[i]) arrived[i] = true;
                }
                overlap |= active > 1;
                return arrived[0] && arrived[1];
            }, 90f, pending, 0.05f);
            for (var i = 0; i < 2; i++)
            {
                var owner = bots[i]?.AIData?.BotOwner;
                context.Check($"nav.{passage}.bot{i}", $"护航 {i + 1} 真实落地并续行至原目标", arrived[i]
                    && McsBenchmarkObservation.Walked(owner, since), McsBenchmarkObservation.DescribeNavGaps(owner, since));
            }
            context.Check($"nav.{passage}.queue", "两人依次通过", arrived[0] && arrived[1] && !overlap);
        }
    }

    internal sealed class McsBenchmarkVaultClearanceTest : McsBenchmarkTestBase
    {
        public override string Id => "Nav.VaultClearance";
        public override string Title => "绕行、纠偏与窗口净空";
        public override string Description => "检查绕行回头路和纠偏半径，用临时碰撞体验证地面支撑、实体墙、矮窗台与低窗沿。";

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var blocked = Vector3.zero;
            var left = Vector3.left * 2f;
            var right = Vector3.right * 2f;
            context.Check("nav.arrival", "精确到达要求同层，拒绝垂直错层与水平超距",
                NavBridge.Arrived(left, left + Vector3.up * 0.4f, 1f) && !NavBridge.Arrived(left, left + Vector3.up, 2f)
                && !NavBridge.Arrived(left, right, 1f));
            context.Check("nav.routeEnds", "接续路径两端都要接上，拒绝单点、倒序和跨层",
                NavBridge.Connected([left, blocked, right], left, right) && !NavBridge.Connected([right], left, right)
                && !NavBridge.Connected([right, left], left, right) && !NavBridge.Connected([left, right + Vector3.up], left, right));
            context.Check("nav.detourReturn", "绕行后半程穿过原卡点时拒绝路线",
                NavBridge.ReturnsToBlockedPoint(blocked, [left, left, right]));
            context.Check("nav.detourClear", "绕开卡点的折线路线保留",
                !NavBridge.ReturnsToBlockedPoint(blocked, [left, left + Vector3.forward * 2f, right + Vector3.forward * 2f]));
            context.Check("nav.rescueRadius", "纠偏半径从 5 米起步，每次增加 0.5 米，最多 15 米",
                !RescueWatch.IsWithinRescueDistance(blocked, Vector3.right * 5.5f, 0)
                && RescueWatch.IsWithinRescueDistance(blocked, Vector3.right * 5.5f, 1)
                && RescueWatch.IsWithinRescueDistance(blocked, Vector3.right * 15f, 20)
                && !RescueWatch.IsWithinRescueDistance(blocked, Vector3.right * 15.1f, 100));
            var probe = new GameObject("McsVaultClearanceProbe");
            try
            {
                int mask = LayersMaskController.PlayerStaticCollisionsMask;
                var layer = 0;
                while (layer < 31 && (mask & (1 << layer)) == 0) layer++;
                probe.layer = layer;
                var origin = new Vector3(0f, 2000f, 0f);
                probe.transform.position = origin;
                var floor = probe.AddComponent<BoxCollider>();
                var volume = probe.AddComponent<BoxCollider>();
                volume.isTrigger = true;
                volume.center = Vector3.up;
                volume.size = new Vector3(2f, 3f, 4f);
                probe.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
                Physics.SyncTransforms();
                var axis = probe.transform.right;
                context.Check("nav.rotatedEntry", "旋转触发区按首次穿越计量，离开再进入仍保留后续路程",
                    Datas.TriggerData.FirstEntry(volume, [origin - axis * 4f, origin + axis * 3f, origin], out var remaining)
                    && Mathf.Abs(remaining - 7f) < 0.01f && Mgrs.TrapAvoidanceMgr.Contains(volume, Datas.TriggerData.Probe(volume, 0)));
                volume.enabled = false;
                probe.transform.rotation = Quaternion.identity;
                floor.center = Vector3.down * 0.1f;
                floor.size = new Vector3(4f, 0.2f, 4f);
                bool CanWalk() => NavGapDetector.CanWalkToPoint(origin - Vector3.forward, origin + Vector3.forward);
                Physics.SyncTransforms();
                context.Check("nav.detourFloor", "有平地支撑时允许侧移", CanWalk());
                bool Pass(float height) => NavGapDetector.Corridor(origin - Vector3.forward, origin + Vector3.forward, height);
                context.Check("nav.bridge", "有地面支撑的断网通道允许直行", Pass(1.75f));
                floor.enabled = false;
                Physics.SyncTransforms();
                context.Check("nav.bridgeVoid", "悬空通道拒绝匍匐", !Pass(0.7f));
                context.Check("nav.detourGap", "缺少地面支撑时拒绝侧移", !CanWalk());
                floor.enabled = true;
                var wall = probe.AddComponent<BoxCollider>();
                wall.center = Vector3.up * 1.5f;
                wall.size = new Vector3(3f, 3f, 0.1f);
                Physics.SyncTransforms();
                bool Open() => NavGapDetector.CanCrossFace(origin, Vector3.forward, origin.y, 1.1f);
                context.Check("nav.thinWall", "厚 10cm、高 3m 的实墙不能翻越", !Open());
                context.Check("nav.detourWall", "侧移路径上的薄墙会阻挡移动", !CanWalk());
                context.Check("nav.crawlWall", "匍匐不能穿过薄墙", !Pass(0.7f));
                wall.center = Vector3.up * 1.45f;
                wall.size = new Vector3(3f, 0.2f, 0.1f);
                Physics.SyncTransforms();
                context.Check("nav.crouch", "低梁只允许蹲姿或更低", !Pass(1.75f) && Pass(1.25f));
                wall.center = Vector3.up * 0.95f;
                Physics.SyncTransforms();
                context.Check("nav.crawl", "矮洞只允许匍匐", !Pass(1.25f) && Pass(0.7f));
                floor.enabled = false;
                wall.center = Vector3.up * 0.45f;
                wall.size = new Vector3(3f, 0.9f, 0.1f);
                Physics.SyncTransforms();
                context.Check("nav.sill", "高 90cm 的开阔窗台可通过净空检查", Open());
                var lintel = probe.AddComponent<BoxCollider>();
                lintel.center = Vector3.up * 2f;
                lintel.size = new Vector3(3f, 1.2f, 0.1f);
                Physics.SyncTransforms();
                context.Check("nav.lowLintel", "开口净高只有 50cm 时拒绝翻越", !Open());
            }
            finally
            {
                probe.SetActive(false);
                Object.Destroy(probe);
            }
            yield break;
        }
    }

    /// <summary>
    /// 「跨缺口」类测试的公共骨架：高台阶走下沿、翻窗（以后的翻栅栏）流程完全一样，
    /// 只有锚点对与期望的缺口类型不同。
    ///
    /// 判据的两条腿（缺一不可）：
    ///   · **过程**：`NavGapExecutor` 真的记录到了对应类型的缺口（`StepDown` / `Vault`）——
    ///     只看位移分不出"走边缘下去"和"绕楼梯下去"，两者都能到目标点、位移甚至更大；
    ///     判定时用缺口的**落点**（`FarPoint`）锚定"跨的是不是我们标的那个缺口"，
    ///     时间必须在本项**下令之后**；
    ///   · **结果**：在同一层到达原指令点，全程没有归队传送。
    ///
    /// ⚠️ **不以"台阶够不够高 / 水平够不够近"作门槛**：
    /// 本类验的是「护航有没有做出跨缺口这个动作」。现实里的台阶大多不高，短边缘同样能让
    /// `NavGapExecutor` 触发 StepDown —— 用几何数值当门槛，只会把"AI 做到了"误判成"AI 没做到"。
    /// 落差 / 水平偏移只写进 evidence 与日志作参考，不参与判定。
    ///
    /// 位置变动的约定照旧：**被测对象是"过程" ⇒ 单位必须真实移动，不能传送**
    ///（所以这里只用 `PlaceNear` 把它放到起点附近，再由它自己走到目标）。
    ///
    /// ⚠️ **先验锚点、再判 AI**：锚点没标定 / 目标点不在导航网格上，本类会直接判
    /// `nav.anchors` 失败并**结束本项**，绝不把它记成"AI 不会走下沿"。
    /// 但**不再**把"落差不够"当成锚点不合格 —— 那条标准本身就是错的（见上）。
    /// </summary>
    internal abstract class McsBenchmarkNavGapTestBase : McsBenchmarkTestBase
    {
        /// <summary>起点锚点 Id（要贴到障碍的近侧）。</summary>
        protected abstract string StartAnchorId { get; }

        /// <summary>目标锚点 Id（障碍的另一侧）。</summary>
        protected abstract string TargetAnchorId { get; }

        /// <summary>期望出现的跨缺口类型。</summary>
        protected abstract ENavGapType ExpectedGapType { get; }

        /// <summary>日志与断言里用的中文名（"走下沿" / "翻越"）。</summary>
        protected abstract string GapLabel { get; }

        /// <summary>
        /// 给护航走到目标的时间上限（秒）。
        /// 35s：到位判据已经改对（见 <see cref="OwnTargetArriveRadius"/>），不再需要靠"等满 70s 撞运气"。
        /// </summary>
        protected virtual float MoveTimeoutSeconds => 35f;

        /// <summary>"它真的动了"的最小水平位移（米）。</summary>
        private const float MinHorizontalMove = 3f;

        private const float OwnTargetArriveRadius = 1f;

        /// <summary>已经记录到期望缺口后，再多等这么久就收尾（不必等满总超时）。</summary>
        private const float PostGapGraceSeconds = 15f;

        /// <summary>已经记录到期望缺口后，连续这么多秒零位移就判定"卡住"并收尾。</summary>
        private const float StuckSeconds = 4f;

        /// <summary>判定"还在移动"的最小位移（米）/ 采样间隔 1s。</summary>
        private const float MinProgressStep = 0.4f;

        /// <summary>起点距目标至少要比目标半径多出这么多米，否则"走过去"这件事根本不存在。</summary>
        private const float MinStartGapSlack = 3f;

        /// <summary>
        /// 本类一律**精确放置**：锚点就是"它当时站的位置"，随机偏移会让"到底站哪"不可知，
        /// 判据（有没有翻越 / 有没有走下沿）就失去意义。
        /// </summary>
        protected virtual bool UsesExactPlacement => true;

        /// <summary>
        /// 本项是否要求护航"物理上会翻越"。
        /// 翻窗要开：`InitVaultComponentPatch` 只在 `!UsedSimplifiedSkeleton` 时才把翻越组件换成完整版，
        /// 否则护航拿到的是精简组件、**根本翻不了**，而日志里只会表现为"一直绕路"。
        /// </summary>
        protected virtual bool RequiresVaultCapability => false;

        /// <summary>
        /// 本项开测前要打上的**翻越标记**（翻窗专用）；null 表示本项不需要。
        ///
        /// 为什么要有它：靠"手工标窗户内外两点"根本不知道墙和窗在哪 —— 实测两次标出来的位置
        /// 在 `TryDetectVault` 里都不构成"可翻的窗"（诊断卡在"目标不在墙后"、"窗台上方 1.35m 处被挡"）。
        /// 而 Mcs **自带**一套机制：谁成功翻过某扇窗，就把 `{起翻位, 落点, 朝向}` 记进 `PlayerVaultHints`；
        /// 护航在 `McsBaseLayer.CheckForVaultableObstacle` 里**优先**查它
        ///（`TryFind(bot 位置, 移动方向, 3f)`，要求方向点积 ≥0.5），命中就拿标记的 `Forward` 去探障碍。
        /// ⇒ 把标记打上 + 把护航放在起翻位 + 朝标记方向下令，它就会主动选这扇窗翻。
        /// </summary>
        protected virtual McsBenchmarkVaultMark VaultMark => null;

        /// <summary>精确放置时"起点距目标"的余量：落点就是锚点本身，只要求比目标半径多 1m 即可。</summary>
        private const float ExactStartGapSlack = 1f;

        /// <summary>
        /// **随机**放置时，护航落点允许比"计划落点"再远多少米。
        /// 传送本身带校验，这里是**兜底**：护航落地后可能立刻自行走开一段，
        /// 但若它仍在几十米外，那就是传送没生效，必须报传送问题而不是 AI 问题。
        /// </summary>
        private const float BotPlayerPlacementSlack = 8f;

        /// <summary>
        /// **精确**放置时的落点容差（米）。
        ///
        /// 为什么必须比随机那条紧得多：精确放置的语义是"它当时站的位置 = 起翻位"，
        /// 判据（有没有翻越 / 有没有走下沿）全靠这个前提。
        /// 旧值 8m（沿用随机那条的兜底）漏过过 3.8m 的漂移；改成 1.5m 后又漏过过 1.0m ——
        /// 1.0m 看着不大，但锚点离翻越标记起点本来就有 ~2.1m，1.0m 的偏移正好把它顶到 `TryFind`
        /// 的 3m 半径边线上（2026-10-06 实测：2.1m → 2.7m，翻窗以"绕路 20.9m"假红）。
        /// ⇒ 精确放置就得按"贴住锚点"来要求，容差给 0.3m（贴网格本身只偏 0.05m，余量足够）。
        /// </summary>
        private const float ExactPlacementSlack = 0.3f;

        /// <summary>实测落点超出容差 / 没能站住时**重放**几次（不是量一次就判）。</summary>
        private const int PlacementRetries = 4;

        /// <summary>"它站住了没有"的采样窗时长（秒）。</summary>
        private const float IdleSampleSeconds = 0.6f;

        /// <summary>一个采样窗内的允许位移（米）—— 超过就算"还在走"。</summary>
        private const float IdleDriftTolerance = 0.3f;

        /// <summary>一个采样窗内还没站住时再采几轮（每轮 <see cref="IdleSampleSeconds"/> 秒）。</summary>
        private const int IdleSampleAttempts = 3;

        /// <summary>
        /// 跨缺口事件离"起点→目标"这条线段的允许距离（米）—— **兜底判据**用。
        ///
        /// 主判据是"缺口**落点**贴近目标锚点"（见 <see cref="GapLandingSlack"/>）；
        /// 只有落点不在目标点附近时才退到这一条（典型是翻窗：目标点特意标在窗后 8~12m，
        /// 而缺口落点就在窗外 1~2m）。超过这个距离就认为它跨的不是我们标的那个缺口。
        /// </summary>
        private const float GapAnchorRadius = 6f;

        /// <summary>
        /// 缺口**落点**离目标锚点的允许距离放宽量（米）。
        /// 主判据 = `落点距目标 ≤ 目标锚点 InteractRadius + 本值`。
        ///
        /// 为什么以"落点"而不是"台阶高度/水平距离"为准：本项要验的是
        /// **护航有没有做出跨缺口的动作**，不是这对锚点够不够陡。
        /// 现实中大量台阶并不高，但它们照样能让 `NavGapExecutor` 触发 StepDown；
        /// 以高度作门槛只会把"AI 做到了"误判成"AI 没做到"。
        /// </summary>
        private const float GapLandingSlack = 8f;

        public override IEnumerator Execute(McsBenchmarkContext context)
        {
            var startAnchor = McsBenchmarkAnchors.Find(StartAnchorId);
            var targetAnchor = McsBenchmarkAnchors.Find(TargetAnchorId);

            if (!McsBenchmarkAnchors.IsCalibrated(startAnchor) || !McsBenchmarkAnchors.IsCalibrated(targetAnchor))
            {
                context.Check(
                    "nav.anchors",
                    $"锚点已标定（{StartAnchorId} / {TargetAnchorId}）",
                    false,
                    "坐标未标定：进图站到对应位置 → 配置管理器「基准测试」→「把当前位置标定为锚点」，"
                    + "把打印出的坐标填进 Client/Test/Anchors/McsBenchmarkAnchors.cs 里对应的那一行");
                yield break;
            }

            var botPlayers = context.BotPlayers;
            if (botPlayers.Count == 0)
            {
                context.Check("nav.setup", "存在可驱动的护航", false, "本局没有护航");
                yield break;
            }

            // —— ① 锚点自检：目标点必须在可行走面上，且两点要构成"落差"场景 ——
            if (!McsBenchmarkPlacement.TryResolveOnNavMesh(
                    targetAnchor.Target, targetAnchor.Target, out var snappedTarget, out var snapReason))
            {
                context.Check(
                    "nav.anchors",
                    "目标点在导航网格上（否则它根本走不到）",
                    false,
                    $"目标点 {McsBenchmarkLog.FormatVector(targetAnchor.Target)} 不在可行走面上（{snapReason}）——"
                    + " 请重新标定目标锚点");
                yield break;
            }

            var anchorDrop = startAnchor.Target.y - targetAnchor.Target.y;
            var anchorHorizontal = Vector2.Distance(
                new Vector2(startAnchor.Target.x, startAnchor.Target.z),
                new Vector2(targetAnchor.Target.x, targetAnchor.Target.z));

            // ⚠️ 场景参数只**记录**，不参与判定。
            // 本项验的是"护航有没有做出跨缺口的动作"，不是"这对锚点够不够陡"：
            // 现实里的台阶大多不高，短边缘照样能让 `NavGapExecutor` 触发 StepDown，
            // 以落差/水平距离作门槛只会把"AI 做到了"误判成"AI 没做到"。
            // 这里唯一的硬前提（前面已各自报错并结束）是"锚点已标定"+"目标点在可行走面上"。
            context.Check(
                "nav.anchors",
                "锚点可用（已标定 + 目标点在可行走面上）",
                true,
                $"落差 {anchorDrop:F2}m，水平偏移 {anchorHorizontal:F1}m，"
                + $"目标点吸附到 {McsBenchmarkLog.FormatVector(snappedTarget)}"
                + "（场景参数仅记录、不参与判定；判据是「有没有做出跨缺口的动作」）");

            var botPlayer = botPlayers[0];

            // —— ② 前置自检：这台护航到底会不会翻（不会翻就该报能力问题，不是"AI 不翻"） ——
            if (RequiresVaultCapability)
            {
                var capable = DescribeVaultCapability(botPlayer.AIData?.BotOwner, out var capabilityEvidence);
                context.Check(
                    "nav.vaultCapable",
                    "这台护航具备翻越能力（否则本项测不出任何东西）",
                    capable,
                    capabilityEvidence);

                if (!capable)
                {
                    McsBenchmarkLog.Warning($"护航不具备翻越能力（{capabilityEvidence}）——"
                                          + $" 跳过 {Id} 的行为断言，这是能力问题、不是 AI 问题");
                    yield break;
                }
            }

            // 翻越黑名单是 60s / 1.5m 且 TickVault 失败走 immediate —— 上一次尝试失败就会把本项
            // 在窗口内永久判死。测前把起点与目标附近清一遍，让它有机会真正重试。
            NavGapExecutor.ClearVaultBlacklist(startAnchor.Target, 3f);
            NavGapExecutor.ClearVaultBlacklist(targetAnchor.Target, 3f);

            // —— ② 放到起点附近（3~6m 环带，最后一段让它自己走） ——
            // 老板会自动一起传（`TryPlaceNear` 内建）：只传护航时它会立刻把目标点改回"老板周围"、
            // 进 `Mcs:TooFar` 往老板那边跑 —— 实测跨缺口项里出现过 61.7m 的无谓位移、最终超时不到位。
            // `awayFromTarget` 保证落点落在**背离目标**的那一侧，否则起点距目标只剩两米。
            if (!context.PlaceNear(botPlayer, startAnchor, out var placedDistance,
                    awayFromTarget: snappedTarget, exact: UsesExactPlacement))
            {
                context.Check("nav.placed", $"护航能被放到 {StartAnchorId} 附近", false,
                    "放置失败：随机 + 重试 + 范围退让都用完了（该锚点可以设一个人工接近点）");
                yield break;
            }

            context.Check("nav.placed", $"护航已放到起点附近（{StartAnchorId}）", true,
                $"落点距锚点 {placedDistance:F1}m");

            // —— ②b 先确认"护航真的站在起翻位上"，而且**是站住的** ——
            // 传送曾是静默失效的：`Player.Teleport` 只改坐标不改 bot 的导航记账，
            // `BotMover.method_12()` 下一帧就按旧记账把它拉回传送前的位置（实测被拉回 63.4m）。
            // 那种情况下本项会以"AI 不会走下沿"的形式假红 —— 必须明说这是传送问题。
            //
            // ⚠️ 2026-10-06 连着踩了两次同一族问题，所以这里判**两件事**，缺一不可：
            //
            // ① **落点要贴住锚点**。旧容差 8m 漏过 3.8m 的漂移；收到 1.5m 后又漏过 1.0m ——
            //    锚点离"翻越标记起点"本来就有 ~2.1m，1.0m 的偏移正好把它顶到 `TryFind` 的 3m 半径边线上
            //   （实测 2.1m → 2.7m，翻窗以"绕路 20.9m"收场）。精确放置的容差因此收到 0.3m。
            // ② **它是站住的**。判据用**位移量**，不用引擎速度字段 —— `MovementContext.Velocity` 只读、
            //    `Player.Speed` 是配置值，只有"0.6 秒内挪了几米"是可靠的。
            //    之前正是漏了这一条：`Mover.DestMoveSpeed=1.00 / Sprinting=True` 一路带到落地之后，
            //    它接着全速跑开，位移、`起点距目标`、`距标记起点` 三项一起被污染。
            //   （`McsBenchmarkPlacement.TeleportBot` 现在会把这两个字段归零，这里是"归零到底有没有生效"的验收。）
            // 任一不合格就重放，重放仍不行才判"传送/残留速度问题"并跳过行为断言 —— 绝不当成 AI 失败。
            var escortPlacementTolerance = placedDistance
                                         + (UsesExactPlacement ? ExactPlacementSlack : BotPlayerPlacementSlack);
            var escortDistanceToStart = float.MaxValue;
            var idleDrift = float.MaxValue;
            var placementAttempts = 0;

            for (var attempt = 0; ; attempt++)
            {
                yield return context.Wait(1f);

                for (var idleSample = 0; idleSample < IdleSampleAttempts; idleSample++)
                {
                    var idleFrom = botPlayer.Position;
                    yield return context.Wait(IdleSampleSeconds);
                    idleDrift = Vector3.Distance(idleFrom, botPlayer.Position);
                    if (idleDrift <= IdleDriftTolerance)
                    {
                        break;
                    }
                }

                escortDistanceToStart = Vector3.Distance(botPlayer.Position, startAnchor.Target);

                var placedWell = escortDistanceToStart <= escortPlacementTolerance
                                 && idleDrift <= IdleDriftTolerance;
                if (placedWell || attempt >= PlacementRetries)
                {
                    break;
                }

                placementAttempts = attempt + 1;
                McsBenchmarkLog.Warning($"[{Id}] 护航没能在 {StartAnchorId} 站住：距锚点 {escortDistanceToStart:F1}m"
                                      + $"（容差 {escortPlacementTolerance:F1}m）、{IdleSampleSeconds:F1}s 内还漂 {idleDrift:F2}m"
                                      + $"（容差 {IdleDriftTolerance:F1}m）—— 重新放置（第 {placementAttempts} 次重放）");

                if (!context.PlaceNear(botPlayer, startAnchor, out placedDistance,
                        awayFromTarget: snappedTarget, exact: UsesExactPlacement))
                {
                    McsBenchmarkLog.Warning($"重放失败（{StartAnchorId}）—— 保留上一次的实测结果继续判定");
                    break;
                }
            }

            var escortAtStart = escortDistanceToStart <= escortPlacementTolerance;
            var escortIdle = idleDrift <= IdleDriftTolerance;
            var replayNote = placementAttempts == 0 ? string.Empty : $"（放偏/没站住，已重放 {placementAttempts} 次）";

            context.Check(
                "nav.escortAtStart",
                $"护航确实落在起点附近（距 {StartAnchorId} ≤ {escortPlacementTolerance:F1}m）",
                escortAtStart,
                $"计划落点距锚点 {placedDistance:F1}m，实测护航距锚点 {escortDistanceToStart:F1}m" + replayNote);

            context.Check(
                "nav.escortIdle",
                $"开测前护航是站住的（{IdleSampleSeconds:F1}s 采样窗内位移 ≤ {IdleDriftTolerance:F1}m）",
                escortIdle,
                $"{IdleSampleSeconds:F1}s 内实测位移 {idleDrift:F2}m" + replayNote);

            if (!escortAtStart || !escortIdle)
            {
                McsBenchmarkLog.Warning($"[{Id}] 护航没有被真正放到 {StartAnchorId} 并站住"
                                      + $"（实测距锚点 {escortDistanceToStart:F1}m、{IdleSampleSeconds:F1}s 内漂 {idleDrift:F2}m，"
                                      + $"计划 {placedDistance:F1}m，已重放 {placementAttempts} 次）——"
                                      + $" 跳过 {Id} 的行为断言，这是传送/残留速度问题、不是 AI 问题");
                yield break;
            }

            var startPosition = botPlayer.Position;
            var startDistanceToTarget = Vector3.Distance(startPosition, snappedTarget);

            // —— ③ 先确认"起点离目标足够远"，否则这一步测不到任何东西 ——
            // 放置点若已经落在目标半径内，轮询第一帧就满足到位条件：位移 0、没有跨缺口、却"到位"了，
            // 断言会以"AI 不会翻越"的形式假红（实测踩过：起点距目标 1.0m，整项 1.0s 就结束）。
            // 这时该报的是锚点/放置问题，不是 AI 问题。
            // 精确放置时落点就是锚点本身，"起点距目标"就等于两锚点的距离 —— 不再额外要 3m 余量
            //（否则 4.9m 的窗户内外沿会被误判成"太近"）。随机放置仍保留 3m 余量。
            var minStartGap = targetAnchor.InteractRadius
                            + (UsesExactPlacement ? ExactStartGapSlack : MinStartGapSlack);
            if (startDistanceToTarget < minStartGap)
            {
                context.Check(
                    "nav.startgap",
                    $"起点距目标 ≥ {minStartGap:F1}m（否则测不到「走过去」）",
                    false,
                    $"放置点距目标只有 {startDistanceToTarget:F1}m（目标半径 {targetAnchor.InteractRadius:F1}m）——"
                    + $" 说明 {StartAnchorId} 与 {TargetAnchorId} 太近或落在同一侧："
                    + "请把这一对锚点拉开到「障碍两侧」并相距 6~8m 以上，再重新标定");
                yield break;
            }

            context.Check(
                "nav.startgap",
                $"起点距目标 ≥ {minStartGap:F1}m",
                true,
                $"起点距目标 {startDistanceToTarget:F1}m");

            // —— ③b 打上"翻越标记"（翻窗专用） ——
            // **必须在下面下令之前**：护航是先查标记、再决定要不要翻（`CheckForVaultableObstacle` 的第一条）。
            // 标记的 `Forward` 必须与它接下来的移动方向大致同向（`TryFind` 要求点积 ≥0.5），
            // 而目标点本身就是从落点沿这个方向算出来的 ⇒ 天然同向。
            var vaultMark = VaultMark;
            if (vaultMark != null)
            {
                if (!vaultMark.IsCalibrated)
                {
                    context.Check("nav.vaultMark", "翻越标记已标定", false,
                        "标记还是占位坐标（Vector3.zero）—— 进图手动翻一次那扇窗，把日志里 `[McsVaultHint]` 的"
                        + " 三行填进 `McsBenchmarkAnchors.VaultWindowMark`");
                    yield break;
                }

                // 标记的朝向必须与本项"起点 → 目标"的走向一致：`TryFind` 要求点积 ≥0.5，
                // 不一致时标记会被**静默忽略**。实测手工标的"里 → 外"与当初录标记的朝向正好相反，
                // 所以这里按需要把它反向（窗户两个方向都能翻，等价）。
                var orientedMark = vaultMark.OrientedFrom(botPlayer.Position, snappedTarget);
                var reversed = !ReferenceEquals(orientedMark, vaultMark);
                orientedMark.Apply();

                context.Check(
                    "nav.vaultMark",
                    "已把翻越标记打给护航（它会优先走这扇窗翻）",
                    true,
                    $"标记 StartPos {McsBenchmarkLog.FormatVector(orientedMark.StartPos)}，"
                    + $"EndPos {McsBenchmarkLog.FormatVector(orientedMark.EndPos)}，"
                    + $"Forward {McsBenchmarkLog.FormatVector(orientedMark.Forward)}"
                    + (reversed ? "（**已按走向反向**：原始记录朝向与本项「起点→目标」相反）" : "（与走向一致）")
                    + $"；当前生效标记数 {PlayerVaultHints.All.Count}；"
                    + $"护航距标记起点 {Vector3.Distance(botPlayer.Position, orientedMark.StartPos):F1}m"
                    + "（`TryFind` 的搜索半径是 3m，所以要把它放在起翻位上）");
            }

            // —— ④ 走生产指令层让它过去（与玩家点菜单"前往地点"同源） ——
            // 记下令时刻：跨缺口事件必须发生在这之后，否则可能是本项开始前它自己乱逛时跨的
            var commandTime = Time.time;
            context.CommandGoToPoint(botPlayer, snappedTarget);

            var mcsBotPlayerData = McsBenchmarkContext.GetMcsBotPlayerData(botPlayer);

            context.Check("nav.commandTarget", "指令保留指定坐标", mcsBotPlayerData?.TargetPos == snappedTarget);

            // —— ⑤ 轮询轨迹：最低 Y、最大水平位移、是否到位 ——
            var botOwner = botPlayer.AIData?.BotOwner;

            var minY = startPosition.y;
            var maxHorizontal = 0f;
            var lastProgressPosition = startPosition;
            var lastProgressSampleTime = Time.time;
            var lastProgressTime = Time.time;
            var gapSeenTime = -1f;

            // 缺口"落点"离目标锚点的允许距离 —— 主判据的半径
            var landingRadius = targetAnchor.InteractRadius + GapLandingSlack;

            var pending = new McsBenchmarkPending();
            yield return context.WaitUntil(
                () =>
                {
                    var position = botPlayer.Position;
                    if (position.y < minY)
                    {
                        minY = position.y;
                    }

                    var horizontal = Vector2.Distance(
                        new Vector2(position.x, position.z), new Vector2(startPosition.x, startPosition.z));
                    if (horizontal > maxHorizontal)
                    {
                        maxHorizontal = horizontal;
                    }

                    // 每 1s 采一次"还在不在动"（护航镜像静止老板时本身就慢，所以窗口给 1s、阈值只 0.4m）
                    if (Time.time - lastProgressSampleTime >= 1f)
                    {
                        if (Vector3.Distance(position, lastProgressPosition) > MinProgressStep)
                        {
                            lastProgressTime = Time.time;
                        }

                        lastProgressPosition = position;
                        lastProgressSampleTime = Time.time;
                    }

                    if (!NavGapExecutor.IsHopping(botOwner) && NavBridge.Arrived(position, snappedTarget, OwnTargetArriveRadius)) return true;

                    // ② 已经记录到期望缺口后，就不必再无谓地等满总超时（实测两个 Nav 项都白等了 70s）
                    if (gapSeenTime < 0f
                        && (McsBenchmarkObservation.HasNavGapLandingNear(
                                botOwner, ExpectedGapType, snappedTarget, landingRadius, commandTime,
                                out _, out _)
                            || McsBenchmarkObservation.HasNavGapNear(
                                botOwner, ExpectedGapType, startPosition, snappedTarget, GapAnchorRadius, commandTime,
                                out _, out _, 0f)))
                    {
                        gapSeenTime = Time.time;
                    }

                    if (gapSeenTime > 0f)
                    {
                        if (Time.time - gapSeenTime >= PostGapGraceSeconds)
                        {
                            return true;
                        }

                        if (Time.time - lastProgressTime >= StuckSeconds)
                        {
                            return true;
                        }
                    }

                    return false;
                },
                MoveTimeoutSeconds,
                pending,
                0.25f);

            // —— 主判据：它有没有做出「跨缺口」这个动作 ——
            // ① 缺口**落点**贴近我们标的目标锚点 ⇒ 就是这一次（最直接，且与台阶高度无关）；
            // ② 落点不靠近目标点时退一步：事件本身落在"起点→目标"这条线段附近
            //   （典型是翻窗 —— 目标点特意标在窗后 8~12m，而缺口落点就在窗外 1~2m）。
            var gapRecorded = McsBenchmarkObservation.HasNavGapLandingNear(
                botOwner, ExpectedGapType, snappedTarget, landingRadius, commandTime,
                out var gapRecord, out var gapLandingDistance);
            var gapMatchedBy = gapRecorded
                ? $"缺口的落点距目标 {gapLandingDistance:F1}m（上限 {landingRadius:F1}m）"
                : null;
            var gapSegmentDistance = -1f;

            if (!gapRecorded
                && McsBenchmarkObservation.HasNavGapNear(
                    botOwner, ExpectedGapType, startPosition, snappedTarget, GapAnchorRadius, commandTime,
                    out gapRecord, out gapSegmentDistance, 0f))
            {
                gapRecorded = true;
                gapMatchedBy = $"事件落在起点→目标线段 {gapSegmentDistance:F1}m 内";
            }

            var finalDistance = Vector3.Distance(botPlayer.Position, snappedTarget);
            var requiredHorizontalMove = Mathf.Min(MinHorizontalMove, Mathf.Max(1.5f, startDistanceToTarget * 0.5f));
            var moved = maxHorizontal >= requiredHorizontalMove;
            context.Check("nav.noTeleport", "开始移动后没有通过传送完成路线", McsBenchmarkObservation.Walked(botOwner, commandTime));
            context.Check(
                "nav.moved",
                "护航真的移动了（不走就无从谈跨缺口）",
                moved,
                $"过程中最大水平位移 {maxHorizontal:F1}m（要求 ≥ {requiredHorizontalMove:F1}m"
                + $"，= min({MinHorizontalMove:F1}m, max(1.5m, 起点距目标 {startDistanceToTarget:F1}m × 0.5))）");

            context.Check(
                $"nav.gap.{ExpectedGapType}",
                $"它真的做出了「{GapLabel}」（跨缺口）这个动作，而不是绕路过去",
                gapRecorded,
                gapRecorded
                    ? $"跨缺口事件：{gapRecord.Type}，实际落地于 {McsBenchmarkLog.FormatVector(gapRecord.Position)}，"
                      + $"落点 {McsBenchmarkLog.FormatVector(gapRecord.FarPoint)}，"
                      + $"判定依据：{gapMatchedBy}，下令后 {gapRecord.Time - commandTime:F1}s"
                    : $"没有在下令之后记录到 {ExpectedGapType}。"
                      + $"本项期间该单位的全部跨缺口记录：{McsBenchmarkObservation.DescribeNavGaps(botOwner, commandTime)}"
                      + $"（场景参数：落差 {anchorDrop:F2}m / 水平偏移 {anchorHorizontal:F1}m）"
                      + $"；过程参考：起点 Y={startPosition.y:F2}，最低 Y={minY:F2}，"
                      + $"落差 {startPosition.y - minY:F2}m，最大水平位移 {maxHorizontal:F1}m。"
                      + "\n      跨缺口规划诊断（每一道闸门的实测结果）："
                      + McsBenchmarkVaultProbe.Describe(botOwner, commandTime));

            // 下降量只作**过程参考**，不参与判定 —— 本项要的是「有没有走出边缘」这个动作，
            // 不是「台阶够不够高」；短台阶的下降量本来就可以很小。
            McsBenchmarkLog.Info($"[{Id}] 过程参考：起点 Y={startPosition.y:F2} → 最低 Y={minY:F2}"
                               + $"（落差 {startPosition.y - minY:F2}m，锚点落差 {anchorDrop:F2}m），"
                               + $"最大水平位移 {maxHorizontal:F1}m，起点距目标 {startDistanceToTarget:F1}m");

            context.Check("nav.arrived", "同层到达原指令坐标",
                NavBridge.Arrived(botPlayer.Position, snappedTarget, OwnTargetArriveRadius),
                $"距锚点 {finalDistance:F1}m，起点距目标 {startDistanceToTarget:F1}m，"
                + $"用时 {pending.ElapsedSeconds:F1}s" + (pending.TimedOut ? "，超时" : string.Empty));

            // —— 本项账本（L2 / Wave 2）：通用层 + 兜底的候选，**只记录、不判红** ——
            // 本项是通过「前往地点」指令驱动的，所以真正该点亮的是 `Mcs:GoToPointCommand3`；
            // 若它没亮而 `Mcs:TooFar3` / `Mcs:Partoling3` 亮了，说明指令没被接住 —— 这条账本正好能看出来。
            McsBenchmarkBranchAssert.ReportObserved(
                context,
                "branch.nav.observed",
                "通用层 + 兜底的出口点亮情况（只记录、不判红）",
                McsBenchmarkBranchAssert.Merge(
                    McsBenchmarkBranchManifest.CommonReasons,
                    McsBenchmarkBranchManifest.GuardAndFallbackReasons));
        }

        /// <summary>
        /// 护航"翻越能力"自检。任何一条不过都说明**物理上翻不了**，此时应当报能力问题、
        /// 而不是把它记成"AI 不翻"（`InitVaultComponentPatch.cs:20-28`）。
        /// </summary>
        private static bool DescribeVaultCapability(BotOwner botOwner, out string evidence)
        {
            var player = botOwner?.GetPlayer;
            if (player == null)
            {
                evidence = "取不到 BotOwner / Player";
                return false;
            }

            var reasons = new List<string>();
            if (player.UsedSimplifiedSkeleton)
            {
                reasons.Add("UsedSimplifiedSkeleton=true（`InitVaultComponentPatch` 会直接跳过 ⇒ 精简版翻越组件）");
            }

            if (player.VaultingComponent == null)
            {
                reasons.Add("VaultingComponent=<null>");
            }

            if (player.VaultingGameplayRestrictions == null)
            {
                reasons.Add("VaultingGameplayRestrictions=<null>");
            }
            else if (!player.VaultingGameplayRestrictions.CanVaulting())
            {
                reasons.Add("VaultingGameplayRestrictions.CanVaulting()=false");
            }

            evidence = reasons.Count == 0
                ? "VaultingComponent 已初始化、非精简骨架、CanVaulting()=true"
                : string.Join("；", reasons);
            return reasons.Count == 0;
        }
    }

    /// <summary>P0：高台阶走下沿（用户例 1）。</summary>
    internal sealed class McsBenchmarkLedgeWalkOffTest : McsBenchmarkNavGapTestBase
    {
        public override string Id => "Nav.LedgeWalkOff";

        public override string Title => "高台阶走下沿";

        public override string Description =>
            "放到高台阶上沿、目标点在台下，断言它真的走边缘下去（StepDown）而不是绕楼梯";

        protected override string StartAnchorId => "Reserved.HighLedgeTop";

        protected override string TargetAnchorId => "Reserved.HighLedgeBottom";

        protected override ENavGapType ExpectedGapType => ENavGapType.StepDown;

        protected override string GapLabel => "走下沿";
    }

    /// <summary>P0：翻窗（用户例 2）。</summary>
    internal sealed class McsBenchmarkVaultWindowTest : McsBenchmarkNavGapTestBase
    {
        public override string Id => "Nav.VaultWindow";

        public override string Title => "翻窗";

        public override string Description =>
            "放到窗户内侧、目标点在窗外，断言它真的翻过去（Vault）而不是绕路；"
            + "开测前把「老板亲手翻这扇窗」记录下的翻越标记打给护航，让它主动选这扇窗翻";

        protected override string StartAnchorId => "Reserved.VaultWindowInside";

        protected override string TargetAnchorId => "Reserved.VaultWindowOutside";

        protected override ENavGapType ExpectedGapType => ENavGapType.Vault;

        protected override string GapLabel => "翻越";

        /// <summary>翻窗必须先确认这台护航"物理上会翻"，否则后面全是白测。</summary>
        protected override bool RequiresVaultCapability => true;

        /// <summary>
        /// 翻窗**不再靠手工标定窗户内外两点**（那两次标出来的位置在 `TryDetectVault` 里都不构成"可翻的窗"），
        /// 改用 Mcs 自带的机制：老板/玩家亲手翻过这扇窗后，Mcs 把 `{起翻位, 落点, 朝向}` 记进
        /// `PlayerVaultHints`；这里把它打给护航，护航就会主动选这扇窗翻。
        /// 起翻位与目标锚点也都由这枚标记推导（见 `McsBenchmarkAnchors`）。
        /// </summary>
        protected override McsBenchmarkVaultMark VaultMark => McsBenchmarkAnchors.VaultWindowMark;

    }
}
#endif
