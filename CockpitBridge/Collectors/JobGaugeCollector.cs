using System;
using System.Collections.Generic;
using System.Linq;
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
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;

    private uint[] drawActionIds = Array.Empty<uint>();
    private bool drawResolved;
    private readonly Dictionary<string, uint> cardIcons = new();
    private readonly Dictionary<string, uint> cardActionIds = new();

    /// <summary>8 张卡在 Action 表里的国服名，用来反查原版卡面图标。</summary>
    private static readonly string[] CardActionNames =
    {
        "太阳神之衡", "战争神之枪", "放浪神之箭",
        "河流神之瓶", "建筑神之塔", "世界树之干",
        "王冠之领主", "王冠之贵妇",
    };

    /// <summary>真正的出卡动作（卡牌效果本身不可直接施放，必须走出卡 I/II/III 与小奥秘卡）。</summary>
    private static readonly string[] PlayActionNames = { "出卡I", "出卡II", "出卡III", "小奥秘卡" };

    private readonly Dictionary<string, uint> playActionIds = new();

    public JobGaugeCollector(IJobGauges gauges, IPlayerState playerState, IDataManager dataManager, IPluginLog log)
    {
        this.gauges = gauges;
        this.playerState = playerState;
        this.dataManager = dataManager;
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
        var drawRemaining = this.GetDrawCooldownRemaining();

        return new GaugeDto
        {
            Job = "AST",
            Phase = astral ? "astral" : "umbral",
            Note = astral ? "星极牌组" : "灵极牌组",
            DrawNext = astral ? "灵极抽卡" : "星极抽卡",
            DrawCooldown = drawRemaining,
            DrawReady = drawRemaining <= 0.05,
            Debug = $"ActiveDraw={g.ActiveDraw} card1={g.Card1} card2={g.Card2} card3={g.Card3} crown={g.DrawnCrownCard}",
            Parts =
            {
                CardSlot("出卡 I", g.Card1, "出卡I"),
                CardSlot("出卡 II", g.Card2, "出卡II"),
                CardSlot("出卡 III", g.Card3, "出卡III"),
                CardSlot("小奥秘", g.DrawnCrownCard, "小奥秘卡"),
            },
        };
    }

    /// <summary>
    /// 星极/灵极抽卡共享 55 秒冷却。技能 ID 通过 Action 表按国服名字反查并缓存，
    /// 冷却值来自 ActionManager.Cooldowns 的字段读取。
    /// </summary>
    private double GetDrawCooldownRemaining()
    {
        try
        {
            var ids = this.ResolveDrawActionIds();
            if (ids.Length == 0)
            {
                return 0;
            }

            var map = GridCollector.BuildCooldownMap();
            var best = 0.0;
            foreach (var id in ids)
            {
                if (map.TryGetValue(id, out var cd) && cd.Remaining > best)
                {
                    best = cd.Remaining;
                }
            }

            return best;
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 抽卡冷却读取失败: {ex.Message}");
            return 0;
        }
    }

    private uint[] ResolveDrawActionIds()
    {
        if (this.drawResolved)
        {
            return this.drawActionIds;
        }

        this.drawResolved = true;
        try
        {
            var sheet = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            if (sheet is null)
            {
                return this.drawActionIds;
            }

            var found = new List<uint>(2);
            for (uint id = 1; id <= 50000 && found.Count < 2; id++)
            {
                var action = sheet.GetRow(id);
                if (action.RowId == 0)
                {
                    continue;
                }

                var name = action.Name.ToString();
                if (name is "星极抽卡" or "灵极抽卡")
                {
                    found.Add(id);
                }
            }

            this.drawActionIds = found.ToArray();
            this.log.Information($"[MS-HUD] AST 抽卡技能 ID: {string.Join(',', this.drawActionIds)}");
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 抽卡技能 ID 解析失败: {ex.Message}");
        }

        return this.drawActionIds;
    }

    /// <summary>扫一遍 Action 表，收集 8 张卡的图标（只跑一次）。</summary>
    private void ResolveCardIcons()
    {
        if (this.cardIcons.Count > 0)
        {
            return;
        }

        try
        {
            var sheet = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Action>();
            if (sheet is null)
            {
                return;
            }

            for (uint id = 1; id <= 50000; id++)
            {
                var action = sheet.GetRow(id);
                if (action.RowId == 0)
                {
                    continue;
                }

                var name = action.Name.ToString();
                if (Array.IndexOf(CardActionNames, name) >= 0 && !this.cardIcons.ContainsKey(name))
                {
                    this.cardIcons[name] = action.Icon;
                    this.cardActionIds[name] = id;
                }

                // 同名动作有历史版本，取 id 最大的那个（当前版本在表尾）
                if (Array.IndexOf(PlayActionNames, name) >= 0
                    && (!this.playActionIds.TryGetValue(name, out var existing) || id > existing))
                {
                    this.playActionIds[name] = id;
                }
            }

            this.log.Information(
                $"[MS-HUD] AST 卡面图标: {string.Join(", ", this.cardIcons.Select(kv => $"{kv.Key}={kv.Value}"))}");
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 卡面图标解析失败: {ex.Message}");
        }
    }

    private GaugePartDto CardSlot(string slot, CardType card, string playActionName)
    {
        this.ResolveCardIcons();

        var (name, effect, tone) = CardInfo(card);
        uint iconId = 0;
        var actionName = CardActionName(card);
        if (actionName.Length > 0)
        {
            this.cardIcons.TryGetValue(actionName, out iconId);
        }

        // 点击施放用的是「出卡 I/II/III / 小奥秘卡」，不是卡牌效果本身
        uint actionId = 0;
        if (this.playActionIds.TryGetValue(playActionName, out var playId))
        {
            actionId = playId;
        }
        else if (actionName.Length > 0)
        {
            this.cardActionIds.TryGetValue(actionName, out actionId);
        }

        return new GaugePartDto
        {
            Label = slot,
            Kind = "card",
            Text = name.Length > 0 ? name : "已发",
            Effect = effect,
            Tone = tone,
            IconId = iconId,
            ActionId = actionId,
            Active = name.Length > 0,
        };
    }

    /// <summary>CardType → Action 表里的国服名，用于反查原版卡面图标。</summary>
    private static string CardActionName(CardType card) => card switch
    {
        CardType.Balance => "太阳神之衡",
        CardType.Spear => "战争神之枪",
        CardType.Arrow => "放浪神之箭",
        CardType.Ewer => "河流神之瓶",
        CardType.Spire => "建筑神之塔",
        CardType.Bole => "世界树之干",
        CardType.Lord => "王冠之领主",
        CardType.Lady => "王冠之贵妇",
        _ => string.Empty,
    };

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
