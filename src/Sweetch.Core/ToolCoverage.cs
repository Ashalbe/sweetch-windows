using static Sweetch.Core.Loc;

namespace Sweetch.Core;

/// <summary>Catalog-derived helper functions, including alternative and combined dependencies.</summary>
public static class ToolCoverage
{
    public sealed record Group(IReadOnlyList<string> Formats, IReadOnlyList<string> Converts, IReadOnlyList<string> Tools);

    public static IReadOnlyDictionary<ExternalTool, IReadOnlyList<Group>> Build(IReadOnlyList<Operation> ops)
    {
        var tools = Enum.GetValues<ExternalTool>();
        var views = Enumerable.Range(0, 1 << tools.Length)
            .OrderBy(mask => System.Numerics.BitOperations.PopCount((uint)mask))
            .Select(mask => (Mask: mask, View: ToolLocator.Pretending(tools.Where((_, i) => (mask & (1 << i)) != 0))))
            .ToList();
        var rows = tools.ToDictionary(t => t, _ => new List<(string Format, string[] Converts, string[] Tools)>());
        foreach (var format in Formats.All)
        {
            List<FileItem> one = [new("a." + format)], two = [new("a." + format), new("b." + format)];
            var owned = tools.ToDictionary(t => t, _ => new List<(Operation Op, string Label)>());
            foreach (var op in ops.Where(o => o.Wheel != WheelKind.Actions))
            {
                var samples = new[] { one, two }.Where(op.AppliesTo).ToList();
                if (samples.Count == 0) continue;
                var minimal = new List<int>();
                foreach (var (mask, view) in views)
                {
                    // A successful subset already explains this route; native operations need no helper.
                    if (minimal.Any(m => (mask & m) == m)) continue;
                    if (samples.Any(items => op.IsAvailable(view, items))) minimal.Add(mask);
                }
                for (var i = 0; i < tools.Length; i++)
                {
                    var bit = 1 << i;
                    var routes = minimal.Where(m => (m & bit) != 0).ToList();
                    if (routes.Count == 0) continue;
                    var label = op.Label;
                    if (!routes.Contains(bit))
                    {
                        var partners = routes.Select(mask => string.Join(" + ", tools
                            .Where((_, j) => j != i && (mask & (1 << j)) != 0).Select(ToolLocator.DisplayName)));
                        label += T(" (with ", " (вместе с ") + string.Join(T(" or ", " или "), partners.Distinct()) + ")";
                    }
                    owned[tools[i]].Add((op, label));
                }
            }
            foreach (var tool in tools)
            {
                var added = owned[tool].DistinctBy(o => (o.Op.Wheel, o.Label)).ToList();
                if (added.Count > 0) rows[tool].Add((format,
                    [.. added.Where(o => o.Op.Wheel == WheelKind.Convert).Select(o => o.Label)],
                    [.. added.Where(o => o.Op.Wheel == WheelKind.Tools).Select(o => o.Label)]));
            }
        }
        // Codec-only outputs such as ALAC have no synthetic input file extension.
        foreach (var output in Formats.AudioOutputs.Except(Formats.All))
            rows[ExternalTool.Ffmpeg].Add((output, [Formats.Display(output) + (output == "alac" ? " (.m4a)" : "")], []));
        return rows.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<Group>)kv.Value
            .GroupBy(p => string.Join("|", p.Converts.Order()) + "/" + string.Join("|", p.Tools.Order()))
            .Select(g => new Group([.. g.Select(p => p.Format)], g.First().Converts, g.First().Tools)).ToList());
    }

    public static IReadOnlyList<ExternalTool> For(IReadOnlyDictionary<ExternalTool, IReadOnlyList<Group>> coverage, string format)
    {
        var key = Normalize(format);
        return [.. coverage.Where(kv => kv.Value.Any(g => g.Formats.Contains(key))).Select(kv => kv.Key)];
    }

    public static string Normalize(string query)
    {
        var value = query.Trim().TrimStart('*').TrimStart('.');
        var direct = Formats.Normalize(value);
        if (Formats.Searchable.Contains(direct)) return direct;
        var file = Formats.KeyOf(value);
        return file.Length > 0 ? file : direct;
    }
}
