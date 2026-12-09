using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.GameTask.LogParse.Core;

namespace BetterGenshinImpact.GameTask.LogParse
{
    public class MoraStatistics
    {
        public string Name = string.Empty;
        public DateTime Date;
        public DateTime? StatisticsStart;
        public DateTime? StatisticsEnd;

        private List<ActionItem> _actionItems = new();
        public List<ActionItem> ActionItems
        {
            get => _actionItems;
            set => _actionItems = value ?? [];
        }

        // 兼容可原地修改的公开列表，当前快照只统计时间有效的记录。
        public MoraSummary Summary
        {
            get
            {
                var entries = new ActionEntry[_actionItems.Count];
                int count = 0;
                foreach (var item in _actionItems)
                    if (item != null && MoraRangeMatcher.TryParseTimestamp(item.Time, out long ticks))
                        entries[count++] = new ActionEntry(ticks, item.ActionId, item.Num);
                return MoraSummary.Aggregate(entries.AsSpan(0, count), Name);
            }
        }

        public MoraStatistics GetFilterMoraStatistics(Func<ActionItem, bool> predicate)
        {
            MoraStatistics moraStatistics = new MoraStatistics();
            moraStatistics.ActionItems.AddRange(ActionItems.Where(item => item != null && predicate(item)));
            return moraStatistics;
        }

        public List<ActionItem> MonsterActionItems => ActionItems.Where(item => item != null && item.ActionId == 37).ToList();

        public List<ActionItem> EliteMonsterActionItems =>
            ActionItems.Where(item => item != null && item.ActionId == 37 && item.Num >= 200).ToList();

        public List<ActionItem> SmallMonsterActionItems =>
            ActionItems.Where(item => item != null && item.ActionId == 37 && item.Num < 200).ToList();

        public string EmergencyBonus => Summary.EmergencyBonusText;
        public string ChestReward => Summary.ChestRewardText;

        public string? LastEliteTime => string.IsNullOrEmpty(Summary.LastEliteTime) ? null : Summary.LastEliteTime;
        public string? LastSmallTime => string.IsNullOrEmpty(Summary.LastSmallTime) ? null : Summary.LastSmallTime;

        public string EliteDetails => Summary.EliteDetails;
        public int EliteStatistics => Summary.EliteCount;
        public int EliteGameStatistics => Summary.EliteGameCount;
        public int EliteMora => Summary.EliteMora;

        public int SmallMonsterStatistics => Summary.SmallMonsterCount;
        public int SmallMonsterMora => Summary.SmallMonsterMora;
        public string SmallMonsterDetails => Summary.SmallMonsterDetails;

        public int TotalMoraKillingMonstersMora => Summary.TotalMonsterMora;
        public int OtherMora => Summary.OtherMora;
        public int AllMora => Summary.AllMora;
    }
}
