using System;
using CockpitBridge.Dto;
using Dalamud.Game.ClientState.JobGauge.Enums;
using Dalamud.Game.ClientState.JobGauge.Types;
using Dalamud.Plugin.Services;

namespace CockpitBridge.Collectors;

/// <summary>
/// 职业量谱。目前只覆盖四个奶妈（WHM/SCH/AST/SGE）——这是玩家实际使用的职业。
/// 全部走 IJobGauges.Get&lt;T&gt;() 的公开属性（Dalamud 封装的结构体字段读取）。
/// </summary>
public sealed class JobGaugeCollector
{
    private readonly IJobGauges gauges;
    private readonly IPlayerState playerState;
    private readonly IPluginLog log;

    public JobGaugeCollector(IJobGauges gauges, IPlayerState playerState, IPluginLog log)
    {
        this.gauges = gauges;
        this.playerState = playerState;
        this.log = log;
    }

    public GaugeDto? Collect()
    {
        try
        {
            var (abbr, _) = JobInfo.Get(this.playerState.ClassJob.RowId);
            return abbr switch
            {
                "SGE" => this.CollectSge(),
                "WHM" => this.CollectWhm(),
                "SCH" => this.CollectSch(),
                "AST" => this.CollectAst(),
                _ => null,
            };
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 量谱读取失败: {ex.Message}");
            return null;
        }
    }

    private GaugeDto CollectSge()
    {
        var g = this.gauges.Get<SGEGauge>();
        return new GaugeDto
        {
            Job = "SGE",
            Parts =
            {
                new GaugePartDto { Label = "蛇胆", Kind = "pips", Value = g.Addersgall, Max = 3, Timer = g.AddersgallTimer / 1000.0 },
                new GaugePartDto { Label = "红豆", Kind = "pips", Value = g.Addersting, Max = 3 },
                new GaugePartDto { Label = "均衡", Kind = "text", Text = g.Eukrasia ? "ACTIVE" : "OFF", Active = g.Eukrasia },
            },
        };
    }

    private GaugeDto CollectWhm()
    {
        var g = this.gauges.Get<WHMGauge>();
        var lilyTimer = g.LilyTimer / 1000.0;
        return new GaugeDto
        {
            Job = "WHM",
            Parts =
            {
                new GaugePartDto { Label = "百合", Kind = "pips", Value = g.Lily, Max = 3, Timer = lilyTimer },
                new GaugePartDto { Label = "血百合", Kind = "pips", Value = g.BloodLily, Max = 3 },
                new GaugePartDto
                {
                    Label = "百合充能",
                    Kind = "text",
                    Text = g.Lily >= 3 ? "FULL" : $"{lilyTimer:F1}s",
                    Active = g.Lily >= 3,
                },
            },
        };
    }

    private GaugeDto CollectSch()
    {
        var g = this.gauges.Get<SCHGauge>();
        return new GaugeDto
        {
            Job = "SCH",
            Parts =
            {
                new GaugePartDto { Label = "以太超流", Kind = "pips", Value = g.Aetherflow, Max = 3 },
                new GaugePartDto { Label = "妖精值", Kind = "bar", Value = g.FairyGauge, Max = 100 },
                new GaugePartDto
                {
                    Label = "炽天使",
                    Kind = "text",
                    Text = g.SeraphTimer > 0 ? $"{g.SeraphTimer / 1000.0:F1}s" : "OFF",
                    Active = g.SeraphTimer > 0,
                },
            },
        };
    }

    private GaugeDto CollectAst()
    {
        var g = this.gauges.Get<ASTGauge>();
        var astral = g.ActiveDraw == DrawType.Astral;

        return new GaugeDto
        {
            Job = "AST",
            Note = astral ? "星极牌组" : "灵极牌组",
            Parts =
            {
                CardSlot("出卡 I", g.Card1),
                CardSlot("出卡 II", g.Card2),
                CardSlot("出卡 III", g.Card3),
                CardSlot("小奥秘", g.DrawnCrownCard),
            },
        };
    }

    private static GaugePartDto CardSlot(string slot, CardType card)
    {
        var (name, effect, tone) = CardInfo(card);
        return new GaugePartDto
        {
            Label = slot,
            Kind = "card",
            Text = name.Length > 0 ? name : "已发",
            Effect = effect,
            Tone = tone,
            Active = name.Length > 0,
        };
    }

    /// <summary>国服卡名 + 实战效果 + 配色，对应出卡 I/II/III 与小奥秘。</summary>
    private static (string Name, string Effect, string Tone) CardInfo(CardType card) => card switch
    {
        CardType.Balance => ("太阳神", "近+6%", "red"),
        CardType.Spear => ("战争神", "远+6%", "blue"),
        CardType.Arrow => ("放浪神", "增疗+10%", "green"),
        CardType.Ewer => ("河流神", "HOT", "green"),
        CardType.Spire => ("建筑神", "单盾", "amber"),
        CardType.Bole => ("世界树", "减伤-10%", "amber"),
        CardType.Lord => ("王冠领主", "群伤", "orange"),
        CardType.Lady => ("王冠贵妇", "群奶", "green"),
        _ => (string.Empty, string.Empty, string.Empty),
    };
}
