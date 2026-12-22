using System;
using System.Globalization;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace maas;

// The desktop's own Zoom, beside the web's: the slider starts at this computer's kept step, and a move keeps it and resizes what is drawn from
// then on; what the open window has already drawn read its sizes once, so it takes the new Zoom whole at the next start.
public sealed partial class MainWindow
{
    private void InitializeZoom()
    {
        ZoomSlider.Value = FontScale.Step(LocalSetting.Read(App.ZoomSetting));
        ZoomSlider.ValueChanged += ZoomSlider_ValueChanged;
    }

    private void ZoomSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs moved)
    {
        int step = FontScale.Step(((int)Math.Round(moved.NewValue)).ToString(CultureInfo.InvariantCulture));
        LocalSetting.Write(App.ZoomSetting, step.ToString(CultureInfo.InvariantCulture));
        App.ApplyZoom(step);
        SetFooterPageLine(AppTab.Logs, "Zoom: whole window at next start");
    }
}
