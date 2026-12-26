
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
                    // 原生超时检查后仍处于换弹状态时解除阻塞。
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
