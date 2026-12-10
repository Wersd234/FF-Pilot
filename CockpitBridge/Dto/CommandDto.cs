using System.Text.Json;

namespace CockpitBridge.Dto;

/// <summary>
/// 上行指令。用宽松解析：字段缺失就取默认值，由执行器按 type 校验，
/// 避免前端多传/少传字段直接导致连接被断。
/// </summary>
public sealed class CommandDto
{
    public string Type { get; set; } = string.Empty;

    public int Id { get; set; }

    public uint EntityId { get; set; }

    public int Row { get; set; } = -1;

    public int Col { get; set; } = -1;

    public int HotbarId { get; set; } = -1;

    public int SlotIndex { get; set; } = -1;

    public uint ActionId { get; set; }

    public string Text { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public static CommandDto? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var dto = new CommandDto();
            if (root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String)
            {
                dto.Type = t.GetString() ?? string.Empty;
            }

            dto.Id = GetInt(root, "id");
            dto.EntityId = (uint)GetInt(root, "entityId");
            dto.Row = GetInt(root, "row", -1);
            dto.Col = GetInt(root, "col", -1);
            dto.HotbarId = GetInt(root, "hotbarId", -1);
            dto.SlotIndex = GetInt(root, "slotIndex", -1);
            dto.ActionId = (uint)GetInt(root, "actionId");
            if (root.TryGetProperty("text", out var textProp) && textProp.ValueKind == JsonValueKind.String)
            {
                dto.Text = textProp.GetString() ?? string.Empty;
            }
            dto.Enabled = root.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;

            return dto.Type.Length == 0 ? null : dto;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int GetInt(JsonElement root, string name, int fallback = 0)
        => root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v)
            ? v
            : fallback;
}
