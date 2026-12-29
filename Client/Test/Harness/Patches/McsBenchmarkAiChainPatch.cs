#if DEBUG
using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using MiyakoCarryService.Client.Test.Harness;
using SPT.Reflection.Patching;

namespace MiyakoCarryService.Client.Test.Harness.Patches
{
    /// <summary>
    /// 补丁目标的解析工具。解析失败一律**抛异常**，由 <c>McsBenchmarkBootstrap.Install()</c> 逐条 try/catch
    /// 记 Warning 跳过 —— 绝不让"混淆名变了/类型没了"影响基准测试本身。
    /// </summary>
    internal static class McsBenchmarkPatchTargets
    {
        public static MethodBase Require(Type declaringType, string methodName)
        {
            if (declaringType == null)
            {
                throw new ArgumentNullException(nameof(declaringType));
            }

            var method = AccessTools.Method(declaringType, methodName);
            if (method == null)
            {
                throw new MissingMethodException(declaringType.FullName + "." + methodName + " 解析失败（混淆名或版本变化）");
            }

            return method;
        }

        public static MethodBase RequireByTypeName(string typeName, string methodName)
        {
            var type = AccessTools.TypeByName(typeName);
            if (type == null)
            {
                throw new TypeLoadException("类型解析失败：" + typeName);
            }

            return Require(type, methodName);
        }

        /// <summary>
        /// 从任意实例解析 BotOwner：先看当前 tick 上下文（主 tick 内的调用由 UpdateManual 的 Prefix 维护），
        /// 再按候选字段名反射（不在主 tick 内的 AI 节点链走这里）。取不到返回 null（记为"无归属"，仍会打堆栈）。
        /// </summary>
        public static BotOwner ResolveOwner(object instance)
        {
            var current = McsBenchmarkDiagnostics.CurrentUnit;
            if (current != null)
            {
                return current;
            }

            if (instance == null)
            {
                return null;
            }

            var candidates = new[] { "_owner", "BotOwner", "owner", "_botOwner" };
            foreach (var name in candidates)
            {
                try
                {
                    if (Traverse.Create(instance).Field(name).GetValue() is BotOwner botOwner)
                    {
                        return botOwner;
                    }
                }
                catch (Exception)
                {
                    // 该字段不存在就试下一个候选名
                }
            }

            return null;
        }
    }

    /// <summary>
    /// 主 tick：<c>BotOwner.UpdateManual</c>（BotOwner.cs:2797）。
    /// Prefix 推入当前单位（让主 tick 内的所有子调用都能归因），Postfix 弹出并计一次完成。
    /// </summary>
    internal sealed class McsBenchmarkBotOwnerUpdateManualPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotOwner), "UpdateManual");
        }

        [PatchPrefix]
        public static void Prefix(BotOwner __instance)
        {
            if (!McsBenchmarkDiagnostics.IsCapturing)
            {
                return;
            }

            McsBenchmarkDiagnostics.PushUnit(__instance);
            McsBenchmarkDiagnostics.SetUnitState(__instance, __instance.BotState);
        }

        [PatchPostfix]
        public static void Postfix(BotOwner __instance)
        {
            if (!McsBenchmarkDiagnostics.IsCapturing)
            {
                return;
            }

            McsBenchmarkDiagnostics.Count(McsDiagStage.UpdateManual, __instance);
            McsBenchmarkDiagnostics.PopUnit();
        }
    }

    /// <summary><c>BotOwner.CalcGoal</c>：Active 分支里的决策重算（受 <c>_nextGetGoalTime</c> 节流，正常不是每帧）。</summary>
    internal sealed class McsBenchmarkBotOwnerCalcGoalPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotOwner), "CalcGoal");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.CalcGoal, McsBenchmarkDiagnostics.CurrentUnit);
        }
    }

    /// <summary><c>BotOwner.SetPose</c>：姿势旋钮被调用的次数。</summary>
    internal sealed class McsBenchmarkBotOwnerSetPosePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotOwner), "SetPose");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.SetPose, McsBenchmarkDiagnostics.CurrentUnit);
        }
    }

    /// <summary><c>BotOwner.SetTargetMoveSpeed</c>：速度旋钮被调用的次数。</summary>
    internal sealed class McsBenchmarkBotOwnerSetTargetMoveSpeedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotOwner), "SetTargetMoveSpeed");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.SetTargetMoveSpeed, McsBenchmarkDiagnostics.CurrentUnit);
        }
    }

    /// <summary>
    /// 激活序列 <c>BotOwner.method_10</c>（BotOwner.cs:2714，内部 catch 静默转 ActiveFail）。
    /// Finalizer 看不到它内部的异常，所以改成"跑完看状态"：结束后仍不是 Active 就合成一条记录报出来。
    /// </summary>
    internal sealed class McsBenchmarkBotOwnerActivatePatch : ModulePatch
    {
        private static EBotState _stateBefore;

        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotOwner), "method_10");
        }

        [PatchPrefix]
        public static void Prefix(BotOwner __instance)
        {
            if (!McsBenchmarkDiagnostics.IsCapturing)
            {
                return;
            }

            _stateBefore = __instance.BotState;
        }

        [PatchPostfix]
        public static void Postfix(BotOwner __instance)
        {
            if (!McsBenchmarkDiagnostics.IsCapturing || __instance.BotState == EBotState.Active)
            {
                return;
            }

            McsBenchmarkDiagnostics.OnException(
                __instance,
                "BotOwner.method_10(结束后仍未激活)",
                new InvalidOperationException("method_10 返回后 BotState=" + __instance.BotState + "（进入前 " + _stateBefore + "）"));
        }
    }

    /// <summary>
    /// <c>BotMover.ManualUpdate</c>（BotMover.cs:452）：Prefix 计"进入"、Postfix 计"完成"。
    /// 两者不等就说明中间抛异常（内部顺序：method_19 → method_18 → method_14 → …）。
    /// </summary>
    internal sealed class McsBenchmarkBotMoverManualUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotMover), "ManualUpdate");
        }

        [PatchPrefix]
        public static void Prefix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.MoverUpdateEnter, McsBenchmarkDiagnostics.CurrentUnit);
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.MoverUpdateDone, McsBenchmarkDiagnostics.CurrentUnit);
        }
    }

    /// <summary><c>BotMover.ManualFixedUpdate</c>（:487）：物理步进。</summary>
    internal sealed class McsBenchmarkBotMoverManualFixedUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotMover), "ManualFixedUpdate");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.MoverFixedUpdate, McsBenchmarkDiagnostics.CurrentUnit);
        }
    }

    /// <summary>姿势插值 <c>BotMover.method_18</c>（:1152）：把 PoseLevel 朝 TargetPose 插。</summary>
    internal sealed class McsBenchmarkBotMoverPoseInterpolatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotMover), "method_18");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.PoseInterpolate, McsBenchmarkDiagnostics.CurrentUnit);
        }

        [PatchFinalizer]
        public static Exception Finalizer(Exception __exception, BotMover __instance)
        {
            if (__exception != null)
            {
                McsBenchmarkDiagnostics.OnException(McsBenchmarkPatchTargets.ResolveOwner(__instance), "BotMover.method_18", __exception);
            }

            return __exception;
        }
    }

    /// <summary>速度插值 <c>BotMover.method_19</c>（:1170）：把 Speed 朝 DestMoveSpeed 插，门附近强制 0.5。</summary>
    internal sealed class McsBenchmarkBotMoverSpeedInterpolatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(BotMover), "method_19");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.SpeedInterpolate, McsBenchmarkDiagnostics.CurrentUnit);
        }

        [PatchFinalizer]
        public static Exception Finalizer(Exception __exception, BotMover __instance)
        {
            if (__exception != null)
            {
                McsBenchmarkDiagnostics.OnException(McsBenchmarkPatchTargets.ResolveOwner(__instance), "BotMover.method_19", __exception);
            }

            return __exception;
        }
    }

    /// <summary>巡航数据 <c>PatrollingData.ManualUpdate</c>：护航"回位/跟随时"的实际移动源之一。</summary>
    internal sealed class McsBenchmarkPatrollingDataUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.RequireByTypeName("PatrollingData", "ManualUpdate");
        }

        [PatchPostfix]
        public static void Postfix(object __instance)
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.PatrollingDataUpdate, McsBenchmarkPatchTargets.ResolveOwner(__instance));
        }

        [PatchFinalizer]
        public static Exception Finalizer(Exception __exception, object __instance)
        {
            if (__exception != null)
            {
                McsBenchmarkDiagnostics.OnException(McsBenchmarkPatchTargets.ResolveOwner(__instance), "PatrollingData.ManualUpdate", __exception);
            }

            return __exception;
        }
    }

    /// <summary>跟随数据 <c>BotPlayerFollowData.UpdateFromNode</c>：跟随玩家/老板时的实际移动源之一。</summary>
    internal sealed class McsBenchmarkBotPlayerFollowDataUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.RequireByTypeName("BotPlayerFollowData", "UpdateFromNode");
        }

        [PatchPostfix]
        public static void Postfix(object __instance)
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.FollowDataUpdate, McsBenchmarkPatchTargets.ResolveOwner(__instance));
        }

        [PatchFinalizer]
        public static Exception Finalizer(Exception __exception, object __instance)
        {
            if (__exception != null)
            {
                McsBenchmarkDiagnostics.OnException(McsBenchmarkPatchTargets.ResolveOwner(__instance), "BotPlayerFollowData.UpdateFromNode", __exception);
            }

            return __exception;
        }
    }

    /// <summary>
    /// <c>MovementContext.SetCharacterMovementSpeed</c>（MovementContext.cs:1923）：速度写入现场，
    /// 每帧把值 Clamp 到只读的 <c>MaxSpeed</c>（:1480）—— 判定"瓶颈是写入值还是上限"的关键。
    /// </summary>
    internal sealed class McsBenchmarkCharacterMovementSpeedPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.Require(typeof(MovementContext), "SetCharacterMovementSpeed");
        }

        [PatchPostfix]
        public static void Postfix(MovementContext __instance)
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.CharacterMovementSpeed, ResolveOwnerFromContext(__instance));
        }

        [PatchFinalizer]
        public static Exception Finalizer(Exception __exception, MovementContext __instance)
        {
            if (__exception != null)
            {
                McsBenchmarkDiagnostics.OnException(ResolveOwnerFromContext(__instance), "MovementContext.SetCharacterMovementSpeed", __exception);
            }

            return __exception;
        }

        /// <summary>MovementContext._player 是 protected，只能反射取。</summary>
        private static BotOwner ResolveOwnerFromContext(MovementContext movementContext)
        {
            try
            {
                if (movementContext == null)
                {
                    return null;
                }

                var player = Traverse.Create(movementContext).Field("_player").GetValue() as Player;
                return player?.AIData?.BotOwner;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// AI 决策链容器 <c>AICoreController.Update</c>（AICoreController.cs:21，内部 catch 静默吞掉整条链）。
    /// 它不持有 BotOwner，所以只做**全局计数**：能看出"决策链到底有没有在跑"。
    /// </summary>
    internal sealed class McsBenchmarkAiCoreControllerUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod()
        {
            return McsBenchmarkPatchTargets.RequireByTypeName("AICoreController", "Update");
        }

        [PatchPostfix]
        public static void Postfix()
        {
            McsBenchmarkDiagnostics.Count(McsDiagStage.AiCoreUpdate, null);
        }
    }
}
#endif
