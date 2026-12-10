using System;
using System.Collections.Generic;
using System.Linq;
using CockpitBridge.Dto;

namespace CockpitBridge.Collectors;

/// <summary>
/// 场地技能的存活计时。数据来源是我们自己成功放置的时刻 + 一张时长表，
/// 因为地星/庇护所这类对象在对象表里没有暴露剩余时间。
/// 时长表拿不准的一律按 15 秒处理，宁可早一点归零也不报错误的长倒计时。
/// </summary>
public static class GroundEffectTracker
{
    private static readonly object Gate = new();

    private static readonly Dictionary<uint, double> Durations = new()
    {
        [3569] = 24,   // 庇护所
        [188] = 15,    // 野战治疗阵
        [7439] = 20,   // 地星
        [25857] = 20,  // 大宇宙
        [16552] = 15,  // 泛用兜底
    };

    private const double FallbackSeconds = 15;

    private static readonly List<Entry> Items = new();

    public sealed class Entry
    {
        public string Name { get; init; } = string.Empty;

        public uint ActionId { get; init; }

        public DateTime EndsAt { get; init; }

        public double Total { get; init; }
    }

    public static double DurationFor(uint actionId) =>
        Durations.TryGetValue(actionId, out var seconds) ? seconds : FallbackSeconds;

    public static void Add(string name, uint actionId)
    {
        if (actionId == 0)
        {
            return;
        }

        var seconds = DurationFor(actionId);

        lock (Gate)
        {
            // 同一个技能重复放置：覆盖旧的，避免堆叠
            Items.RemoveAll(e => e.ActionId == actionId);
            Items.Add(new Entry
            {
                Name = name,
                ActionId = actionId,
                EndsAt = DateTime.UtcNow.AddSeconds(seconds),
                Total = seconds,
            });
        }
    }

    public static List<GroundEffectDto> Snapshot()
    {
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            Items.RemoveAll(e => e.EndsAt <= now);

            return Items
                .OrderBy(e => e.EndsAt)
                .Take(3)
                .Select(e => new GroundEffectDto
                {
                    Name = e.Name,
                    ActionId = e.ActionId,
                    Remaining = Math.Round((e.EndsAt - now).TotalSeconds, 1),
                    Total = e.Total,
                })
                .ToList();
        }
    }
}
