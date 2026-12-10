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
        return new GaugeDto
        {
            Job = "AST",
            Parts =
            {
                new GaugePartDto { Label = "手牌", Kind = "text", Text = this.CardsText(g) },
                new GaugePartDto { Label = "王冠", Kind = "text", Text = CardName(g.DrawnCrownCard) },
                new GaugePartDto
                {
                    Label = "发卡",
                    Kind = "text",
                    Text = g.ActiveDraw == DrawType.Astral ? "星象" : "灵象",
                    Active = true,
                },
            },
        };
    }

    private string CardsText(ASTGauge gauge)
    {
        var parts = new[]
        {
            CardName(gauge.Card1),
            CardName(gauge.Card2),
            CardName(gauge.Card3),
        };

        var filled = Array.FindAll(parts, p => p.Length > 0);
        return filled.Length == 0 ? "—" : string.Join(" / ", filled);
    }

    private static string CardName(CardType card) => card switch
    {
        CardType.Balance => "平衡",
        CardType.Bole => "宝瓶",
        CardType.Arrow => "箭",
        CardType.Spear => "枪",
        CardType.Ewer => "水瓶",
        CardType.Spire => "塔",
        CardType.Lord => "领主",
        CardType.Lady => "贵妇",
        _ => string.Empty,
    };
}
