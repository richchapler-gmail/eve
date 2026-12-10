using System;
using System.Linq;
using System.Text.Json.Nodes;
using maas.Data;

namespace maas.Deploy;

// eve's one chart look in Grafana, applied to every panel as it is published, so a dashboard file names only its query and its kind and every
// panel reads as the app's charts do: ChartHues' colours, biggest part first, black Segoe UI on white, no panel frame.
// eve-documentation/DECISIONS.md#decision-dashboards-are-grafana-files-deploy-all-publishes
public static class GrafanaStyle
{
    public const string KindProperty = "maasStyle";

    // The app's one bar chart: a whole as one bar of its parts, each named with its amount on a leader line above or below it, so no legend runs
    // under the bar.
    public const string PartsBar = "parts-bar";

    // Grafana Labs' Apache ECharts panel, which draws labels on leader lines where Grafana's own bar chart cannot.
    public const string EChartsPanel = "volkovlabs-echarts-panel";

    // What the style is, so a change to it republishes every dashboard though no file changed.
    public static string Signature => PartsBarOption("label", "value");

    // A panel that names a kind is given that kind's type and options; any other panel is left as its file wrote it, framed out all the same.
    public static JsonObject Apply(JsonObject panel)
    {
        panel["transparent"] = true;
        if (panel[KindProperty]?.GetValue<string>() is not { } kind)
            return panel;
        panel.Remove(KindProperty);
        if (kind != PartsBar)
            throw new InvalidOperationException($"A dashboard panel asks for the style '{kind}', which GrafanaStyle does not draw.");
        string label = panel["labelField"]?.GetValue<string>() ?? "Label";
        string value = panel["valueField"]?.GetValue<string>() ?? "Value";
        panel.Remove("labelField");
        panel.Remove("valueField");
        panel["type"] = EChartsPanel;
        panel["options"] = new JsonObject
        {
            ["renderer"] = "svg",
            ["editorMode"] = "code",
            ["getOption"] = PartsBarOption(label, value),
        };
        return panel;
    }

    // The ECharts option, as the panel's own function returns it: the parts in the order the query gives, biggest first, labels alternating
    // above and below the bar, and moved apart where they would overlap, their leader lines following.
    public static string PartsBarOption(string labelField, string valueField)
    {
        string hues = string.Join(", ", ChartHues.Hues.Select((_, index) => $"'{ChartHues.Hex(index)}'"));
        return $$"""
            const frame = context.panel.data.series[0];
            if (!frame) { return {}; }
            const field = (name) => Array.from(frame.fields.find((f) => f.name === name)?.values ?? []);
            const labels = field('{{labelField}}');
            const values = field('{{valueField}}').map(Number);
            const hues = [{{hues}}];
            const total = values.reduce((sum, value) => sum + value, 0);
            return {
              animation: false,
              grid: { left: 4, right: 4, top: 34, bottom: 34 },
              xAxis: { type: 'value', show: false, max: total },
              yAxis: { type: 'category', show: false, data: [''] },
              tooltip: { trigger: 'item', formatter: (item) => item.seriesName + ' ' + item.value.toLocaleString('en-US') },
              series: labels.map((label, index) => ({
                type: 'bar',
                stack: 'whole',
                name: label,
                data: [values[index]],
                barWidth: 16,
                itemStyle: { color: hues[index % hues.length] },
                label: {
                  show: true,
                  position: index % 2 === 0 ? 'top' : 'bottom',
                  distance: 12,
                  formatter: label + ' ' + values[index].toLocaleString('en-US'),
                  color: '#000000',
                  fontFamily: 'Segoe UI',
                  fontSize: 12,
                },
                labelLine: { show: true, length2: 4, lineStyle: { color: '#8A8A8A', width: 1 } },
                labelLayout: { moveOverlap: 'shiftX' },
              })),
            };
            """;
    }
}
