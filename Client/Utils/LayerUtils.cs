using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using HarmonyLib;

namespace MiyakoCarryService.Client.Utils
{
    /// <summary>
    /// 运行时按单个 BotOwner 实时增删/激活/恢复 BigBrain 自定义 Layer，绕过 BrainManager 的全局 brainNames 匹配，直接操作目标 Bot 的大脑。
    /// </summary>
    internal static class LayerUtils
    {
        private static int _currentLayerId = 15156;

        private static BrainManager _brainManager;
        private static MethodInfo _getState;
        private static MethodInfo _addLayer;
        private static MethodInfo _onBrainActivated;
        private static bool _initialized = false;

        private static readonly Dictionary<string, Dictionary<string, int>> _injectedLayers = new();
        private static readonly Dictionary<string, Dictionary<string, List<(int Index, AICoreLayer<BotLogicDecision> Layer, bool WasActive)>>> _excludedLayers = new();

        private static ConcurrentDictionary<Type, int> _customLayerMaps;

        private static void EnsureInit()
        {
            if (_initialized)
            {
                return;
            }

            _brainManager = (BrainManager)AccessTools.PropertyGetter(typeof(BrainManager), "Instance").Invoke(null, null);
            _getState = AccessTools.Method(typeof(BrainManager), "GetState", [typeof(BotOwner)]);
            _onBrainActivated = AccessTools.Method(typeof(BrainManager), "OnBrainActivated", [typeof(BotOwner)]);
            _initialized = true;
        }

        private static HashSet<string> GetBrainLayerNames(BotOwner botOwner)
        {
            var names = new HashSet<string>();
            if (botOwner == null || botOwner.Brain?.BaseBrain == null)
            {
                return names;
            }

            var dict = botOwner.Brain.BaseBrain._layers;
            foreach (var index in dict.Keys.ToList())
            {
                names.Add(dict[index].Name());
            }
            return names;
        }

        public static bool IsMcsBotPlayerInjected(BotOwner botOwner)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null || _customLayerMaps == null)
            {
                return false;
            }

            var brainLayerNames = GetBrainLayerNames(botOwner);
            var map = _injectedLayers.TryGetValue(botOwner.ProfileId, out var _map) ? _map : (_injectedLayers[botOwner.ProfileId] = new());

            var allInjected = true;
            foreach (var customLayerType in _customLayerMaps.Keys)
            {
                var layerName = customLayerType.Name;
                if (!brainLayerNames.Contains(layerName))
                {
                    map.Remove(layerName);
                    allInjected = false;
                }
            }
            return allInjected;
        }

        public static void RegisterCustomLayer(Type customLayerType, int priority)
        {
            if (_customLayerMaps == null)
            {
                _customLayerMaps = new();
            }

            _customLayerMaps.AddOrUpdate(customLayerType, priority,
                (customLayerType, oldPriority) =>
                {
                    oldPriority = priority;
                    return oldPriority;
                }
            );
        }

        public static void OnRaidEnded()
        {
            _injectedLayers.Clear();
            _excludedLayers.Clear();
        }

        public static ConcurrentDictionary<Type, int> GetCustomLayerMaps()
        {
            return _customLayerMaps;
        }

        public static bool McsAddCustomLayer(BotOwner botOwner, Type customLayerType, int priority)
        {
            if (botOwner == null || botOwner.IsDead || botOwner.Brain?.BaseBrain == null)
            {
                return false;
            }

            EnsureInit();

            var layerName = customLayerType.Name;
            var map = _injectedLayers.TryGetValue(botOwner.ProfileId, out var _map) ? _map : (_injectedLayers[botOwner.ProfileId] = new());
            if (map.ContainsKey(layerName))
            {
                if (GetBrainLayerNames(botOwner).Contains(layerName))
                {
                    return false;
                }
                map.Remove(layerName);
            }

            try
            {
                var state = _getState.Invoke(_brainManager, [botOwner]);
                if (state == null)
                {
                    // 5.0 的护航生成时大脑可能尚未登记到 BigBrain，主动补一次激活登记
                    if (_onBrainActivated != null)
                    {
                        try
                        {
                            _onBrainActivated.Invoke(_brainManager, [botOwner]);
                        }
                        catch (Exception e)
                        {
                            McsLogger.LogError(e);
                        }
                        state = _getState.Invoke(_brainManager, [botOwner]);
                    }
                }
                if (state == null)
                {
                    McsLogger.LogWarning($"LayerUtils.McsAddCustomLayer state still null for {botOwner.ProfileId} brain={botOwner.Brain.BaseBrain.ShortName()} layers=[{string.Join(",", GetBrainLayerNames(botOwner))}] active=[{botOwner.Brain.ActiveLayerName()}]");
                    return false;
                }

                _addLayer ??= AccessTools.Method(state.GetType(), "AddLayer", [typeof(BrainManager.LayerInfo)]);
                if (_addLayer == null)
                {
                    McsLogger.LogError($"LayerUtils.McsAddCustomLayer AddLayer missing on {state.GetType().FullName}");
                    return false;
                }

                var layerId = _currentLayerId++;
                _addLayer.Invoke(state, [new BrainManager.LayerInfo(customLayerType, [botOwner.Brain.BaseBrain.ShortName()], priority, layerId)]);

                map[layerName] = layerId;
                return true;
            }
            catch (Exception e)
            {
                McsLogger.LogError(e);
                return false;
            }
        }

        public static bool McsRemoveLayer(BotOwner botOwner, string layerName)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null)
            {
                return false;
            }

            var baseBrain = botOwner.Brain.BaseBrain;
            var dict = baseBrain._layers;
            var removed = false;
            var excluded = _excludedLayers.TryGetValue(botOwner.ProfileId, out var em) ? em : (_excludedLayers[botOwner.ProfileId] = new());
            var cachedList = excluded.TryGetValue(layerName, out var existing) ? existing : (excluded[layerName] = new());

            // BigBrain 2.0：同名的层可能不止一个，需要全部移除并记录原本是否激活
            var matchedIndexes = new List<int>();
            foreach (var index in dict.Keys.ToList())
            {
                if (dict[index].Name() == layerName)
                {
                    matchedIndexes.Add(index);
                }
            }

            foreach (var index in matchedIndexes)
            {
                var layer = dict[index];
                var wasActive = baseBrain.IsLayerActive(layer);
                baseBrain.DeactivateLayer(index);
                cachedList.Add((index, layer, wasActive));
                dict.Remove(index);
            }

            if (matchedIndexes.Count > 0)
            {
                removed = true;
                if (_injectedLayers.TryGetValue(botOwner.ProfileId, out var im))
                {
                    im.Remove(layerName);
                }
            }
            else if (cachedList.Count == 0)
            {
                excluded.Remove(layerName);
            }
            return removed;
        }

        public static void McsRemoveLayers(BotOwner botOwner, IEnumerable<string> layerNames)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null || layerNames == null)
            {
                return;
            }

            foreach (var layerName in layerNames)
            {
                McsRemoveLayer(botOwner, layerName);
            }
        }

        public static bool McsRestoreLayer(BotOwner botOwner, string layerName)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null)
            {
                return false;
            }

            if (!_excludedLayers.TryGetValue(botOwner.ProfileId, out var excluded) || !excluded.TryGetValue(layerName, out var cachedList) || cachedList.Count == 0)
            {
                return false;
            }

            var baseBrain = botOwner.Brain.BaseBrain;
            var restored = new List<(int Index, AICoreLayer<BotLogicDecision> Layer, bool WasActive)>();
            foreach (var cached in cachedList)
            {
                if (baseBrain._layers.ContainsKey(cached.Index))
                {
                    continue;
                }

                if (!baseBrain.TryAddLayer(cached.Index, cached.Layer, cached.WasActive))
                {
                    continue;
                }

                restored.Add(cached);
                var map = _injectedLayers.TryGetValue(botOwner.ProfileId, out var m) ? m : (_injectedLayers[botOwner.ProfileId] = new());
                map[layerName] = cached.Index;
            }

            if (restored.Count == 0)
            {
                return false;
            }

            foreach (var cached in restored)
            {
                cachedList.Remove(cached);
            }

            if (cachedList.Count == 0)
            {
                excluded.Remove(layerName);
            }

            return true;
        }

        public static void McsRestoreLayers(BotOwner botOwner, IEnumerable<string> layerNames)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null || layerNames == null)
            {
                return;
            }

            foreach (var layerName in layerNames)
            {
                McsRestoreLayer(botOwner, layerName);
            }
        }

        public static void McsRemoveNonKeepLayers(BotOwner botOwner, IEnumerable<string> explicitKeepLayerNames)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null)
            {
                return;
            }

            var keepNames = new HashSet<string>(explicitKeepLayerNames ?? Array.Empty<string>());
            if (_customLayerMaps != null)
            {
                foreach (var customLayerType in _customLayerMaps.Keys)
                {
                    keepNames.Add(customLayerType.Name);
                }
            }

            foreach (var layerName in GetBrainLayerNames(botOwner))
            {
                if (keepNames.Contains(layerName))
                {
                    continue;
                }
                McsRemoveLayer(botOwner, layerName);
            }
        }

        public static void McsRestoreAllExcludedLayers(BotOwner botOwner)
        {
            if (botOwner == null || botOwner.Brain?.BaseBrain == null)
            {
                return;
            }

            if (!_excludedLayers.TryGetValue(botOwner.ProfileId, out var excluded))
            {
                return;
            }

            foreach (var layerName in excluded.Keys.ToList())
            {
                McsRestoreLayer(botOwner, layerName);
            }
        }

        public static bool McsHasLayer(BotOwner botOwner, string layerName)
        {
            return botOwner != null && GetBrainLayerNames(botOwner).Contains(layerName);
        }
    }
}