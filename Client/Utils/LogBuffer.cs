using System.Collections.Concurrent;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.UI;
using MiyakoCarryService.Client.Patches.BigSurvey;

namespace MiyakoCarryService.Client.Utils
{
    internal sealed class LogBuffer
    {
        internal sealed class RaidUsedInfo
        {
            public int RaidIndex;
            public string LocationId;
            public int GameWorldInstanceId;
            public ConcurrentDictionary<string, int> UsedBrains = new();
            public ConcurrentDictionary<string, int> UsedLayers = new();
            public ConcurrentDictionary<string, int> UsedReasons = new();
        }

        private readonly ConcurrentDictionary<string, LogEntry> _entries = new();
        private int _newBigSurveyCount = 0;
        private readonly object _raidRecordsLock = new();
        private readonly List<RaidUsedInfo> _raidRecords = new();
        private int _raidIndexCounter = 0;
        private RaidUsedInfo _currentRaidRecord = null;

        public ConcurrentDictionary<string, LogEntry> GetEntries()
        {
            return _entries;
        }

        public int GetLogCount
        {
            get
            {
                return _entries.Count;
            }
        }

        public void BeginRaid(int gameWorldInstanceId)
        {
            lock (_raidRecordsLock)
            {
                if (_currentRaidRecord != null && _currentRaidRecord.GameWorldInstanceId == gameWorldInstanceId)
                {
                    return;
                }

                _raidIndexCounter += 1;
                _currentRaidRecord = new RaidUsedInfo
                {
                    RaidIndex = _raidIndexCounter,
                    LocationId = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.LocationId : "Unknown",
                    GameWorldInstanceId = gameWorldInstanceId,
                };
                _raidRecords.Add(_currentRaidRecord);
                if (_raidRecords.Count > 8)
                {
                    _raidRecords.RemoveAt(0);
                }
            }
        }

        public bool EnsureCurrentRaid(int gameWorldInstanceId)
        {
            lock (_raidRecordsLock)
            {
                if (_currentRaidRecord != null && _currentRaidRecord.GameWorldInstanceId == gameWorldInstanceId)
                {
                    return true;
                }
            }

            BeginRaid(gameWorldInstanceId);
            return true;
        }

        public void AddUsedBrain(string brainName)
        {
            AddUsed(_currentRaidRecord?.UsedBrains, brainName);
        }

        public void AddUsedLayer(string layerName)
        {
            AddUsed(_currentRaidRecord?.UsedLayers, layerName);
        }

        public void AddUsedReason(string reason)
        {
            AddUsed(_currentRaidRecord?.UsedReasons, reason);
        }

        private static void AddUsed(ConcurrentDictionary<string, int> counters, string value)
        {
            if (counters == null || string.IsNullOrEmpty(value))
            {
                return;
            }

            counters.AddOrUpdate(value, _ = 1, (_, times) => times + 1);
        }

        public List<RaidUsedInfo> GetRaidUsedInfos()
        {
            lock (_raidRecordsLock)
            {
                var snapshot = new List<RaidUsedInfo>(_raidRecords);
                snapshot.Reverse();
                return snapshot;
            }
        }

        public void AddEntryIfNotFull(string condition, string stackTrace)
        {
            _newBigSurveyCount += 1;

            ShowNewInformation();

            _entries.AddOrUpdate(condition + stackTrace, _ => new LogEntry(condition, stackTrace),
                (key, oldLogEntry) =>
                {
                    oldLogEntry.Total += 1;
                    return oldLogEntry;
                }
            );
        }

        public void ShowNewInformation()
        {
            if (!Singleton<PreloaderUI>.Instantiated)
            {
                return;
            }

            var menuTaskBar = Singleton<PreloaderUI>.Instance.MenuTaskBar;
            if (menuTaskBar == null)
            {
                return;
            }

            var newInformations = menuTaskBar._newInformation;
            if (newInformations == null)
            {
                return;
            }

            foreach (var newInformation in newInformations)
            {
                if (newInformation != null)
                {
                    newInformation.SetActive(true);
                }
            }

            SettlePendingCount();
        }

        public void SettlePendingCount()
        {
            MenuTaskBarAwakePatch.NewBigSurveyCount += _newBigSurveyCount;
            _newBigSurveyCount = 0;
        }
    }

    public sealed class LogEntry
    {
        public string Condition;
        public string StackTrace;
        public int Total = 1;

        public LogEntry(string condition, string stackTrace)
        {
            Condition = condition;
            StackTrace = stackTrace;
        }
    }
}
