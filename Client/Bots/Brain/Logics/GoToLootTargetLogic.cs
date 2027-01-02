
using System;
using System.Threading.Tasks;
using Comfort.Common;
using DrakiaXYZ.BigBrain.Brains;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Extensions;
using MiyakoCarryService.Client.Extensions.ToIl2Cpp;
using MiyakoCarryService.Client.Models;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Bots.Brain.Logics
{
    public class GoToLootTargetLogic : McsBotBaseLogic
    {
        private readonly GoToSomePoint _baseLogic;
        private float _nextCheck;
        private bool _sprint;

        public GoToLootTargetLogic(BotOwner botOwner) : base(botOwner)
        {
            _baseLogic = new(botOwner);
        }

        public override void Start()
        {
            base.Start();
            _nextCheck = 0f;
            _sprint = false;
            var state = BotOwner.GetMcsBotPlayerData();
            if (state?.LootingTarget == null || state.IsLooting)
            {
                return;
            }

            state.IsLooting = true;
            BotOwner.TalkMsg(new McsMsg { PhraseTrigger = EPhraseTrigger.GoLoot });
        }

        public override void Update(CustomLayer.ActionData data)
        {
            if (Navigation.NavGapExecutor.ControlsMovement(BotOwner))
            {
                return;
            }

            var state = BotOwner.GetMcsBotPlayerData();
            if (state == null || !state.IsLooting || state.IsTaskRunning)
            {
                return;
            }

            var now = Time.time;
            if (now >= _nextCheck)
            {
                _nextCheck = now + 0.25f;
                if (!state.KeepLootAfterContact())
                {
                    return;
                }

                if (!state.TryGetLootPosition(out var position))
                {
                    state.FinishLoot(true);
                    return;
                }

                var distance = Vector3.Distance(BotOwner.Position, position);
                _sprint = distance > 10f;
                if (distance <= 3f && !Navigation.NavGapExecutor.IsHopping(BotOwner) && !Navigation.NavGapExecutor.IsApproaching(BotOwner))
                {
                    BotOwner.StopMove();
                    BotOwner.Sprint(false, false);
                    BotOwner.SetTargetMoveSpeed(0f);
                    BotOwner.SetPose(0f);
                    BotOwner.Steering.LookToPoint(position);
                    StartLooting(state, state.LootingTarget).McsHandleExceptions();
                    return;
                }

                if (state.LootApproachStalled(BotOwner.Position, distance, now, Navigation.NavBridge.GetRemainingDistance(BotOwner, position)))
                {
                    state.FinishLoot(true);
                    return;
                }
            }

            _baseLogic.UpdateNodeByMain(null);
            BotOwner.SetTargetMoveSpeed(1f);
            BotOwner.Sprint(_sprint, false);
            BotOwner.SetPose(1f);
            BotOwner.Steering.LookToMovingDirection();
        }

        private async Task StartLooting(McsBotPlayerData state, LootData target)
        {
            using var interaction = state.BeginLootInteraction();
            var token = interaction.Token;
            try
            {
                var item = target.Item;
                BotOwner.TalkMsg(new McsMsg
                {
                    PhraseTrigger = EPhraseTrigger.OnLoot,
                    Keys = [item.Name, $"{target.Offer.Price} {target.Offer.CurrencySignal}"]
                });
                await Task.Delay(1000, token);
                if (!state.TryGetLootPosition(out _) || item.Parent == null)
                {
                    return;
                }

                var player = BotOwner.GetPlayer;
                var rootItem = item.GetRootItem();
                if (rootItem == null || rootItem.Owner == null)
                {
                    return;
                }

                var rootItemData = rootItem.GetData();
                if (rootItemData is PlayerData playerData && playerData.Player?.HealthController?.IsAlive != false)
                {
                    return;
                }

                var ownerWorldData = Singleton<GameWorld>.Instance.FindOwnerWithWorldData(rootItem.Owner.ID);
                if (ownerWorldData == null || ownerWorldData.Key == null)
                {
                    return;
                }

                var ownerTransform = ownerWorldData.Value.Transform;
                if (ownerTransform == null)
                {
                    return;
                }

                var lootableContainer = ownerTransform.GetComponent<LootableContainer>();
                var isActuallyInContainer = lootableContainer != null;

                if (isActuallyInContainer)
                {
                    if (lootableContainer.DoorState == EDoorState.Shut || lootableContainer.DoorState == EDoorState.Locked)
                    {
                        var interactionResult = new InteractionResult(EInteractionType.Open);
                        player.CurrentManagedState.StartDoorInteraction(lootableContainer, interactionResult, null);

                        await Task.Delay(2500, token);

                        if (lootableContainer == null || lootableContainer.DoorState < EDoorState.Open)
                        {
                            BotOwner.TalkMsg(new McsMsg
                            {
                                PhraseTrigger = EPhraseTrigger.PhraseNone,
                                Keys = [Locales.ONLOOTOPENCONTAINERFAILED]
                            });
                            return;
                        }
                    }

                    await Task.Delay(3000, token);
                }

                if (!state.TryGetLootPosition(out var pos) || Vector3.Distance(pos, BotOwner.Position) > 3f)
                {
                    return;
                }

                if (item.QuestItem)
                {
                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.PhraseNone,
                        Keys = [Locales.ONLOOTQUESTITEM]
                    });
                    return;
                }

                var taken = await HandleLootAction(state, target, token);
                token.ThrowIfCancellationRequested();
                if (taken)
                {
                    if (item?.TryCast<Meds>() != null && !BotOwner.Medecine.Using)
                    {
                        BotOwner.Medecine.FirstAid.McsRefreshMeds();
                    }

                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.LootGeneric,
                        Keys = [item.Name]
                    });
                }
                else
                {
                    BotOwner.TalkMsg(new McsMsg
                    {
                        PhraseTrigger = EPhraseTrigger.PhraseNone,
                        Keys = [Locales.ONLOOTNOSPACE]
                    });
                }

                if (isActuallyInContainer)
                {
                    await Task.Delay(2000, token);
                    var interactionResult2 = new InteractionResult(EInteractionType.Close);
                    if (lootableContainer != null)
                    {
                        lootableContainer.Interact(interactionResult2);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // A new command or combat released the reservation.
            }
            catch (Exception e)
            {
                McsLogger.LogError(e);
            }
            finally
            {
                state.EndLootInteraction(interaction);
            }
        }
    }
}
