using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Bots;
using EFT.Interactive;
using EFT.Weather;
using JsonType;
using HarmonyLib;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensibility;
using MiyakoCarryService.Client.Mgrs;
using MiyakoCarryService.Client.Test.Model;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Test.Harness
{
    /// <summary>
    /// 基准战局的驱动：构造战局设置、让外部联机子系统（Fika）先准备、强制进入储备站、结束战局（撤离）。
    /// 战局内的护航 / 假老板 / 敌人 / 战利品的生成见 McsBenchmarkEnvironment。
    /// </summary>
    internal static class McsBenchmarkRaidDriver
    {
        /// <summary>基准测试固定使用的战局地图：储备站（它有过境点、固定武器与适合测翻越的场景物）。</summary>
        public const string BenchmarkLocationId = "RezervBase";

        /// <summary>
        /// 构造基准战局的 RaidSettings：储备站 / 正午 / 晴天 / 无敌人 / 时间不流动。
        /// 与 NotCheater 的 BenchmarkMgr.BeginStartRaid() 同路数（已在同一 SPT 版本上验证过）。
        /// 找不到地图时返回 null。
        /// </summary>
        public static RaidSettings BuildBenchmarkRaidSettings()
        {
            var locations = GameLoop.Instance.Session?.LocationSettings?.locations;
            if (locations == null)
            {
                McsBenchmarkLog.Error("拿不到 Session.LocationSettings.locations，无法进入基准战局");
                return null;
            }

            var location = FindLocationById(locations, BenchmarkLocationId);
            if (location == null)
            {
                McsBenchmarkLog.Error($"找不到地图 {BenchmarkLocationId}，无法进入基准战局；当前共有 {locations.Count} 张图，前几张为：{DescribeLocations(locations, 5)}");
                return null;
            }

            return new RaidSettings
            {
                Side = ESideType.Pmc,
                PlayersSpawnPlace = EPlayersSpawnPlace.SamePlace,
                MetabolismDisabled = true,
                BotSettings = new BotControllerSettings(true, EBotAmount.NoBots, EBossType.AsOnline),
                WavesSettings = new WavesSettings(EBotAmount.NoBots, EBotDifficulty.AsOnline, true, false),
                // 正午、晴天、无雨无雾无风、时间流速 x0（ToTimeFlow() == 0f，游戏时钟不漂移）
                TimeAndWeatherSettings = new TimeAndWeatherSettings(
                    false,
                    false,
                    (int)ECloudinessType.Clear,
                    (int)ERainType.NoRain,
                    (int)EWindSpeed.Light,
                    (int)EFogType.NoFog,
                    (int)ETimeFlowType.x0,
                    12),
                SelectedDateTime = EDateTime.CURR,
                SelectedLocation = location,
                isInTransition = false,
                RaidMode = ERaidMode.Local,
                IsPveOffline = true,
                OnlinePveRaid = false,
            };
        }

        /// <summary>
        /// 进图前让联机子系统就位。按本机角色分流：
        ///   · 单机 / 主机 —— 走 Fika 的开房流程（`CreateMatch`），把状态切成 Host；
        ///   · 副机       —— 本方法不做任何事，副机要用 Fika 的界面正常加入主机的战局，
        ///                    然后用「作为副机接入当前战局」在战局里起基准会话（见 `McsBenchmarkMgr.AttachToCurrentRaid`）。
        ///
        /// 为什么副机不在这里自动加入：Fika 的加入流程需要先做端点探测
        /// （`MatchMakerUIScript.JoinMatch` 的 `CreatePingingClient` → `AttemptToPingHost(ServerGuid)` → `JoinMatch`），
        /// 需要主机 IP / ServerGuid 一整套信息，自动化的收益远小于它带来的失败面。细节见 skill §4.12。
        /// </summary>
        public static async Task<bool> PrepareMultiplayerAsync(RaidSettings raidSettings)
        {
            // Fika 若要参与，先确保接缝接上：子工程能接上就用自己的，接不上这里用反射补
            FikaBenchmarkAdapter.EnsureWired();

            var role = McsBenchmarkSession.LocalRole;
            McsBenchmarkLog.Info($"{McsBenchmarkSession.Describe()}，Fika 在场={FikaBenchmarkAdapter.IsFikaPresent}");

            if (role == EMcsBenchmarkRole.Client)
            {
                McsBenchmarkLog.Error("本机被设为副机，但「开始基准测试」是主机专用（它会把战局整个重建）。"
                                   + "副机请先用 Fika 的界面加入主机的战局，再点「作为副机接入当前战局」。");
                return false;
            }

            var prepare = McsSubsystemBootstrap.PrepareMultiplayerHostForBenchmarkRaid;

            McsBenchmarkLog.Info($"联机接缝状态：Prepare={prepare != null}");

            if (prepare == null)
            {
                return true;
            }

            McsBenchmarkLog.Info("检测到外部联机子系统，先让它准备基准战局");

            var isReady = await prepare(raidSettings);
            if (!isReady)
            {
                McsBenchmarkLog.Error("外部联机子系统准备失败，放弃本次进图");
            }

            return isReady;
        }

        /// <summary>
        /// 紧贴进图前的二次断言：联机子系统是否真的已经就绪（主机看 Host 状态，副机看 Client 状态）。
        /// 没有联机子系统时永远视为就绪。
        /// </summary>
        public static bool IsMultiplayerReady()
        {
            if (McsBenchmarkSession.LocalRole == EMcsBenchmarkRole.Client)
            {
                if (FikaBenchmarkAdapter.IsJoinedAsClient())
                {
                    return true;
                }

                McsBenchmarkLog.Error("本机还不是已加入状态的 Fika 副机，中止（否则会把加载界面卡死）");
                return false;
            }

            var isReady = McsSubsystemBootstrap.IsMultiplayerHostReadyForBenchmarkRaid;
            if (isReady == null)
            {
                return true;
            }

            if (isReady())
            {
                return true;
            }

            McsBenchmarkLog.Error("外部联机子系统尚未就绪，中止本次进图（否则会把加载界面卡死）");
            return false;
        }

        /// <summary>强制开一场基准战局。</summary>
        public static async Task EnterBenchmarkRaidAsync(RaidSettings raidSettings)
        {
            if (raidSettings == null)
            {
                return;
            }

            if (!TarkovApplication.Exist(out var tarkovApplication))
            {
                McsBenchmarkLog.Error("TarkovApplication 不存在，无法进入基准战局");
                return;
            }

            tarkovApplication._raidSettings = raidSettings;
            tarkovApplication.CurrentRaidNum++;
            tarkovApplication.CurrentTotalRaidNum++;

            Singleton<JobScheduler>.Instance.SetForceMode(true);
            await tarkovApplication.LocalGameMatching(raidSettings.TimeAndWeatherSettings);
            Singleton<JobScheduler>.Instance.SetForceMode(false);

            McsBenchmarkLog.Info($"已请求进入基准战局：{BenchmarkLocationId}");
        }

        /// <summary>
        /// 基准战局是否已经"完整加载"到玩家可以操作的程度。
        ///
        /// ⚠️ 不能只用 <see cref="GameLoop.IsGameStarted"/>：它在 OnGameStartedPatch 里就置 true，
        /// 那一刻只是 GameWorld 刚建好，Fika / 原版的倒计时与部署都还没跑。真正"战局开始"要到：
        ///   · 原版 `BaseLocalGame.vmethod_6()` 末尾、Fika `HostGameController.SetupEventsAndExfils()` 末尾
        ///     （`HostGameController.cs:757`）才置 `AbstractGame.Status = GameStatus.Started`；
        ///   · 战局内 UI（HUD / 背包 / 战局信息）要到 `BaseGameController.CountdownScreen()` 里
        ///     `GameUi.gameObject.SetActive(true)`（`BaseGameController.cs:380`）才可用，
        ///     否则按 Tab、O 这些键不会有任何反应；
        ///   · 本地玩家要到 `Spawn()`（`BaseLocalGame.cs:618`）之后才拿到控制权。
        /// 早于这几步做任何事（尤其是撤离），玩家就永远拿不到控制权。
        /// </summary>
        public static bool IsRaidReady()
        {
            if (!GameLoop.Instance.IsVaildGameWorld || !GameLoop.Instance.IsGameStarted)
            {
                return false;
            }

            if (!Singleton<AbstractGame>.Instantiated)
            {
                return false;
            }

            var abstractGame = Singleton<AbstractGame>.Instance;
            if (abstractGame.Status != GameStatus.Started)
            {
                return false;
            }

            var gameUi = abstractGame.GameUi;
            if (gameUi == null || !gameUi.gameObject.activeSelf)
            {
                return false;
            }

            var mainPlayer = GameLoop.Instance.MyPlayer;
            var gameWorld = Singleton<GameWorld>.Instance;
            if (mainPlayer == null || gameWorld == null || gameWorld.MainPlayer != mainPlayer)
            {
                return false;
            }

            return true;
        }

        /// <summary>把"当前卡在哪一项"打出来，便于定位为什么还没就绪。</summary>
        public static string DescribeRaidReadiness()
        {
            var gameLoop = GameLoop.Instance;
            var abstractGame = Singleton<AbstractGame>.Instantiated ? Singleton<AbstractGame>.Instance : null;
            var gameUi = abstractGame?.GameUi;
            var gameWorld = Singleton<GameWorld>.Instance;

            var statusText = abstractGame == null ? "<无 AbstractGame>" : abstractGame.Status.ToString();
            var gameUiActive = gameUi != null && gameUi.gameObject.activeSelf;
            var hasMainPlayer = gameWorld != null && gameWorld.MainPlayer != null;

            return $"IsGameStarted={gameLoop.IsGameStarted}, IsVaildGameWorld={gameLoop.IsVaildGameWorld}, "
                 + $"Status={statusText}, GameUiActive={gameUiActive}, MainPlayer={hasMainPlayer}";
        }

        /// <summary>
        /// 等待基准战局"完整加载"完成（不是等世界刚建好）。超时会放弃，避免基准测试挂死。
        /// </summary>
        public static IEnumerator WaitForBenchmarkRaidStarted(float timeoutSeconds = 180f)
        {
            var waitTime = new WaitForSeconds(1f);
            var deadline = Time.realtimeSinceStartup + timeoutSeconds;
            var nextReportTime = Time.realtimeSinceStartup + 10f;

            while (!IsRaidReady())
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    McsBenchmarkLog.Error($"等待基准战局完整加载超时：{DescribeRaidReadiness()}");
                    yield break;
                }

                if (Time.realtimeSinceStartup >= nextReportTime)
                {
                    nextReportTime = Time.realtimeSinceStartup + 10f;
                    McsBenchmarkLog.Info($"仍在等待战局完整加载：{DescribeRaidReadiness()}");
                }

                yield return waitTime;
            }

            // 就绪之后再等一拍：部署 UI 收起、HUD 与玩家控制权彻底稳定
            yield return new WaitForSeconds(1.5f);

            McsBenchmarkLog.Info($"基准战局已就绪：{DescribeRaidReadiness()}");
        }

        /// <summary>
        /// 随机挑一个当前可用的撤离点强制撤离（与 NotCheater 的 ExfilNow() 同路数）。
        /// 是"直接调 Stop"的强制撤离，不要求玩家真的走到撤离点，因此撤离点远近、是否需要钥匙都无所谓。
        ///
        /// CoopGame 与 LocalGame 都继承自 BaseLocalGame&lt;EftGamePlayerOwner&gt;，所以一次强转就能同时兼容
        /// 装了 Fika（CoopGame）与纯本地（LocalGame）两种环境。
        /// </summary>
        public static IEnumerator ExfilNow(float waitForAvailableSeconds = 60f)
        {
            var waitTime = new WaitForSeconds(1f);
            var gameLoop = GameLoop.Instance;

            while (!gameLoop.IsVaildGameWorld)
            {
                yield return waitTime;
            }

            var gameWorld = Singleton<GameWorld>.Instance;
            if (gameWorld?.ExfiltrationController == null)
            {
                McsBenchmarkLog.Error("找不到 ExfiltrationController，无法撤离");
                yield break;
            }

            var deadline = Time.realtimeSinceStartup + waitForAvailableSeconds;
            var candidates = CollectAvailableExfilPoints();
            while (candidates.Count == 0)
            {
                if (Time.realtimeSinceStartup > deadline)
                {
                    McsBenchmarkLog.Error("等待可用撤离点超时，无法撤离");
                    yield break;
                }

                yield return waitTime;
                candidates = CollectAvailableExfilPoints();
            }

            var exfilData = candidates[UnityEngine.Random.Range(0, candidates.Count)];
            var exfilPoint = exfilData.ExfiltrationPoint;
            McsBenchmarkLog.Info($"随机选择撤离点：{exfilPoint.Settings.Name}（共 {candidates.Count} 个可用）");

            var mainPlayer = gameLoop.MyPlayer;
            if (mainPlayer == null)
            {
                McsBenchmarkLog.Error("找不到本地玩家，无法撤离");
                yield break;
            }

            if (Singleton<AbstractGame>.Instantiated && Singleton<AbstractGame>.Instance is BaseLocalGame<EftGamePlayerOwner> baseLocalGame)
            {
                // —— Fika 在场时**按 Fika 自己的撤离语义收尾**（与 F8 同款） ——
                string fikaReason = null;
                if (FikaBenchmarkAdapter.IsFikaInstalled
                    && TryStopRaidWithFikaSemantics(mainPlayer, exfilPoint.Settings.Name, "撤离", out fikaReason))
                {
                    McsBenchmarkLog.Info("已按 Fika 的撤离语义结束战局（与 F8 同款：`CoopHandler.ProcessQuitting` 的 "
                                       + "`LocalGameInstance.Stop(profileId, ExitStatus, ExitLocation, 0)`）");
                    yield break;
                }

                if (FikaBenchmarkAdapter.IsFikaInstalled)
                {
                    McsBenchmarkLog.Warning($"Fika 撤离语义不可用（{fikaReason}），退回通用撤离：`ExitStatus.Survived`");
                }

                baseLocalGame.Stop(mainPlayer.ProfileId, ExitStatus.Survived, exfilPoint.Settings.Name);
            }
            else
            {
                exfilPoint.OnStartExtraction?.Invoke(exfilPoint, mainPlayer);
            }
        }

        /// <summary>
        /// 用 **Fika 自己的收尾语义**结束战局 —— 也就是 F8 那一套。**撤离与过境共用**它。
        ///
        /// F8 走 `CoopHandler.ProcessQuitting()`（`Fika.Core/Main/Components/CoopHandler.cs:241-297`），核心就两句：
        ///     var exitLocation = MyPlayer.ActiveHealthController.IsAlive ? fikaGame.ExitLocation : null;
        ///     fikaGame.Stop(MyPlayer.ProfileId, fikaGame.ExitStatus, exitLocation, 0);
        /// 这里**复刻**它 —— `ProcessQuitting` 是 private 且靠 `ExtractKey.IsDown()` 自门控，调不动。
        ///（`BaseLocalGame.Stop(profileId, exitStatus, exitName, delay = 0f)` 只有一个带默认 delay 的重载，
        /// 所以这里的三参调用就是 F8 那四参调用 delay=0。）
        ///
        /// 为什么不能一律写死 `ExitStatus.Survived`：Fika 的战局收尾按它自己的
        /// `ExitStatus` / `ExitLocation` 记账。**过境**时的收尾状态是 `Transit`、`ExitLocation` 是目的地，
        /// 写死 `Survived` 会把"过境"记成"撤离"（下一局就直接回主界面了）。
        ///
        /// ⚠️ **过境必须也走这一步**：直连 `TransitPoint.method_7` 只是把
        /// `transitionStatus / ExitStatus / ExitLocation` 设成"要过境"，
        /// **它自己不会结束战局** —— 实测发起后 13.4 秒战局仍在跑（移动观测照常打印），
        /// 是玩家手按 F8 才结束的（日志紧跟着 `[CoopHandler] F8 pressed, attempting to extract!`
        /// + `[Fika.Core] [ReInitAfterTransit]: Restarting LoadingScreenUI`）。所以过境也要在这里补一刀。
        ///
        /// 基准是**单机主机**（没有对端），所以 Fika 主机分支里那道 `peers > 0 拒绝撤离` 的闸门不会命中。
        /// </summary>
        /// <param name="fallbackExitLocation">
        /// `ExitLocation` 为空时的兜底（撤离用挑中的撤离点名；**过境用目的地**，绝不能传 null）。
        /// </param>
        /// <param name="contextLabel">只用于日志，形如"撤离"/"过境"。</param>
        public static bool TryStopRaidWithFikaSemantics(
            Player mainPlayer, string fallbackExitLocation, string contextLabel, out string reason)
        {
            reason = null;

            try
            {
                var abstractGame = Singleton<AbstractGame>.Instance;
                if (abstractGame is not BaseLocalGame<EftGamePlayerOwner> localGame)
                {
                    reason = "当前 AbstractGame 不是 BaseLocalGame";
                    return false;
                }

                var gameType = abstractGame.GetType();
                var exitStatusProperty = AccessTools.Property(gameType, "ExitStatus");
                if (exitStatusProperty == null)
                {
                    reason = $"在 {gameType.Name} 上取不到 ExitStatus 属性";
                    return false;
                }

                var exitStatus = (ExitStatus)exitStatusProperty.GetValue(abstractGame);
                var exitLocation = AccessTools.Property(gameType, "ExitLocation")?.GetValue(abstractGame) as string;
                if (string.IsNullOrEmpty(exitLocation))
                {
                    // 没过境 / 没走到撤离点时 ExitLocation 可能为空 —— 用调用方给的兜底值
                    exitLocation = fallbackExitLocation;
                }

                McsBenchmarkLog.Info($"Fika {contextLabel}语义（与 F8 同款）：ExitStatus={exitStatus}，"
                                   + $"ExitLocation={exitLocation ?? "<null>"}");
                localGame.Stop(mainPlayer.ProfileId, exitStatus, exitLocation);
                return true;
            }
            catch (Exception exception)
            {
                reason = exception.GetType().Name + "：" + exception.Message;
                return false;
            }
        }

        private static List<ExfilData> CollectAvailableExfilPoints()
        {
            var candidates = new List<ExfilData>();
            foreach (var exfilData in GameLoop.Instance.GetDatas<ExfilData, ExfilDataMgr>())
            {
                var exfilPoint = exfilData?.ExfiltrationPoint;
                if (exfilPoint == null || !exfilPoint.isActiveAndEnabled)
                {
                    continue;
                }

                if (exfilPoint.Status == EExfiltrationStatus.NotPresent)
                {
                    continue;
                }

                candidates.Add(exfilData);
            }

            return candidates;
        }

        /// <summary>
        /// 阶段 7：过境目的地该写哪个字符串。
        ///
        /// ⚠️ **必须是 `LocationSettings.Location.Id`，也就是可读名（`"RezervBase"`）**：
        ///   · 游戏解析目的地走 `TarkovApplication.TryGetLocationById(id)` =
        ///     `locations.Values.SingleOrDefault(x => x.Id == id)`（`TarkovApplication.cs:2254-2260`）；
        ///     解析失败会走 `else { MainMenu(null) }`（`:1198-1201`）⇒ **直接回主界面，根本不过境**。
        ///   · 权威取值见 `LocationSettings.Location.AvailableMaps`（`LocationSettings.cs:103-107`）：
        ///     `"Woods" / "bigmap" / "Interchange" / "RezervBase" / "Lighthouse" / "TarkovStreets" …`；
        ///   · 本机数据库里的过境点数据也证实了 —— `locations/rezervbase/base.json` 的 18/19/20 号点写的是
        ///     `"bigmap" / "Woods" / "Lighthouse"`。
        ///
        /// ⚠️ **不要用 `locations` 字典的键**：这台机器上它是**原始 24 位 id**
        ///（`entry.Key == "5704e5fad2720bc05b8b4567"`，而 `entry.Value.Id == "RezervBase"`）。
        /// 之前就是错取了键，于是过境目的地变成 24 位 id：`TryGetLocationById` 解析不到 ⇒ 回主界面；
        /// 顺带把过境点提示里的目的地名也变成了一串原始 id（本地化查表失败，见 `locales/global/ch.json` 里
        /// 的 `"RezervBase": "储备站"`）。
        /// </summary>
        public static string ResolveBenchmarkLocationString()
        {
            try
            {
                var locations = GameLoop.Instance?.Session?.LocationSettings?.locations;
                if (locations != null)
                {
                    foreach (var entry in locations)
                    {
                        if (entry.Value != null
                            && string.Equals(entry.Value.Id, BenchmarkLocationId, StringComparison.OrdinalIgnoreCase))
                        {
                            return entry.Value.Id;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // 取不到会话就退回 EFT 内部 Id
            }

            return BenchmarkLocationId;
        }

        /// <summary>
        /// 按地图 Id 找 Location。
        /// 注意：SPT 的 locations 字典键是小写文件夹名（如 "rezervbase"），不是 Id（"RezervBase"），
        /// 所以必须遍历 Values 比对 Id，不能直接按 Id 取键。比对忽略大小写，避免大小写差异再次踩坑。
        /// </summary>
        private static LocationSettings.Location FindLocationById(Dictionary<string, LocationSettings.Location> locations, string locationId)
        {
            foreach (var location in locations.Values)
            {
                if (location != null && string.Equals(location.Id, locationId, StringComparison.OrdinalIgnoreCase))
                {
                    return location;
                }
            }

            return null;
        }

        private static string DescribeLocations(Dictionary<string, LocationSettings.Location> locations, int count)
        {
            var parts = new List<string>();
            foreach (var kvp in locations)
            {
                if (parts.Count >= count)
                {
                    break;
                }

                parts.Add($"{kvp.Key}->{kvp.Value?.Id}");
            }

            return string.Join(", ", parts);
        }
    }
}
