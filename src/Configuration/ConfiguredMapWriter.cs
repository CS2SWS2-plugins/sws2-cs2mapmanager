using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Sws2Cs2MapManager.Contracts;

namespace Sws2Cs2MapManager.Configuration;

public static partial class ConfiguredMapReader
{
    // Edit only Maps.Available. Reserializing the root would drop comments and reformat every rating.
    internal static MapAddResult AppendWorkshop(string path, string name, string id,
        ILogger logger, out IReadOnlyList<ConfiguredMap?>? updated)
    {
        updated = null;
        if (!WorkshopInput.ValidName(name) || !WorkshopInput.TryNormalizeId(id, out id))
            return new(MapAddStatus.Invalid, name, id);

        var file = new FileInfo(path);
        if (file.ResolveLinkTarget(true) is { } target) path = target.FullName;
        var original = File.ReadAllBytes(path);
        var bom = original.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var json = original.AsSpan(bom);
        var options = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            AllowDuplicateProperties = false
        };
        using var document = JsonDocument.Parse(original.AsMemory(bom), options);
        var available = document.RootElement;
        var reader = new Utf8JsonReader(json, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Allow,
            AllowTrailingCommas = true
        });
        while (reader.Read() && reader.TokenType == JsonTokenType.Comment) { }
        string[] keys = [PluginSection, "Maps", "Available"];
        foreach (var key in keys)
        {
            if (available.ValueKind != JsonValueKind.Object ||
                available.EnumerateObject().Count(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) != 1 ||
                !TryGetProperty(available, key, out available))
                throw new InvalidDataException($"Missing or ambiguous config key {key}.");
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.Comment) continue;
                var match = key.Equals(reader.GetString(), StringComparison.OrdinalIgnoreCase);
                do { reader.Read(); } while (reader.TokenType == JsonTokenType.Comment);
                if (match) break;
                reader.Skip();
            }
        }

        var array = available.ValueKind == JsonValueKind.Array;
        if (!array && available.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Maps.Available must be an object or array.");

        var entries = ReadEntries(available, logger);
        var duplicateId = entries.FirstOrDefault(e => WorkshopInput.TryNormalizeId(e?.WorkshopId, out var prior) && prior == id);
        if (duplicateId is not null)
            return new(MapAddStatus.DuplicateId, duplicateId.Name ?? id, id);

        foreach (var entry in entries)
        {
            if (entry is null) continue;
            var value = entry.WorkshopId ?? $"local:{entry.MapName}";
            var existing = string.IsNullOrWhiteSpace(entry.Name) ? entry.MapName ?? value : entry.Name;
            if (name.Equals(existing.Trim(), StringComparison.OrdinalIgnoreCase))
                return new(MapAddStatus.DuplicateName, existing, value);
        }
        // A key may differ from a custom display name, or belong to an unrecognized entry.
        if (!array && TryGetProperty(available, name, out var sameKey))
        {
            var value = sameKey.ValueKind is JsonValueKind.String or JsonValueKind.Number ? sameKey.ToString()
                : TryGetProperty(sameKey, "WorkshopId", out var priorId) ? priorId.ToString()
                : TryGetProperty(sameKey, "MapName", out var local) ? "local:" + local : "-";
            return new(MapAddStatus.DuplicateName, name, value);
        }

        // Track commas outside comments, including a trailing comma before the closing brace.
        var lastValue = -1;
        var trailingComma = false;
        while (true)
        {
            int previous = (int)reader.BytesConsumed;
            if (!reader.Read()) throw new InvalidDataException("Incomplete map list.");
            if (json[previous..(int)reader.TokenStartIndex].Contains((byte)',')) trailingComma = true;
            if (reader.TokenType == JsonTokenType.Comment) continue;
            if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray) break;
            reader.Skip();
            lastValue = (int)reader.BytesConsumed;
            trailingComma = false;
        }

        var close = (int)reader.TokenStartIndex;
        var newline = json.IndexOf("\r\n"u8) >= 0 ? "\r\n" : "\n";
        var label = JsonSerializer.Serialize(name);
        var header = array ? $"{{ \"Name\": {label}," : $"{label}: {{";
        var entryText = string.Join(newline, header,
            $"          \"WorkshopId\": \"{id}\",",
            "          \"CKZ\": { \"NUB\": null, \"PRO\": null },",
            "          \"VNL\": { \"NUB\": null, \"PRO\": null }",
            "        }");
        var indent = close;
        while (indent > 0 && json[indent - 1] is (byte)' ' or (byte)'\t') indent--;
        using var output = new MemoryStream(original.Length + 512);
        output.Write(original.AsSpan(0, bom));
        if (lastValue >= 0 && !trailingComma)
        {
            output.Write(json[..lastValue]);
            output.WriteByte((byte)',');
            output.Write(json[lastValue..indent]);
        }
        else output.Write(json[..indent]);
        var leading = indent > 0 && json[indent - 1] == '\n' ? "" : newline;
        output.Write(Encoding.UTF8.GetBytes(leading + "        " + entryText + newline));
        output.Write(json[indent..]);
        var edited = output.ToArray();
        using var verified = JsonDocument.Parse(edited.AsMemory(bom), options);
        var list = verified.RootElement;
        foreach (var key in keys)
            if (!TryGetProperty(list, key, out list)) throw new InvalidDataException("Missing map list after edit.");
        var maps = ReadEntries(list, logger);
        if (maps.Count != entries.Count + 1 || maps[^1]?.WorkshopId != id || maps[^1]?.Name != name)
            throw new InvalidDataException("Added Workshop map could not be read back.");

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, edited);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(path));
            if (!File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
                throw new IOException("The map configuration changed during this edit.");
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
        updated = maps;
        return new(MapAddStatus.Added, name, id);
    }
}
