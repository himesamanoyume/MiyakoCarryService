using System;
using System.Reflection;
using EFT;

namespace MiyakoCarryService.Client.Utils
{
    internal static class SAINUtils
    {
        private static MethodInfo _getBot;
        private static PropertyInfo _botOwner;
        private static PropertyInfo _layer;
        private static object _none;
        private static PropertyInfo _talk;
        private static MethodInfo _say;
        private static PropertyInfo _preset;
        private static PropertyInfo _settings;
        private static FieldInfo _talkSettings;
        private static FieldInfo _disabled;
        private static bool _warned;

        internal static void Bind(Assembly assembly)
        {
            Clear();
            try
            {
                var bot = assembly.GetType("SAIN.Components.BotComponent", true);
                var enabled = assembly.GetType("SAIN.SAINEnableClass", true);
                _getBot = enabled.GetMethod("GetSAIN", BindingFlags.Public | BindingFlags.Static,
                    null, [typeof(IPlayer), bot.MakeByRefType()], null);
                _botOwner = bot.GetProperty("BotOwner");
                if (_getBot?.ReturnType != typeof(bool) || !_getBot.GetParameters()[1].IsOut || _botOwner?.PropertyType != typeof(BotOwner))
                {
                    throw new MissingMemberException(enabled.FullName, "GetSAIN(IPlayer, out BotComponent)");
                }

                var layer = bot.GetProperty("ActiveLayer");
                if (layer?.CanWrite == true && layer.CanRead && layer.PropertyType.IsEnum && Enum.IsDefined(layer.PropertyType, "None"))
                {
                    _none = Enum.Parse(layer.PropertyType, "None");
                    _layer = layer;
                }
                else
                {
                    McsLogger.LogWarning("[SAIN] 未找到 ActiveLayer，跳过护航换层同步");
                }

                _preset = assembly.GetType("SAIN.SAINPlugin", true).GetProperty("LoadedPreset", BindingFlags.Static | BindingFlags.Public);
                _settings = _preset?.PropertyType.GetProperty("GlobalSettings");
                _talkSettings = _settings?.PropertyType.GetField("Talk");
                _disabled = _talkSettings?.FieldType.GetField("DisableBotTalkPatching");
                _talk = bot.GetProperty("Talk");
                var say = _talk?.PropertyType.GetMethod("Say", [typeof(EPhraseTrigger), typeof(ETagStatus?), typeof(bool), typeof(bool)]);
                if (_disabled?.FieldType == typeof(bool) && say?.ReturnType == typeof(bool) && !say.IsStatic)
                {
                    _say = say;
                }
                else
                {
                    McsLogger.LogWarning("[SAIN] 未找到语音队列或预设开关，沿用 BotTalk");
                }
            }
            catch (Exception exception)
            {
                Warn(exception);
            }
        }

        private static object Find(BotOwner owner)
        {
            if (owner == null || owner.Pointer == IntPtr.Zero)
            {
                return null;
            }

            IPlayer player = owner;
            object[] args = [player, null];
            if (_getBot.Invoke(null, args) is not true || args[1] == null)
            {
                return null;
            }

            var registered = (BotOwner)_botOwner.GetValue(args[1]);
            return registered != null && registered.Pointer == owner.Pointer ? args[1] : null;
        }

        // SAIN 的 MovePlayer 前缀读取 SAINLayersActive。移除旧层后通过 ActiveLayer 让它在下次更新释放移动控制。
        internal static void ReleaseLayer(BotOwner owner)
        {
            if (_layer == null)
            {
                return;
            }

            try
            {
                var bot = Find(owner);
                if (bot != null && !_none.Equals(_layer.GetValue(bot)))
                {
                    _layer.SetValue(bot, _none);
                }
            }
            catch (Exception exception)
            {
                Warn(exception);
            }
        }

        internal static bool TrySay(Player player, EPhraseTrigger phrase)
        {
            if (_say == null || player == null)
            {
                return false;
            }

            try
            {
                var preset = _preset.GetValue(null);
                if (preset == null || _settings.GetValue(preset) is not { } settings || _talkSettings.GetValue(settings) is not { } options
                    || _disabled.GetValue(options) is not false)
                {
                    return false;
                }

                var bot = Find(player.AIData?.BotOwner);
                if (bot == null || _talk.GetValue(bot) is not { } talk)
                {
                    return false;
                }
                // 交给 SAIN 后尊重它的冷却、距离与静音判断，不从原版队列重复发声。
                _say.Invoke(talk, [phrase, null, false, false]);
                return true;
            }
            catch (Exception exception)
            {
                Warn(exception);
                return false;
            }
        }

        private static void Warn(Exception e)
        {
            if (!_warned)
            {
                McsLogger.LogWarning($"[SAIN] 护航兼容接口调用失败：{e.GetBaseException().Message}");
            }

            _warned = true;
        }

        internal static void Clear()
        {
            _getBot = _say = null;
            _botOwner = _layer = _talk = _preset = _settings = null;
            _talkSettings = _disabled = null;
            _none = null;
            _warned = false;
        }
    }
}
