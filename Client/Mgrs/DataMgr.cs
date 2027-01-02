
using System;
using System.Collections;
using System.Collections.Generic;
using MiyakoCarryService.Client.Datas;
using MiyakoCarryService.Client.Events;
using MiyakoCarryService.Client.Utils;
using UnityEngine;

namespace MiyakoCarryService.Client.Mgrs
{
    public abstract class DataMgr : BaseMgr
    {
        protected HashSet<BaseData> _datas;
        protected McsMgr McsMgr => field ??= MgrAccessor.Get<McsMgr>();

        public override void Start()
        {
            base.Start();
            _datas = new HashSet<BaseData>();
        }

        internal void AppendData<T>(List<T> target) where T : BaseData
        {
            if (_datas == null)
            {
                return;
            }

            foreach (var item in _datas)
            {
                if (item is T data)
                {
                    target.Add(data);
                }
            }
        }

        public HashSet<K> GetDatas<K>() where K : BaseData
        {
            var result = new HashSet<K>();
            foreach (BaseData item in _datas)
            {
                if (item is K k)
                {
                    result.Add(k);
                }
            }
            return result;
        }

        public override void OnGameWorldStarted(GameWorldStartedEvent @event)
        {
            base.OnGameWorldStarted(@event);
        }

        public override void OnGameWorldEnded(GameWorldEndedEvent @event)
        {
            base.OnGameWorldEnded(@event);
            DataClear();
        }

        public IEnumerator ReloadDataLoop(float time, Action action)
        {
            var waitTime = new WaitForSeconds(time);
            while (true)
            {
                yield return waitTime;
                LoadData(action);
            }
        }

        public void LoadData(Action action)
        {
            if (Gameloop.IsVaildGameWorld)
            {
                try
                {
                    action.Invoke();
                }
                catch (Exception e)
                {
                    McsLogger.LogError(e);
                }
            }
        }

        public void DataClear()
        {
            foreach (var data in _datas)
            {
                if (data is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            _datas.Clear();
        }

        public override void OnMgrDestroy()
        {
            base.OnMgrDestroy();
            DataClear();
        }
    }
}