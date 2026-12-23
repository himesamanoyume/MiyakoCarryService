using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiyakoCarryService.Server.Helper;
using MiyakoCarryService.Server.Models.Eft.Common.Tables;
using MiyakoCarryService.Server.Models.Enums;
using MiyakoCarryService.Server.Utils;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Eft.Ws;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Utils;

namespace MiyakoCarryService.Server.Services
{
    [Injectable(InjectionType.Singleton)]
    public class InfoService(
        ConfigService configService,
        NotificationSendHelper notificationSendHelper,
        ISptLogger<InfoService> logger,
        NotificationHelper notificationHelper,
        ServerLocalisationService serverLocalisationService,
        TimeUtil timeUtil,
        JsonUtil jsonUtil,
        FileUtil fileUtil
    )
    {
        private readonly string _orderFolderDir = System.IO.Path.Join(configService.GetModPath(), "Assets", "database", "orders");

        // 此处的MongoId为QuestId，而不是玩家Id
        private readonly ConcurrentDictionary<MongoId, OrderInfo> _orderInfos = new();
        private readonly ConcurrentDictionary<MongoId, TicketInfo> _ticketInfos = new();
        // end
        private SemaphoreSlim _saveLock = new(1, 1);

        public void AddOrderInfo(OrderInfo orderInfo)
        {
            _orderInfos.TryAdd(orderInfo.QuestId, orderInfo);
        }

        public void AddTicketInfo(TicketInfo tickInfo)
        {
            _ticketInfos.TryAdd(tickInfo.QuestId, tickInfo);
        }

        public void AddOrderInfos(List<OrderInfo> orderInfos)
        {
            foreach (var orderInfo in orderInfos)
            {
                AddOrderInfo(orderInfo);
            }
        }

        public void AddTicketInfos(List<TicketInfo> tickInfos)
        {
            foreach (var tickInfo in tickInfos)
            {
                AddTicketInfo(tickInfo);
            }
        }

        public void RemoveOrderInfo(OrderInfo orderInfo)
        {
            _orderInfos.TryRemove(orderInfo.QuestId, out _);
        }

        public void RemoveTicketInfo(TicketInfo tickInfo)
        {
            _ticketInfos.TryRemove(tickInfo.QuestId, out _);
        }

        public bool CheckMcsBotPlayerExist(MongoId mcsBotPlayerId)
        {
            foreach (var orderInfo in _orderInfos.Values)
            {
                if (orderInfo.Status is not (EInfoStatus.Started or EInfoStatus.Expired))
                {
                    continue;
                }

                if (orderInfo.PlayerIds.Contains(mcsBotPlayerId))
                {
                    return true;
                }
            }
            return false;
        }

        public void CreateOrderInfo(MongoId mcsLeadPlayerId, int players, SpawnType spawnType, int carryServiceLevel, int duration, MongoId questId)
        {
            var hashSetPlayers = new HashSet<MongoId>();
            for (int i = 0; i < players; i++)
            {
                hashSetPlayers.Add(new());
            }
            var orderInfo = new OrderInfo()
            {
                McsLeadPlayerId = mcsLeadPlayerId,
                QuestId = questId,
                PlayerIds = hashSetPlayers,
                SpawnType = spawnType,
                CarryServiceLevel = carryServiceLevel,
                Duration = duration,
                Status = EInfoStatus.AvailableForStart,
                ExpirationTime = timeUtil.GetTimeStamp() + configService.GetOrderConfig().OrderQuests.First().ResetTime
            };
            AddOrderInfo(orderInfo);
        }

        public void CreateTicketInfo(MongoId mcsLeadPlayerId, int percent, MongoId questId)
        {
            var orderInfo = new TicketInfo()
            {
                McsLeadPlayerId = mcsLeadPlayerId,
                QuestId = questId,
                Percent = percent,
                Status = EInfoStatus.AvailableForStart,
                ExpirationTime = timeUtil.GetTimeStamp() + configService.GetOrderConfig().OrderQuests.First().ResetTime
            };
            AddTicketInfo(orderInfo);
        }

        public async Task SaveOrderAndTicketInfo()
        {
            if (_saveLock is null)
            {
                _saveLock = new(1, 1);
            }

            await _saveLock.WaitAsync();
            try
            {
                try
                {
                    var orderPath = System.IO.Path.Combine(_orderFolderDir, "orderinfo.json");
                    var orderInfos = _orderInfos.Values.ToList();
                    var jsonOrderInfos = jsonUtil.Serialize(orderInfos, true);
                    await fileUtil.WriteFileAsync(orderPath, jsonOrderInfos);

                    var ticketPath = System.IO.Path.Combine(_orderFolderDir, "ticketinfo.json");
                    var ticketInfos = _ticketInfos.Values.ToList();
                    var jsonTicketInfos = jsonUtil.Serialize(ticketInfos, true);
                    await fileUtil.WriteFileAsync(ticketPath, jsonTicketInfos);
                }
                catch (Exception e)
                {
                    logger.Error(serverLocalisationService.GetText(Locales.SAVEORDERINFOEXCEPTION), e);
                }
            }
            finally
            {
                _saveLock.Release();
            }
        }

        public List<OrderInfo> GetOrderInfos(MongoId mcsLeadPlayerId)
        {
            List<OrderInfo> targetOrderInfos = new();

            foreach (var orderInfo in _orderInfos.Values.ToList())
            {
                if (orderInfo.McsLeadPlayerId == mcsLeadPlayerId)
                {
                    targetOrderInfos.Add(orderInfo);
                }
            }

            return targetOrderInfos;
        }

        public List<TicketInfo> GetTicketInfos(MongoId mcsLeadPlayerId)
        {
            List<TicketInfo> targetTicketInfos = new();

            foreach (var ticketInfo in _ticketInfos.Values.ToList())
            {
                if (ticketInfo.McsLeadPlayerId == mcsLeadPlayerId)
                {
                    targetTicketInfos.Add(ticketInfo);
                }
            }

            return targetTicketInfos;
        }

        public List<OrderInfo> GetAllOrderInfo()
        {
            return _orderInfos.Values.ToList();
        }

        public List<TicketInfo> GetAllTicketInfo()
        {
            return _ticketInfos.Values.ToList();
        }

        public async Task LoadAllOrderInfos()
        {
            var orderPath = System.IO.Path.Combine(_orderFolderDir, "orderinfo.json");
            if (!fileUtil.FileExists(orderPath))
            {
                await fileUtil.WriteFileAsync(orderPath, "[]");
            }

            var orderInfos = await jsonUtil.DeserializeFromFileAsync<List<OrderInfo>>(orderPath);
            AddOrderInfos(orderInfos);
        }

        public async Task LoadAllTicketInfos()
        {
            var ticketPath = System.IO.Path.Combine(_orderFolderDir, "ticketinfo.json");
            if (!fileUtil.FileExists(ticketPath))
            {
                await fileUtil.WriteFileAsync(ticketPath, "[]");
            }

            var ticketInfos = await jsonUtil.DeserializeFromFileAsync<List<TicketInfo>>(ticketPath);
            AddTicketInfos(ticketInfos);
        }

        public ConcurrentDictionary<MongoId, HashSet<MongoId>> GetExpiredMcsBotPlayerIds()
        {
            var mcsBotPlayerIds = new ConcurrentDictionary<MongoId, HashSet<MongoId>>();
            var orderInfos = GetAllOrderInfo();

            foreach (var orderInfo in orderInfos)
            {
                var currentTime = timeUtil.GetTimeStamp();
                if (currentTime >= orderInfo.ExpirationTime - 1)
                {
                    if (orderInfo.Status == EInfoStatus.AvailableForStart)
                    {
                        continue;
                    }

                    mcsBotPlayerIds.GetOrAdd(orderInfo.McsLeadPlayerId, _ => new());
                    foreach (var mcsBotPlayerId in orderInfo.PlayerIds)
                    {
                        mcsBotPlayerIds[orderInfo.McsLeadPlayerId].Add(mcsBotPlayerId);
                    }
                }
            }

            var ticketInfos = GetAllTicketInfo();
            foreach (var ticketInfo in ticketInfos)
            {
                var currentTime = timeUtil.GetTimeStamp();
                if (currentTime >= ticketInfo.ExpirationTime - 1)
                {
                    if (ticketInfo.Status == EInfoStatus.AvailableForStart)
                    {
                        continue;
                    }

                    mcsBotPlayerIds.GetOrAdd(ticketInfo.McsLeadPlayerId, _ => new());
                }
            }
            return mcsBotPlayerIds;
        }

        public void ProcessExpiredTicketInfo(MongoId mcsLeadPlayerId)
        {
            var ticketInfos = GetAllTicketInfo();
            foreach (var ticketInfo in ticketInfos)
            {
                var currentTime = timeUtil.GetTimeStamp();
                if (ticketInfo.McsLeadPlayerId == mcsLeadPlayerId && currentTime >= ticketInfo.ExpirationTime - 1)
                {
                    RemoveTicketInfo(ticketInfo);
                }
            }
            _ = SaveOrderAndTicketInfo();
        }

        public void SetAllOrderInfosToExpire(MongoId mcsLeadPlayerId, Action<MongoId, MongoId> callback)
        {
            var orderInfos = GetAllOrderInfo();
            var currentTime = timeUtil.GetTimeStamp();

            foreach (var orderInfo in orderInfos)
            {
                if (orderInfo.McsLeadPlayerId != mcsLeadPlayerId)
                {
                    continue;
                }

                if (orderInfo.RenewTargetQuestId is not null)
                {
                    continue;
                }

                if (orderInfo.Status != EInfoStatus.Started)
                {
                    continue;
                }

                orderInfo.Status = EInfoStatus.Expired;
                orderInfo.ExpirationTime = currentTime;
                foreach (var mcsBotPlayerId in orderInfo.PlayerIds)
                {
                    callback?.Invoke(orderInfo.McsLeadPlayerId, mcsBotPlayerId);
                }
            }
            _ = SaveOrderAndTicketInfo();
        }

        public void SetBaseInfoStarted(BaseInfo baseInfo)
        {
            if (baseInfo.Status == EInfoStatus.AvailableForStart)
            {
                baseInfo.Status = EInfoStatus.Started;
                var currentTime = timeUtil.GetTimeStamp();
                if (baseInfo is OrderInfo orderInfo)
                {
                    orderInfo.ExpirationTime = currentTime + orderInfo.Duration * 3600;
                }
                else if (baseInfo is TicketInfo ticketInfo)
                {
                    ticketInfo.ExpirationTime = currentTime + 300;
                }
            }
        }

        public void CompleteOrderQuestSendFriendRequest(SptProfile mcsBotPlayerProfile, MongoId mcsLeadPlayerId)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(1000);
                try
                {
                    // SPT 5.0 的通知通过 LobbySocketChannel 推送，SendMessageAsync 自身会按通道回退并排队，
                    // 不能再依赖旧的 SptWebSocketConnectionHandler.IsWebSocketConnected 提前拦截。
                    var notification = notificationHelper.GenerateWsFriendsListAccept(mcsBotPlayerProfile, NotificationEventType.friendListRequestAccept);
                    await notificationSendHelper.SendMessageAsync(mcsLeadPlayerId, notification);
                }
                catch (Exception ex)
                {
                    logger.Error($"[CompleteOrderQuestSendFriendRequest] 发送护航好友接受通知失败: {ex}");
                }
            });
        }

        public void CreateRenewOrderInfo(MongoId mcsLeadPlayerId, HashSet<MongoId> existingPlayerIds, SpawnType spawnType, int carryServiceLevel, int duration, MongoId questId, MongoId renewTargetQuestId)
        {
            var orderInfo = new OrderInfo()
            {
                McsLeadPlayerId = mcsLeadPlayerId,
                QuestId = questId,
                PlayerIds = existingPlayerIds,
                SpawnType = spawnType,
                CarryServiceLevel = carryServiceLevel,
                Duration = duration,
                Status = EInfoStatus.AvailableForStart,
                ExpirationTime = timeUtil.GetTimeStamp() + configService.GetOrderConfig().OrderQuests.First().ResetTime,
                RenewTargetQuestId = renewTargetQuestId
            };
            AddOrderInfo(orderInfo);
        }

        public void MarkExpiredOrderInfos(Action<MongoId, MongoId> callback)
        {
            var orderInfos = GetAllOrderInfo();
            var currentTime = timeUtil.GetTimeStamp();

            foreach (var orderInfo in orderInfos)
            {
                if (currentTime < orderInfo.ExpirationTime - 1)
                {
                    continue;
                }

                if (orderInfo.RenewTargetQuestId is not null)
                {
                    RemoveOrderInfo(orderInfo);
                    continue;
                }

                if (orderInfo.Status != EInfoStatus.Started)
                {
                    if (orderInfo.Status == EInfoStatus.AvailableForStart)
                    {
                        RemoveOrderInfo(orderInfo);
                    }
                    continue;
                }

                orderInfo.Status = EInfoStatus.Expired;
                orderInfo.ExpirationTime = currentTime;
                foreach (var mcsBotPlayerId in orderInfo.PlayerIds)
                {
                    callback?.Invoke(orderInfo.McsLeadPlayerId, mcsBotPlayerId);
                }
            }
            _ = SaveOrderAndTicketInfo();
        }

        public ConcurrentDictionary<MongoId, HashSet<MongoId>> GetExpiredTicketMcsLeadPlayerIds()
        {
            var mcsBotPlayerIds = new ConcurrentDictionary<MongoId, HashSet<MongoId>>();
            var ticketInfos = GetAllTicketInfo();
            foreach (var ticketInfo in ticketInfos)
            {
                var currentTime = timeUtil.GetTimeStamp();
                if (currentTime >= ticketInfo.ExpirationTime - 1)
                {
                    if (ticketInfo.Status == EInfoStatus.AvailableForStart)
                    {
                        continue;
                    }
                    mcsBotPlayerIds.GetOrAdd(ticketInfo.McsLeadPlayerId, _ => new());
                }
            }
            return mcsBotPlayerIds;
        }

        public OrderInfo? GetOrderInfoByBotPlayerProfileId(MongoId mcsBotPlayerProfileId)
        {
            foreach (var orderInfo in _orderInfos.Values)
            {
                if (orderInfo.RenewTargetQuestId is not null)
                {
                    continue;
                }
                if (orderInfo.PlayerIds.Contains(mcsBotPlayerProfileId))
                {
                    return orderInfo;
                }
            }
            return null;
        }

        public OrderInfo? GetRenewableOrderInfoByBotPlayerProfileId(MongoId botProfileId)
        {
            var orderInfo = GetOrderInfoByBotPlayerProfileId(botProfileId);
            if (orderInfo is null)
            {
                return null;
            }
            if (orderInfo.Status != EInfoStatus.Started && orderInfo.Status != EInfoStatus.Expired)
            {
                return null;
            }
            return orderInfo;
        }

        public bool IsOrderExpiredByBotPlayerProfileId(MongoId mcsBotPlayerProfileId)
        {
            var orderInfo = GetOrderInfoByBotPlayerProfileId(mcsBotPlayerProfileId);
            return orderInfo is not null && orderInfo.Status is EInfoStatus.Expired;
        }

        public HashSet<MongoId>? SettleOrderByBotPlayerProfileId(MongoId mcsBotPlayerProfileId)
        {
            var orderInfo = GetOrderInfoByBotPlayerProfileId(mcsBotPlayerProfileId);
            if (orderInfo is null || orderInfo.Status != EInfoStatus.Expired)
            {
                return null;
            }
            var playerIds = new HashSet<MongoId>(orderInfo.PlayerIds);
            RemoveOrderInfo(orderInfo);
            _ = SaveOrderAndTicketInfo();
            return playerIds;
        }

        public void ApplyRenew(MongoId targetQuestId, int duration)
        {
            if (!_orderInfos.TryGetValue(targetQuestId, out var originalOrder))
            {
                return;
            }
            var currentTime = timeUtil.GetTimeStamp();
            if (originalOrder.Status == EInfoStatus.Expired)
            {
                originalOrder.Status = EInfoStatus.Started;
                originalOrder.ExpirationTime = currentTime + duration * 3600;
            }
            else
            {
                originalOrder.ExpirationTime += duration * 3600;
            }
            _ = SaveOrderAndTicketInfo();
        }

        public async Task OnPostLoadAsync()
        {
            await LoadAllOrderInfos();
            await LoadAllTicketInfos();
        }
    }
}