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

    // The app's one bar chart: a whole as one bar of its parts, each named with its amount in a small legend under it, wrapping as it must;
    // leader lines piled up where the parts are smallest.
    public const string PartsBar = "parts-bar";

    // Grafana Labs' Apache ECharts panel, which draws the app's bar and legend where Grafana's own bar chart cannot.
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
        // Its purpose stays in the file; shown, it is an info mark over the panel.
        panel.Remove("description");
        panel["type"] = EChartsPanel;
        panel["options"] = new JsonObject
        {
            ["renderer"] = "svg",
            ["editorMode"] = "code",
            ["getOption"] = PartsBarOption(label, value),
        };
        return panel;
    }

    // The ECharts option, as the panel's own function returns it: the parts in the order the query gives, biggest first, one 16-pixel bar,
    // and each part's name and count in a 10-point legend under it, as the app's own legend reads.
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
            const legendTextOf = {};
            labels.forEach((label, index) => { legendTextOf[label] = label + ' ' + values[index].toLocaleString('en-US'); });
            return {
              animation: false,
              grid: { left: 2, right: 2, top: 2, height: 16 },
              xAxis: { type: 'value', show: false, max: total },
              yAxis: { type: 'category', show: false, data: [''] },
              tooltip: { trigger: 'item', formatter: (item) => legendTextOf[item.seriesName] },
              legend: {
                show: true,
                top: 24,
                left: 0,
                right: 0,
                icon: 'rect',
                itemWidth: 9,
                itemHeight: 9,
                itemGap: 12,
                selectedMode: false,
                formatter: (name) => legendTextOf[name],
                textStyle: { color: '#000000', fontFamily: 'Segoe UI', fontSize: 10 },
              },
              series: labels.map((label, index) => ({
                type: 'bar',
                stack: 'whole',
                name: label,
                data: [values[index]],
                barWidth: 16,
                itemStyle: { color: hues[index % hues.length] },
              })),
            };
            """;
    }
}
