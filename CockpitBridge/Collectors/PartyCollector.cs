using System;
using System.Collections.Generic;
using CockpitBridge.Dto;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.ClientState.Statuses;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace CockpitBridge.Collectors;

/// <summary>
/// 队伍采集：严格按游戏内队伍顺序输出 8 行，未组队时回退为"只有自己"的一行。
/// 只读，必须运行在 framework 线程。
/// </summary>
public sealed class PartyCollector
{
    private const int MaxRows = 8;
    private const int MaxStatuses = 12;

    private readonly IPartyList partyList;
    private readonly IObjectTable objectTable;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Status>? statusSheet;

    public PartyCollector(IPartyList partyList, IObjectTable objectTable, IDataManager dataManager, IPluginLog log)
    {
        this.partyList = partyList;
        this.objectTable = objectTable;
        this.dataManager = dataManager;
        this.log = log;
    }

    public void Collect(PlayerDto player, List<PartyMemberDto> output)
    {
        output.Clear();

        int count = this.partyList.Length;
        if (count <= 0)
        {
            // 单人 / 未组队：仍然给前端一行，避免左舱空白
            var solo = new PartyMemberDto
            {
                Index = 0,
                EntityId = player.EntityId,
                Name = player.Name,
                JobAbbr = player.JobAbbr,
                Role = player.Role,
                Level = player.Level,
                Hp = player.CurrentHp,
                MaxHp = player.MaxHp,
                Mp = player.CurrentMp,
                MaxMp = player.MaxMp,
                IsDead = player.IsDead,
                InParty = false,
            };

            // 单人时状态必须从 LocalPlayer 取，否则 Buff 永远是空的
            var local = this.objectTable.LocalPlayer;
            if (local is not null)
            {
                try
                {
                    this.CollectStatuses(local.StatusList, solo);
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] 自身状态读取失败: {ex.Message}");
                }
            }

            output.Add(solo);
            return;
        }

        for (int i = 0; i < count && i < MaxRows; i++)
        {
            var member = this.partyList[i];
            if (member is null)
            {
                continue;
            }

            var (abbr, role) = JobInfo.Get(member.ClassJob.RowId);

            var dto = new PartyMemberDto
            {
                Index = i,
                EntityId = member.EntityId,
                Name = member.Name.TextValue,
                JobAbbr = abbr,
                Role = role,
                Level = member.Level,
                Hp = member.CurrentHP,
                MaxHp = member.MaxHP,
                Mp = member.CurrentMP,
                MaxMp = member.MaxMP,
                IsDead = member.CurrentHP == 0,
                InParty = true,
                ShieldPct = ReadShield(member.GameObject),
            };

            this.CollectStatuses(member.Statuses, dto);
            output.Add(dto);
        }
    }

    private void CollectStatuses(StatusList statuses, PartyMemberDto dto)
    {
        try
        {
            var sheet = this.GetStatusSheet();
            int n = statuses.Length;
            for (int s = 0; s < n && dto.Statuses.Count < MaxStatuses; s++)
            {
                var st = statuses[s];
                if (st is null || st.StatusId == 0)
                {
                    continue;
                }

                uint iconId = 0;
                string name = string.Empty;
                var canDispel = false;
                try
                {
                    var row = sheet?.GetRow(st.StatusId);
                    if (row is { } r)
                    {
                        iconId = r.Icon;
                        name = r.Name.ToString();
                        canDispel = r.CanDispel;
                    }
                }
                catch (Exception ex)
                {
                    this.log.Debug($"[MS-HUD] Status 表查询失败 ({st.StatusId}): {ex.Message}");
                }

                dto.Statuses.Add(new StatusDto
                {
                    Id = st.StatusId,
                    IconId = iconId,
                    Name = name,
                    Remaining = st.RemainingTime,
                    Stacks = st.Param,
                    IsDebuff = false, // Status 表没有直接的 debuff 标记，M4 再按 StatusCategory 判定
                    CanDispel = canDispel,
                });
            }
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] 状态读取失败: {ex.Message}");
        }
    }

    private Lumina.Excel.ExcelSheet<Lumina.Excel.Sheets.Status>? GetStatusSheet()
    {
        if (this.statusSheet is not null)
        {
            return this.statusSheet;
        }

        try
        {
            this.statusSheet = this.dataManager.GetExcelSheet<Lumina.Excel.Sheets.Status>();
        }
        catch (Exception ex)
        {
            this.log.Debug($"[MS-HUD] Status 表加载失败: {ex.Message}");
        }

        return this.statusSheet;
    }

    /// <summary>
    /// 护盾百分比。取自 FFXIVClientStructs 的 Character.ShieldValue（byte，即 0–100）。
    /// 失败一律返回 0，不让 UI 层担风险。
    /// </summary>
    private static unsafe int ReadShield(IGameObject? gameObject)
    {
        if (gameObject is null || gameObject.Address == IntPtr.Zero)
        {
            return 0;
        }

        try
        {
            var character = (Character*)gameObject.Address;
            return character->ShieldValue;
        }
        catch
        {
            return 0;
        }
    }
}
