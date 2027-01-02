
using System;
using System.Collections.Generic;
using Comfort.Common;
using CommonAssets.Scripts.Cutscenes;
using EFT;
using EFT.Interactive;
using MiyakoCarryService.Client.Datas;
using System.Linq;
using Il2CppInterop.Runtime.Attributes;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Utils;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class ExfilDataMgr : GameWorldDataMgr
    {
        public ExfilDataMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        private readonly List<FinallExitZone> _finalExitZones = new();

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            LoadData(LoadExfiltrationPoints);
        }

        public override void OnRaidEnded()
        {
            base.OnRaidEnded();
            InteropRegistry<FinallExitZone>.Clear();
        }

#if DEBUG
        [HideFromIl2Cpp]
        private static void ReviewExits(Player player, ExfiltrationPoint[] offered, ExfiltrationPoint[] registered)
        {
            if (registered == null || !TarkovApplication.Exist(out var app) || app.CurrentRaidSettings?.SelectedLocation is not { } map
                || map.Id != player.Location || map.exits == null)
            {
                return;
            }

            var entry = player.Profile.Info.EntryPoint?.ToLowerInvariant();
            ExfiltrationPoint[] scene = null;
            foreach (var row in map.exits)
            {
                if (row == null || string.IsNullOrEmpty(row.Name))
                {
                    continue;
                }

                var selected = offered?.FirstOrDefault(x => x != null && x.Settings?.Name == row.Name);
                if (selected != null && selected.Status != EExfiltrationStatus.NotPresent)
                {
                    continue;
                }

                var live = registered.Where(x => x != null && x.Settings?.Name == row.Name).ToArray();
                var point = live.Length == 1 ? live[0] : null;
                var matches = !string.IsNullOrEmpty(entry) && point?.EligibleEntryPoints?.Contains(entry) == true;
                var reason = selected != null ? "NotPresent" : ExfilData.MissingExit(live.Length, matches, point?.Settings.Chance ?? 0f);
                if (live.Length == 0 && selected == null)
                {
                    scene ??= LocationScene.GetAllObjects<ExfiltrationPoint>(true).Where(p => p != null
                        && (p.TryCast<SharedExfiltrationPoint>() != null || p.TryCast<ScavExfiltrationPoint>() == null
                            && p.TryCast<EFT.Interactive.SecretExfiltrations.SecretExfiltrationPoint>() == null)).ToArray();
                    var exact = scene.Where(p => p.Settings?.Name == row.Name).ToArray();
                    var spelling = scene.Count(p => p.Settings?.Name != row.Name && string.Equals(p.Settings?.Name?.Trim(), row.Name.Trim(), System.StringComparison.OrdinalIgnoreCase));
                    reason += $" scene={exact.Length} active={exact.Count(p => p.isActiveAndEnabled)} spelling={spelling}";
                }
                McsLogger.LogDebug($"[Nav] exit={row.Name} entry={entry} registered={live.Length} chance={point?.Settings.Chance} reason={reason}");
            }
        }
#endif

        private void LoadExfiltrationPoints()
        {
            Singleton<GameWorld>.Instance.AllPlayersEverExisted.ExecuteForEach(new Action<Player>((Player player) =>
            {
                if (!player.IsYourPlayer)
                {
                    return;
                }

                var exfiltrationController = Singleton<GameWorld>.Instance.ExfiltrationController;
                if (player.Profile.Side != EPlayerSide.Savage)
                {
                    ExfiltrationPoint[] offered = exfiltrationController.EligiblePoints(player.Profile);
#if DEBUG
                    try
                    {
                        ReviewExits(player, offered, exfiltrationController.ExfiltrationPoints);
                    }
                    catch (System.Exception e) { McsLogger.LogDebug($"[Nav] exit review: {e.Message}"); }
#endif
                    foreach (var exfiltrationPoint in offered ?? System.Array.Empty<ExfiltrationPoint>())
                    {
                        var data = exfiltrationPoint.GetData();
                        if (data != null)
                        {
                            _datas.Add(data);
                        }
                    }
                }
                else
                {
                    var mask = exfiltrationController.GetScavExfiltrationMask(player.Profile.Id);
                    var registered = exfiltrationController.ScavExfiltrationPoints;
                    for (int i = 0; registered != null && i < registered.Length && i < 31; i++)
                    {
                        var scavExfiltrationPoint = registered[i];
                        if (scavExfiltrationPoint == null)
                        {
                            continue;
                        }
#if DEBUG
                        if ((mask & (1 << i)) == 0)
                        {
                            var reason = scavExfiltrationPoint.EligibleIds?.Contains(player.ProfileId) == true ? "otherEntryPoint" : "notAssigned";
                            McsLogger.LogDebug($"[Nav] scavExit={scavExfiltrationPoint.Settings?.Name} reason={reason}");
                        }
#endif
                        if ((mask & (1 << i)) != 0)
                        {
                            var data = scavExfiltrationPoint.GetData();
                            if (data != null)
                            {
                                _datas.Add(data);
                            }
                        }
                    }
                }

                var secretExfiltrationPoints = exfiltrationController.SecretEligiblePoints();
                if (secretExfiltrationPoints != null)
                {
                    for (int i = 0; i < secretExfiltrationPoints.Length; i++)
                    {
                        var secretExfiltrationPoint = secretExfiltrationPoints[i];
                        if (secretExfiltrationPoint != null)
                        {
                            var data = secretExfiltrationPoint.GetData();
                            if (data != null)
                            {
                                _datas.Add(data);
                            }
                        }
                    }
                }

                InteropRegistry<FinallExitZone>.CopyTo(_finalExitZones);
                foreach (var finalExitZone in _finalExitZones)
                {
                    if (finalExitZone == null)
                    {
                        continue;
                    }

                    var data = finalExitZone.GetData();
                    if (data != null)
                    {
                        _datas.Add(data);
                    }
                }
            }));
        }
    }
}