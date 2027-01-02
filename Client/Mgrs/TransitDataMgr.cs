
using EFT.Interactive;
using EFT;
using Comfort.Common;
using MiyakoCarryService.Client.Extensions;
using System;
using Il2CppInterop.Runtime.Injection;

namespace MiyakoCarryService.Client.Mgrs
{
    public class TransitDataMgr : GameWorldDataMgr
    {
        public TransitDataMgr(IntPtr pointer) : base(pointer)
        {
            ClassInjector.DerivedConstructorBody(this);
        }

        public override void OnRaidStarted()
        {
            base.OnRaidStarted();
            ReleasePort();
            LoadData(LoadTransitPoints);
        }

        private GlobalEventDispatcher _events;
        private Action<Player> _access;
        private Player _authorized;

        internal bool PortAccess(Player lead) => lead != null && lead.IsYourPlayer && lead.Location == "Shoreline"
            && _authorized != null && _authorized.Pointer == lead.Pointer && lead.HealthController?.IsAlive == true;

        private void ReleasePort()
        {
            if (_events != null && _access != null)
            {
                _events.OnTerminalTransitAccessGained -= _access;
            }

            _events = null;
            _access = null;
            _authorized = null;
        }

        public override void OnRaidEnded()
        {
            ReleasePort();
            base.OnRaidEnded();
        }

        private void LoadTransitPoints()
        {
            foreach (var transitPoint in LocationScene.GetAllObjects<TransitPoint>())
            {
                var data = transitPoint.GetData();
                if (data != null)
                {
                    _datas.Add(data);
                    if (data.IsPort && _events == null && Singleton<GlobalEventDispatcher>.Instantiated)
                    {
                        _events = Singleton<GlobalEventDispatcher>.Instance;
                        _access = player =>
                        {
                            if (player != null && player.IsYourPlayer && player.Location == "Shoreline")
                            {
                                _authorized = player;
                            }
                        };
                        _events.OnTerminalTransitAccessGained += _access;
                    }
                }
            }
        }
    }
}
