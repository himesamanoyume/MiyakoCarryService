using BepInEx.Configuration;
using UnityEngine;

namespace MiyakoCarryService.Client.Utils
{
    public static class KeyInput
    {
#if DEBUG
        private const string CommandSlot = "Himesamanoyume.CommandBinding.v1";
        private static KeyboardShortcut? _published;
        internal static void ClearCommandBinding()
        {
            if (_published.HasValue)
            {
                System.AppDomain.CurrentDomain.SetData(CommandSlot, null);
            }

            _published = null;
        }
#endif
        internal static bool CommandDown(KeyboardShortcut key)
        {
#if DEBUG
            if (!_published.HasValue || !_published.Value.Equals(key))
            {
                _published = key;
                System.AppDomain.CurrentDomain.SetData(CommandSlot, key);
            }
            if (key.MainKey != KeyCode.None && System.AppDomain.CurrentDomain.GetData("Himesamanoyume.CommandSample.v1")
                is System.Func<int, bool, bool> sample && sample((int)key.MainKey, true))
            {
                foreach (var modifier in key.Modifiers)
                {
                    if (!sample((int)modifier, false))
                    {
                        return false;
                    }
                }

                return true;
            }
#endif
            return BetterIsDown(key);
        }

        public static bool BetterIsPressed(KeyboardShortcut key)
        {
            if (!Input.GetKey(key.MainKey))
            {
                return false;
            }

            foreach (var modifier in key.Modifiers)
            {
                if (!Input.GetKey(modifier))
                {
                    return false;
                }
            }
            return true;
        }

        public static bool BetterIsDown(KeyboardShortcut key)
        {
            if (!Input.GetKeyDown(key.MainKey))
            {
                return false;
            }

            foreach (var modifier in key.Modifiers)
            {
                if (!Input.GetKey(modifier))
                {
                    return false;
                }
            }

            return true;
        }

        public static bool KeyDown(KeyboardShortcut key, ConfigEntry<bool> configEntry)
        {
            var isDown = BetterIsDown(key);
            if (isDown)
            {
                configEntry.Value = !configEntry.Value;
            }
            return isDown;
        }
    }
}
