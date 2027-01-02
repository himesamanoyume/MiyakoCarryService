using System;
using System.Collections.Generic;
using EFT;
using EFT.UI;

namespace MiyakoCarryService.Client.Utils;

// 两个插件可以独立安装。跨程序集只共享游戏类型和 BCL 容器，不保存插件实例或回调注册表。
internal static class InteractionMenu
{
    private const string Slot = "Himesamanoyume.InteractionMenu.v1";
    private const string Source = "command";
    private const string World = "world", Display = "display";
    private static Dictionary<string, AvailableInteractionState> Layers(GamePlayerOwner owner, bool create = false)
    {
        var domain = AppDomain.CurrentDomain;
        if (domain.GetData(Slot) is Tuple<GamePlayerOwner, Dictionary<string, AvailableInteractionState>> shared
            && Same(shared.Item1, owner))
        {
            return shared.Item2;
        }

        if (!create)
        {
            return null;
        }

        var layers = new Dictionary<string, AvailableInteractionState> { [World] = owner.AvailableInteractionState.Value };
        domain.SetData(Slot, Tuple.Create(owner, layers));
        return layers;
    }

    private static bool Same(object a, object b) => ReferenceEquals(a, b)
        || a is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase left
        && b is Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase right && left.Pointer == right.Pointer;

    // IL2CPP 的泛型绑定不能 detour。中间态不进入面板，生产点结束后再一次性发布。
    internal static bool Visible(GamePlayerOwner owner, AvailableInteractionState state)
    {
        if (_owner == null || !Same(owner, _owner))
        {
            return true;
        }

        var layers = Layers(owner);
        return layers == null || !layers.TryGetValue(Display, out var shown) || Same(state, shown);
    }

    internal static void Refresh(GamePlayerOwner owner = null)
    {
        if (_owner == null || owner != null && !Same(owner, _owner))
        {
            return;
        }

        var binding = _owner.AvailableInteractionState;
        var current = binding.Value;
        var next = current;
        Incoming(binding, ref next);
        if (!Same(current, next))
        {
            binding.Value = next;
        }
    }

    private static bool Contains(AvailableInteractionState state, InteractionAction action)
    {
        if (action == null || state?.Actions == null)
        {
            return false;
        }

        for (var i = 0; i < state.Actions.Count; ++i)
        {
            if (Same(state.Actions[i], action))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsWorld(GamePlayerOwner owner, InteractionAction action)
    {
        var layers = Layers(owner);
        return Contains(layers == null ? owner.AvailableInteractionState.Value : layers[World], action);
    }

    private static GamePlayerOwner _owner;
    internal static void Replace(GamePlayerOwner owner, AvailableInteractionState rows, InteractionAction preferred = null)
    {
        if (!Same(owner, _owner))
        {
            Remove();
        }

        if (owner == null || rows?.Actions == null || rows.Actions.Count == 0)
        {
            Remove();
            return;
        }
        _owner = owner;
        var layers = Layers(owner, true);
        layers[Source] = rows;
        Publish(owner, layers, preferred);
    }

    internal static void Remove()
    {
        var owner = _owner;
        _owner = null;
        if (ReferenceEquals(owner, null))
        {
            return;
        }

        var layers = Layers(owner);
        if (layers == null || !layers.Remove(Source))
        {
            return;
        }

        var last = !layers.ContainsKey("remote") && !layers.ContainsKey("command");
        if (last)
        {
            AppDomain.CurrentDomain.SetData(Slot, null);
        }

        if (owner != null)
        {
            Publish(owner, layers, null, last);
        }
    }

    private static void Publish(GamePlayerOwner owner, Dictionary<string, AvailableInteractionState> layers,
        InteractionAction preferred, bool last = false)
    {
        var current = owner.AvailableInteractionState.Value;
        if (layers.TryGetValue(Display, out var shown) && !Same(shown, current))
        {
            layers[World] = current;
        }

        var next = Compose(layers, preferred, last);
        if (!Same(current, next))
        {
            owner.AvailableInteractionState.Value = next;
        }
    }

    // 两个插件按任意顺序观察，已合成状态不再发布。
    internal static void Incoming(object binding, ref AvailableInteractionState value)
    {
        var owner = _owner;
        if (owner == null || !Same(binding, owner.AvailableInteractionState))
        {
            return;
        }

        var layers = Layers(owner);
        if (layers == null || !layers.TryGetValue(Display, out var shown) || Same(value, shown))
        {
            return;
        }

        if (Same(layers[World], value) && value == null)
        {
            value = shown;
            return;
        }
        layers[World] = value;
        value = Compose(layers, null, false);
    }

    private static AvailableInteractionState Compose(Dictionary<string, AvailableInteractionState> layers,
        InteractionAction preferred, bool last)
    {
        var world = layers[World];
        layers.TryGetValue(Display, out var shown);
        var selection = preferred ?? (shown ?? world)?.SelectedAction;
        if (last)
        {
            if (Contains(world, selection) && !selection.Disabled)
            {
                world.SelectedAction = selection;
            }
            else if (world != null && (!Contains(world, world.SelectedAction) || world.SelectedAction.Disabled))
            {
                world.InitSelected();
            }

            return world;
        }
        var result = new AvailableInteractionState { Actions = new(), Error = world?.Error };
        void Append(AvailableInteractionState source)
        {
            if (source?.Actions == null)
            {
                return;
            }

            for (var i = 0; i < source.Actions.Count; ++i)
            {
                var row = source.Actions[i];
                if (row != null && !Contains(result, row))
                {
                    result.Actions.Add(row);
                }
            }
        }
        Append(world);
        if (layers.TryGetValue("remote", out var remote))
        {
            Append(remote);
        }

        if (layers.TryGetValue("command", out var command))
        {
            Append(command);
            result.CurrentActionChanged = command.CurrentActionChanged;
        }
        if (Contains(result, selection) && !selection.Disabled)
        {
            result.SelectedAction = selection;
        }
        else
        {
            result.InitSelected();
        }

        layers[Display] = result;
        return result;
    }
}
