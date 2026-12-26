
namespace MiyakoCarryService.Client.Extensions
{
    public static class BotReloadExtensions
    {
        extension(BotReload botReload)
        {
            public void McsCheckReloadTime()
            {
                if (!botReload.Reloading)
                {
                    return;
                }
                var maxTime = botReload._reloadType == BotReload.EReloadType.MagReload ? BotReload.MAG_RELOAD_MAX_TIME : BotReload.AMMO_RELOAD_MAX_TIME;
                if (UnityEngine.Time.time - botReload._reloadStartTime > maxTime)
                {
                    botReload.CheckReloadLongTime();
                    // 4.1 仅在第一次超时时重置装填状态。
                    if (botReload.Reloading)
                    {
                        botReload.Reloading = false;
                    }
                }
            }

            public void McsTryReload()
            {
                var canReload = true;
                if (botReload.Reloading)
                {
                    botReload.McsCheckReloadTime();
                    canReload = false;
                }

                if (canReload)
                {
                    if (botReload.CanReload(true, out var magazineItemClass, out var list))
                    {
                        botReload.Reload();
                    }
                }
            }
        }
    }
}
